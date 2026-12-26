using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ConflictStudio.Core;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class VortexOrderBridgeTests
{
    [TestMethod]
    public void BridgeBindsPresenceAndBytesAcrossCreationRemovalAndUndo()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string harness = Path.Combine(root, "exchange.cjs");
        string contextPath = Path.Combine(root, "context.json");
        string order = Path.Combine(root, "archive", "pc", "mod", "modlist.txt");
        Process? host = null;
        try
        {
            File.WriteAllText(harness, """
                const fs = require("node:fs");
                const path = require("node:path");
                const bridge = require(process.argv[2]);
                const root = __dirname;
                const archive = path.join(root, "archive", "pc", "mod");
                fs.mkdirSync(archive, { recursive: true });
                for (const name of ["a.archive", "Z.archive", "10.archive", "2.archive"]) fs.writeFileSync(path.join(archive, name), name);
                const read = name => { try { return JSON.parse(fs.readFileSync(path.join(root, name))); } catch { return null; } };
                const write = (name, value) => {
                  const target = path.join(root, name);
                  fs.writeFileSync(target + ".tmp", JSON.stringify(value));
                  fs.renameSync(target + ".tmp", target);
                };
                const refresh = () => {
                  const context = bridge.createContext({
                    profileId: "p", profileName: "Mixed", gameRoot: root, stagingRoot: root, providers: [],
                    deploymentFresh: true, deployedWinners: {}, deploymentInventoryComplete: true,
                    capturedAtUtc: new Date().toISOString(), ...bridge.readArchiveOrder(archive)
                  });
                  write("context.json", context);
                  return context;
                };
                (async () => {
                  refresh();
                  let previous;
                  for (let i = 0; i < 7; i++) {
                    let request;
                    while (!(request = read("order-request.json")) || request.requestId === previous)
                      await new Promise(resolve => setTimeout(resolve, 10));
                    previous = request.requestId;
                    if (request.schemaVersion !== 3) throw new Error("An older extension could accept this order request.");
                    const context = refresh();
                    const session = bridge.createOrderSession(request, () => read("order-request.json"), () => read("order-lease.json"), value => write("order-progress.json", value));
                    session.progress(true);
                    try {
                      const result = await bridge.applyOrderRequest(request, context, new Date(), session);
                      await bridge.completeOrder(result, context, refresh, value => { session.authorize(); write("order-response.json", value); });
                    } catch (error) {
                      write("order-response.json", {schemaVersion: 2, requestId: request.requestId, applied: false, message: error.message, completedAtUtc: new Date().toISOString()});
                    }
                  }
                })().catch(error => { console.error(error.stack); process.exitCode = 1; });
                """);
            host = StartNode(harness, Path.Combine(RepositoryRoot(), "integrations", "vortex", "bridge.js"), null, out StringBuilder error);
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(contextPath) || host.HasExited, 10000), error.ToString());
            VortexManagerContext initial = VortexManagerContextStore.Read(contextPath);
            Mo2ArchiveProfile profile = VortexArchiveProfileScanner.Scan(initial);
            Assert.AreEqual("10.archive,2.archive,Z.archive,a.archive", string.Join(',', initial.ArchiveOrder));
            CollectionAssert.AreEqual(initial.ArchiveOrder, profile.EffectiveOrder);
            Assert.AreEqual(ArchiveOrderEvidenceKind.FilenameFallback, profile.OrderEvidence!.Kind);
            CollectionAssert.Contains(profile.OrderEvidence.AbsentSources, order);
            Assert.IsFalse(File.Exists(order));
            Assert.Throws<ProfileInputChangedException>(() => ProfileScanCoordinator.ScanVortex(contextPath, DateTimeOffset.UtcNow, null, () => File.WriteAllText(order, "a.archive\n"), CancellationToken.None));
            Assert.IsTrue(VortexArchiveProfileScanner.Scan(initial).OrderEvidence!.RequiresVortexRefresh);
            File.Delete(order);
            VortexOrderBridgeStore store = new(root);
            VortexArchiveOrderWriter Writer(VortexManagerContext context) => new(context, request => store.Exchange(request, TimeSpan.FromSeconds(6)), () => DateTimeOffset.UtcNow, () => []);
            var creator = Writer(initial);
            var observation = ManagedArchiveOrderObserver.Observe(profile, VortexArchiveWriteTargetResolver.Resolve(contextPath, initial));
            var created = creator.Apply(ArchiveOrderPlanner.CreatePreview(observation, profile.EffectiveOrder), observation.Archives);
            Assert.IsFalse(created.TargetPreviouslyExisted);
            byte[] createdBytes = File.ReadAllBytes(order);
            VortexManagerContext listed = VortexManagerContextStore.Read(contextPath);
            Assert.AreEqual(created.WrittenSha256, listed.ArchiveOrderSha256);
            File.WriteAllText(order, "Z.archive\n");
            Assert.IsTrue(VortexArchiveProfileScanner.Scan(listed).OrderEvidence!.RequiresVortexRefresh);
            File.Delete(order);
            Assert.IsTrue(VortexArchiveProfileScanner.Scan(listed).OrderEvidence!.RequiresVortexRefresh);
            File.WriteAllBytes(order, createdBytes);
            var listedProfile = VortexArchiveProfileScanner.Scan(listed);
            Assert.AreEqual(ArchiveOrderEvidenceKind.ManagedModlist, listedProfile.OrderEvidence!.Kind);
            var listedObservation = ManagedArchiveOrderObserver.Observe(listedProfile, VortexArchiveWriteTargetResolver.Resolve(contextPath, listed));
            var editor = Writer(listed);
            var changed = editor.Apply(ArchiveOrderPlanner.CreatePreview(listedObservation, listedProfile.EffectiveOrder.Reverse().ToArray()), listedObservation.Archives);
            Assert.AreNotEqual(created.WrittenSha256, changed.WrittenSha256);
            editor.RestorePrevious(changed, order);
            CollectionAssert.AreEqual(createdBytes, File.ReadAllBytes(order));
            var remover = Writer(listed);
            var preview = ArchiveOrderPlanner.CreatePreview(listedObservation, listedProfile.OrderEvidence.InheritedOrder!.Order) with { RemoveOverride = true };
            var removed = remover.Apply(preview, listedObservation.Archives);
            Assert.IsTrue(removed.RemovedOverride);
            Assert.IsFalse(File.Exists(order));
            Assert.IsNull(VortexManagerContextStore.Read(contextPath).ArchiveOrderSha256);
            File.WriteAllText(removed.BackupPath!, "different");
            StringAssert.Contains(Assert.Throws<ArchiveOrderException>(() => remover.RestorePrevious(removed, order)).Message, "backup changed");
            Assert.IsFalse(File.Exists(order));
            File.WriteAllBytes(removed.BackupPath!, createdBytes);
            remover.RestorePrevious(removed, order);
            CollectionAssert.AreEqual(createdBytes, File.ReadAllBytes(order));
            creator.RestorePrevious(created, order);
            Assert.IsFalse(File.Exists(order));
            Assert.IsTrue(host.WaitForExit(10000), error.ToString());
            host.WaitForExit();
            Assert.AreEqual(0, host.ExitCode, error.ToString());
        }
        finally
        {
            if (host is not null)
            {
                if (!host.HasExited) host.Kill(true);
                host.WaitForExit();
                host.Dispose();
            }
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void BridgeUnicodeContextSurvivesScanAndPreviewButRejectsEdits()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string harness = Path.Combine(root, "refresh.cjs");
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(harness, """
                const bridge = require(process.argv[2]);
                const path = require("node:path");
                const fs = require("node:fs");
                const gameRoot = path.join(__dirname, "夜🌃");
                const stagingRoot = path.join(__dirname, "V\u3000Mods");
                const archive = path.join(gameRoot, "archive", "pc", "mod");
                fs.mkdirSync(archive, { recursive: true });
                const providers = ["b", "a"].map((id, index) => {
                  const rootPath = path.join(stagingRoot, id);
                  fs.mkdirSync(rootPath, { recursive: true });
                  fs.writeFileSync(path.join(archive, id + ".archive"), id);
                  return { id, name: "同\u00a0名", rootPath, order: 1 - index };
                });
                const list = "\ufeffb.archive\ra.archive\r";
                fs.writeFileSync(path.join(archive, "modlist.txt"), list);
                const order = bridge.readArchiveOrder(archive);
                if (order.archiveOrder.join() !== "b.archive,a.archive" || order.archiveOrderSha256 !== bridge.sha(Buffer.from(list))) throw new Error("The exported entries and file identity disagree.");
                const context = bridge.createContext({
                  profileId: "main", profileName: "V 🌃\u000b\\u1234", capturedAtUtc: new Date().toISOString(),
                  gameRoot, stagingRoot, providers, deployedWinners: {}, deploymentFresh: true, deploymentInventoryComplete: true, ...order
                });
                fs.writeFileSync(path.join(__dirname, "context.json"), JSON.stringify(context, null, 2));
                """);
            using Process host = StartNode(harness, Path.Combine(RepositoryRoot(), "integrations", "vortex", "bridge.js"), null, out StringBuilder error);
            if (!host.WaitForExit(15000)) { host.Kill(true); Assert.Fail("Vortex fixture timed out."); }
            host.WaitForExit();
            Assert.AreEqual(0, host.ExitCode, error.ToString());
            VortexManagerContext context = VortexManagerContextStore.Read(path);
            Assert.AreEqual("同\u00a0名 [a]", context.Providers[0].Name);
            ProfileScanReceipt receipt = ProfileScanCoordinator.ScanVortex(path, DateTimeOffset.UtcNow, null, CancellationToken.None);
            Assert.IsTrue(receipt.DeploymentFresh);
            CollectionAssert.AreEqual(context.ArchiveOrder, receipt.EditableArchiveOrder!);
            Mo2ArchiveProfile profile = new(receipt.ProfileName, path, receipt.EditableArchiveInventory!, receipt.EditableArchiveOrder!, receipt.EditableArchiveOrderEvidence);
            ArchiveOrderObservation observation = ManagedArchiveOrderObserver.Observe(profile, VortexArchiveWriteTargetResolver.Resolve(path, context));
            Assert.AreEqual(2, ArchiveOrderPlanner.CreatePreview(observation, ["a.archive", "b.archive"]).ChangedArchives.Length);
            File.WriteAllText(path, File.ReadAllText(path).Replace("V 🌃", "V changed", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() => VortexManagerContextStore.Read(path));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void SchemaThreeExchangeRenewsItsLeaseThroughTwoSlowActualArchivePasses()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-exchange-" + Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(root, "archive", "pc", "mod");
        string harness = Path.Combine(root, "exchange.cjs");
        Process? host = null;
        try
        {
            Directory.CreateDirectory(archive);
            string alpha = Path.Combine(archive, "Alpha.archive");
            string beta = Path.Combine(archive, "Beta.archive");
            File.WriteAllBytes(alpha, new byte[8 * 1024 * 1024]);
            File.WriteAllBytes(beta, Enumerable.Repeat((byte)1, 8 * 1024 * 1024).ToArray());
            string orderPath = Path.Combine(archive, "modlist.txt");
            byte[] original = "Alpha.archive\r\nBeta.archive\r\n"u8.ToArray();
            File.WriteAllBytes(orderPath, original);
            File.WriteAllText(harness, """
const fs = require("node:fs");
const path = require("node:path");
const bridge = require(process.argv[2]);
const root = process.argv[3];
const requestPath = path.join(root, "order-request.json");
const leasePath = path.join(root, "order-lease.json");
const progressPath = path.join(root, "order-progress.json");
const responsePath = path.join(root, "order-response.json");
const read = target => { try { return JSON.parse(fs.readFileSync(target, "utf8")); } catch { return null; } };
const write = (target, value) => { const temporary = `${target}.${process.pid}.tmp`; fs.writeFileSync(temporary, JSON.stringify(value)); fs.renameSync(temporary, target); };
const wait = () => new Promise(resolve => setTimeout(resolve, 10));
(async () => {
  let request;
  while ((request = read(requestPath)) === null) await wait();
  const context = { contextId: request.contextId, profileId: request.profileId, deploymentFresh: true, gameRoot: root };
  const session = bridge.createOrderSession(request, () => read(requestPath), () => read(leasePath), value => write(progressPath, value), () => new Date());
  session.progress(true);
  const response = await bridge.applyOrderRequest(request, context, new Date(), { yieldEveryBytes: 1024 * 1024, yieldNow: () => new Promise(resolve => setTimeout(resolve, 250)), progress: session.progress, authorize: session.authorize, now: () => new Date() });
  await bridge.completeOrder(response, context, async () => context, value => { session.authorize(); write(responsePath, value); });
})().catch(error => { console.error(error.stack || error); process.exitCode = 1; });
""");
            ArchiveFingerprint[] inventory =
            [
                new("Alpha.archive", new FileInfo(alpha).Length, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(alpha)))),
                new("Beta.archive", new FileInfo(beta).Length, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(beta))))
            ];
            DateTimeOffset now = DateTimeOffset.UtcNow;
            VortexOrderRequest request = new(3, Guid.NewGuid().ToString("N"), Convert.ToHexStringLower(SHA256.HashData(Guid.NewGuid().ToByteArray())), "profile", now, now.AddSeconds(60), Convert.ToHexStringLower(SHA256.HashData(original)), inventory, ["Beta.archive", "Alpha.archive"]);
            string bridge = Path.Combine(RepositoryRoot(), "integrations", "vortex", "bridge.js");
            host = StartNode(harness, bridge, root, out StringBuilder error);
            Stopwatch elapsed = Stopwatch.StartNew();
            VortexOrderResponse response = new VortexOrderBridgeStore(root).Exchange(request, TimeSpan.FromSeconds(2));
            elapsed.Stop();

            Assert.IsTrue(response.Applied);
            Assert.IsGreaterThan(TimeSpan.FromSeconds(3), elapsed.Elapsed);
            CollectionAssert.AreEqual("Beta.archive\r\nAlpha.archive\r\n"u8.ToArray(), File.ReadAllBytes(orderPath));
            Assert.IsTrue(host.WaitForExit(10000), error.ToString());
            host.WaitForExit();
            Assert.AreEqual(0, host.ExitCode, error.ToString());
        }
        finally
        {
            if (host is not null)
            {
                if (!host.HasExited) host.Kill(true);
                host.Dispose();
            }
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void BridgeKeepsAnActiveSchemaTwoClientAuthorizedThroughSlowVerification()
    {
        string script = WriteHarness("slow", """
const original = Buffer.from("Alpha.archive\r\nBeta.archive\r\n");
const setup = makeProfile(original);
let time = 0;
let lease = { schemaVersion: 2, requestId: id("a"), expiresAtUtc: iso(59000) };
const request = orderRequest(setup, id("a"), 2, ["Beta.archive", "Alpha.archive"], iso(60000));
const session = bridge.createOrderSession(request, () => request, () => lease, value => { lease = { schemaVersion: 2, requestId: value.requestId, expiresAtUtc: iso(time + 59000) }; }, () => new Date(time));
const options = { yieldEveryBytes: 1024 * 1024, yieldNow: async () => { time += 31000; }, progress: session.progress };
const applied = await bridge.applyOrderRequest(request, setup.context, new Date(time), { ...options, now: () => new Date(time), authorize: session.authorize });
assert.equal(applied.applied, true);
assert.ok(time > 60000);
assert.equal(readOrder(setup), "Beta.archive\r\nAlpha.archive\r\n");
const undoRequest = orderRequest(setup, id("b"), 2, [], iso(time + 60000), { restorePrevious: true, restoreBackupPath: applied.backupPath, expectedOrderSha256: applied.writtenSha256 });
undoRequest.requestedAtUtc = iso(time);
lease = { schemaVersion: 2, requestId: undoRequest.requestId, expiresAtUtc: iso(time + 59000) };
const undoSession = bridge.createOrderSession(undoRequest, () => undoRequest, () => lease, value => { lease = { schemaVersion: 2, requestId: value.requestId, expiresAtUtc: iso(time + 59000) }; }, () => new Date(time));
const restored = await bridge.applyOrderRequest(undoRequest, setup.context, new Date(time), { ...options, now: () => new Date(time), progress: undoSession.progress, authorize: undoSession.authorize });
assert.equal(restored.applied, true);
assert.equal(readOrder(setup), original.toString("utf8"));
""");

        AssertNode(script);
    }

    [TestMethod]
    public void BridgeRejectsExpiredOrLostAuthorizationWithoutWriting()
    {
        string script = WriteHarness("authorization", """
const expected = { legacy: "expired", missing: "no longer waiting", expired: "no longer waiting", wrong: "no longer waiting", removed: "no longer waiting", replaced: "no longer waiting", revision: "profile changed", context: "does not match", inventory: "changed while it was being fingerprinted", game: "running", order: "order changed" };
for (const kind of Object.keys(expected)) {
  const original = Buffer.from("Alpha.archive\r\nBeta.archive\r\n");
  const setup = makeProfile(original);
  let time = 0;
  const request = orderRequest(setup, id("a"), kind === "legacy" ? 1 : 3, ["Beta.archive", "Alpha.archive"], iso(60000));
  let pending = request;
  let lease = { schemaVersion: 2, requestId: request.requestId, expiresAtUtc: iso(59000) };
  let revision = 0;
  let gameRunning = false;
  let current = setup.context;
  let yields = 0;
  const session = request.schemaVersion === 3 ? bridge.createOrderSession(request, () => pending, () => lease, value => { if (!["missing", "expired", "wrong"].includes(kind)) lease = { schemaVersion: 2, requestId: value.requestId, expiresAtUtc: iso(time + 59000) }; }, () => new Date(time)) : null;
  const options = {
    yieldEveryBytes: 1024 * 1024,
    progress: session && session.progress,
    yieldNow: async () => {
      yields++;
      time += 31000;
      if (kind === "missing") lease = null;
      if (kind === "expired") lease = { schemaVersion: 2, requestId: request.requestId, expiresAtUtc: iso(time - 1) };
      if (kind === "wrong") lease = { schemaVersion: 2, requestId: id("f"), expiresAtUtc: iso(time + 59000) };
      if (kind === "removed") pending = null;
      if (kind === "replaced") pending = { ...request, requestId: id("e") };
      if (kind === "revision") revision++;
      if (kind === "context") current = { ...setup.context, contextId: id("c") + id("d") };
      if (kind === "inventory") fs.appendFileSync(setup.alpha, "changed");
      if (kind === "game") gameRunning = true;
    }
  };
  if (kind === "order") request.expectedOrderSha256 = "0".repeat(64);
  await assert.rejects(() => bridge.applyOrderRequest(request, setup.context, new Date(time), {
    ...options,
    now: () => new Date(time),
    authorize: session && session.authorize,
    gameRunning: () => gameRunning,
    currentContext: () => current,
    stateRevision: () => revision,
    expectedRevision: 0
  }), new RegExp(expected[kind], "i"));
  assert.equal(readOrder(setup), original.toString("utf8"), kind);
}
{
  const original = Buffer.from("Alpha.archive\r\nBeta.archive\r\n");
  const setup = makeProfile(original);
  let time = 0;
  let pending;
  const request = orderRequest(setup, id("a"), 2, ["Beta.archive", "Alpha.archive"], iso(60000));
  pending = request;
  let lease = { schemaVersion: 2, requestId: request.requestId, expiresAtUtc: iso(59000) };
  const session = bridge.createOrderSession(request, () => pending, () => lease, value => { lease = { schemaVersion: 2, requestId: value.requestId, expiresAtUtc: iso(time + 59000) }; }, () => new Date(time));
  let gameChecks = 0;
  await assert.rejects(() => bridge.applyOrderRequest(request, setup.context, new Date(time), {
    yieldEveryBytes: 1024 * 1024,
    yieldNow: async () => { time += 31000; },
    progress: session.progress,
    authorize: session.authorize,
    now: () => new Date(time),
    gameRunning: () => { gameChecks++; if (gameChecks === 2) pending = null; return false; }
  }), /no longer waiting/i);
  assert.ok(gameChecks >= 2);
  assert.equal(readOrder(setup), original.toString("utf8"));
}
""");

        AssertNode(script);
    }

    [TestMethod]
    public void BridgeProgressIsThrottledAndACompletionPermissionLossRollsBack()
    {
        string script = WriteHarness("progress", """
let time = 0;
const request = { schemaVersion: 2, requestId: id("a"), expiresAtUtc: iso(60000) };
const messages = [];
const session = bridge.createOrderSession(request, () => request, () => ({ schemaVersion: 2, requestId: request.requestId, expiresAtUtc: iso(time + 59000) }), value => messages.push(value), () => new Date(time));
session.progress();
session.progress();
time = 999;
session.progress();
time = 1000;
session.progress();
session.progress(true);
session.progress(true);
assert.equal(messages.length, 4);
assert.deepEqual(messages.map(value => value.sequence), [1, 2, 3, 4]);
const original = Buffer.from("Alpha.archive\r\nBeta.archive\r\n");
const setup = makeProfile(original);
const apply = orderRequest(setup, id("b"), 3, ["Beta.archive", "Alpha.archive"], iso(60000));
let pending = apply;
let lease = { schemaVersion: 2, requestId: apply.requestId, expiresAtUtc: iso(59000) };
const completionSession = bridge.createOrderSession(apply, () => pending, () => lease, value => { lease = { schemaVersion: 2, requestId: value.requestId, expiresAtUtc: iso(59000) }; }, () => new Date(0));
const response = await bridge.applyOrderRequest(apply, setup.context, new Date(0), { now: () => new Date(0), authorize: completionSession.authorize, progress: completionSession.progress });
await assert.rejects(() => bridge.completeOrder(response, setup.context, async () => { pending = null; return setup.context; }, () => completionSession.authorize()), /no longer waiting/i);
assert.equal(readOrder(setup), original.toString("utf8"));
""");

        AssertNode(script);
    }

    [TestMethod]
    public void UnreadableVortexOrderSurvivesExportAndBlocksChanges()
    {
        string harness = WriteHarness("unreadable", """
const setup = makeProfile(Buffer.from("Alpha.archive\nBeta.archive\n"));
const request = orderRequest(setup, id("b"), 2, ["Beta.archive", "Alpha.archive"], iso(60000));
fs.unlinkSync(setup.orderPath);
fs.mkdirSync(setup.orderPath);
const context = bridge.createContext({ ...setup.context, capturedAtUtc: new Date().toISOString(), heartbeatAtUtc: new Date().toISOString(), ...bridge.readArchiveOrder(setup.archive) });
assert.equal(context.archiveOrderUnavailable, true);
request.contextId = context.contextId;
await assert.rejects(bridge.applyOrderRequest(request, context, new Date(0)), /could not read/i);
fs.rmdirSync(setup.orderPath);
fs.writeFileSync(path.join(__dirname, "context.json"), JSON.stringify(context));
""");
        string root = Path.GetDirectoryName(harness)!;
        try
        {
            using Process host = StartNode(harness, Path.Combine(RepositoryRoot(), "integrations", "vortex", "bridge.js"), null, out StringBuilder error);
            if (!host.WaitForExit(15000)) { host.Kill(true); Assert.Fail("Vortex fixture timed out."); }
            host.WaitForExit();
            Assert.AreEqual(0, host.ExitCode, error.ToString());
            string path = Path.Combine(root, "context.json");
            Assert.IsTrue(VortexManagerContextStore.Read(path).ArchiveOrderUnavailable);
            ProfileScanReceipt receipt = ProfileScanCoordinator.ScanVortex(path, DateTimeOffset.UtcNow, null, CancellationToken.None);
            Assert.AreEqual(ArchiveOrderEvidenceKind.Unresolved, receipt.EditableArchiveOrderEvidence?.Kind);
            Assert.AreEqual(2, receipt.EditableArchiveInventory!.Length);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"archiveOrderUnavailable\":true", "\"archiveOrderUnavailable\":false", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() => VortexManagerContextStore.Read(path));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void FailedRefreshIgnoresChangedBackupAndPreservesANewerLiveOrder()
    {
        AssertNode(WriteHarness("rollback", """
for (const changed of [false, true]) {
  const original = Buffer.from("\ufeffAlpha.archive\r\nBeta.archive\r\n");
  const newer = Buffer.from("Beta.archive\n");
  const setup = makeProfile(original);
  const request = orderRequest(setup, id("b"), 3, ["Beta.archive", "Alpha.archive"], iso(60000));
  const response = await bridge.applyOrderRequest(request, setup.context, new Date(0), { now: () => new Date(0), authorize: () => assert.equal(request.contextId, setup.context.contextId) });
  await assert.rejects(bridge.completeOrder(response, setup.context, async () => {
    fs.writeFileSync(response.backupPath, "changed backup");
    if (changed) fs.writeFileSync(setup.orderPath, newer);
    throw new Error("refresh failed");
  }, () => assert.fail()), changed ? /newer change/ : /refresh failed/);
  assert.deepEqual(fs.readFileSync(setup.orderPath), changed ? newer : original);
}
"""));
    }

    private static string WriteHarness(string name, string scenario)
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-bridge-" + name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string harness = Path.Combine(root, "bridge.cjs");
        File.WriteAllText(harness, """
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const bridge = require(process.argv[2]);
const id = char => char.repeat(32);
const iso = value => new Date(value).toISOString();
function makeProfile(order) {
  const root = fs.mkdtempSync(path.join(__dirname, "profile-"));
  const archive = path.join(root, "archive", "pc", "mod");
  fs.mkdirSync(archive, { recursive: true });
  const alpha = path.join(archive, "Alpha.archive");
  const beta = path.join(archive, "Beta.archive");
  fs.writeFileSync(alpha, Buffer.alloc(3 * 1024 * 1024, 1));
  fs.writeFileSync(beta, Buffer.alloc(3 * 1024 * 1024, 2));
  const orderPath = path.join(archive, "modlist.txt");
  fs.writeFileSync(orderPath, order);
  const context = bridge.createContext({ capturedAtUtc: iso(0), profileId: "profile", profileName: "Standard", gameRoot: root, stagingRoot: root, deploymentFresh: true, providers: [], deployedWinners: {}, archiveOrder: ["Alpha.archive", "Beta.archive"], archiveOrderSha256: bridge.sha(order), deploymentInventoryComplete: true });
  return { root, archive, alpha, beta, orderPath, context };
}
function orderRequest(setup, requestId, schemaVersion, proposedOrder, expiresAtUtc, overrides = {}) {
  const current = fs.readFileSync(setup.orderPath);
  return { schemaVersion, requestId, contextId: setup.context.contextId, profileId: "profile", requestedAtUtc: iso(0), expiresAtUtc, expectedOrderSha256: bridge.sha(current), inventory: bridge.archiveInventory(setup.archive), proposedOrder, ...overrides };
}
function readOrder(setup) { return fs.readFileSync(setup.orderPath, "utf8"); }
(async () => {
""" + scenario + """
})().catch(error => { console.error(error.stack || error); process.exitCode = 1; });
""");
        return harness;
    }

    private static void AssertNode(string harness)
    {
        string bridge = Path.Combine(RepositoryRoot(), "integrations", "vortex", "bridge.js");
        try
        {
            using Process process = StartNode(harness, bridge, null, out StringBuilder error);
            if (!process.WaitForExit(15000))
            {
                process.Kill(true);
                Assert.Fail(error.ToString());
            }
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode, error.ToString());
        }
        finally
        {
            string root = Path.GetDirectoryName(harness)!;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(Environment.CurrentDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "integrations", "vortex", "bridge.js"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Conflict Studio repository root was not found.");
    }

    private static Process StartNode(string harness, string bridge, string? root, out StringBuilder error)
    {
        string arguments = root is null ? $"\"{harness}\" \"{bridge}\"" : $"\"{harness}\" \"{bridge}\" \"{root}\"";
        Process process = Process.Start(new ProcessStartInfo("node", arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
        StringBuilder captured = new();
        error = captured;
        process.ErrorDataReceived += (_, value) => { if (value.Data is not null) captured.AppendLine(value.Data); };
        process.BeginErrorReadLine();
        return process;
    }
}
