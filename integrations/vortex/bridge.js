const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const rollbackSnapshots = new WeakMap();

function createContext(input) {
  const identity = {
    profileId: input.profileId,
    profileName: input.profileName,
    gameRoot: path.resolve(input.gameRoot),
    stagingRoot: path.resolve(input.stagingRoot),
    deploymentFresh: input.deploymentFresh,
    providers: [...input.providers].sort((left, right) => left.order - right.order),
    deployedWinners: sortObject(input.deployedWinners),
    archiveOrder: [...input.archiveOrder],
    archiveOrderSha256: input.archiveOrderSha256,
    ...(input.archiveOrderUnavailable === true ? { archiveOrderUnavailable: true } : {}),
    deploymentInventoryComplete: input.deploymentInventoryComplete === true,
    deploymentFileCount: input.deploymentFileCount || 0,
    relevantDeploymentFileCount: input.relevantDeploymentFileCount || 0,
    unmappedRelevantFileCount: input.unmappedRelevantFileCount || 0,
    targetRelocatedFileCount: input.targetRelocatedFileCount || 0,
  };
  return {
    schemaVersion: 1,
    contextId: sha(Buffer.from(JSON.stringify(identity))),
    capturedAtUtc: input.capturedAtUtc,
    heartbeatAtUtc: input.heartbeatAtUtc || input.capturedAtUtc,
    ...identity,
    bridgeRefreshMilliseconds: input.bridgeRefreshMilliseconds || 0,
  };
}

async function applyOrderRequest(request, context, now = new Date(), guards = {}) {
  requireRequest(request, context, now, guards);
  const gameRunning = guards.gameRunning || (() => false);
  const currentTime = guards.now || (() => new Date());
  if (gameRunning()) throw new Error("Archive order cannot be written while Cyberpunk2077 is running.");
  const archiveRoot = path.join(context.gameRoot, "archive", "pc", "mod");
  const orderPath = path.join(archiveRoot, "modlist.txt");
  const inventory = await archiveInventoryAsync(archiveRoot, guards);
  if (!sameInventory(inventory, request.inventory)) throw new Error("The deployed archive inventory changed after Conflict Studio previewed it.");
  if (request.restorePrevious !== true) {
    const expectedNames = new Set(inventory.map((entry) => entry.name.toLowerCase()));
    const proposedNames = new Set(request.proposedOrder.map((entry) => entry.toLowerCase()));
    if (expectedNames.size !== request.proposedOrder.length || proposedNames.size !== request.proposedOrder.length || [...expectedNames].some((name) => !proposedNames.has(name))) throw new Error("The proposed archive order does not contain every deployed archive exactly once.");
  }
  const current = readOptionalOrder(orderPath);
  const currentSha = current === null ? null : sha(current);
  if (currentSha !== request.expectedOrderSha256) throw new Error("The deployed archive order changed after Conflict Studio previewed it.");
  fs.mkdirSync(archiveRoot, { recursive: true });
  const output = request.restorePrevious === true ? restoreBytes(request.restoreBackupPath, orderPath) : mergeOrder(current, request.proposedOrder);
  if (request.restorePrevious === true && request.expectedRestoreSha256 !== undefined && (output === null ? null : sha(output)) !== request.expectedRestoreSha256)
    throw new Error("The Vortex archive backup changed after the order was applied. The current order was left untouched.");
  const backupPath = current === null ? null : `${orderPath}.${request.requestId}.bak`;
  if (backupPath !== null) {
    fs.writeFileSync(backupPath, current, { flag: "wx" });
    const verifiedBackup = fs.readFileSync(backupPath);
    if (!verifiedBackup.equals(current)) {
      fs.unlinkSync(backupPath);
      throw new Error("The Vortex archive order backup did not verify after writing.");
    }
  }
  const temporary = `${orderPath}.${request.requestId}.tmp`;
  let replaced = false;
  try {
    if (output === null) {
      await requireWriteAuthorized(request, context, archiveRoot, orderPath, inventory, currentSha, gameRunning, currentTime, guards);
      if (fs.existsSync(orderPath)) fs.unlinkSync(orderPath);
      replaced = true;
    } else {
      const handle = fs.openSync(temporary, "wx");
      try {
        fs.writeFileSync(handle, output);
        fs.fsyncSync(handle);
      } finally {
        fs.closeSync(handle);
      }
      await requireWriteAuthorized(request, context, archiveRoot, orderPath, inventory, currentSha, gameRunning, currentTime, guards);
      fs.renameSync(temporary, orderPath);
      replaced = true;
    }
    const verified = readOptionalOrder(orderPath);
    if (output === null ? verified !== null : verified === null || !verified.equals(output)) throw new Error("The Vortex archive order did not verify after writing.");
    const response = {
      schemaVersion: request.schemaVersion === 1 ? 1 : 2,
      requestId: request.requestId,
      applied: true,
      message: request.restorePrevious === true ? "Vortex restored and verified the previous archive order." : "Vortex applied and verified the archive order.",
      backupPath,
      writtenSha256: verified === null ? null : sha(verified),
      completedAtUtc: new Date().toISOString(),
    };
    rollbackSnapshots.set(response, { orderPath, bytes: current, sha256: currentSha });
    return response;
  } catch (error) {
    if (!replaced) {
      if (backupPath !== null && fs.existsSync(backupPath)) fs.unlinkSync(backupPath);
      throw error;
    }
    const afterFailure = readOptionalOrder(orderPath);
    if (output === null ? afterFailure !== null : afterFailure === null || !afterFailure.equals(output)) throw new Error(`The Vortex archive order changed during verification; automatic rollback was not attempted: ${error instanceof Error ? error.message : String(error)}`);
    if (current === null)
    {
      if (fs.existsSync(orderPath)) fs.unlinkSync(orderPath);
    }
    else
    {
      fs.writeFileSync(orderPath, current);
    }
    const restored = readOptionalOrder(orderPath);
    if (current === null ? restored !== null : restored === null || !restored.equals(current)) throw new Error(`The Vortex archive order rollback did not verify: ${error instanceof Error ? error.message : String(error)}`);
    throw error;
  } finally {
    if (fs.existsSync(temporary)) fs.unlinkSync(temporary);
  }
}

function restoreBytes(backupPath, orderPath) {
  if (backupPath === null || backupPath === undefined) return null;
  const resolvedBackup = path.resolve(backupPath);
  const prefix = `${path.resolve(orderPath)}.`;
  const token = resolvedBackup.slice(prefix.length, -4);
  if (!resolvedBackup.toLowerCase().startsWith(prefix.toLowerCase()) || !resolvedBackup.toLowerCase().endsWith(".bak") || !/^[0-9a-f]{32}$/.test(token)) throw new Error("The previous Vortex archive order backup is invalid.");
  if (!fs.existsSync(resolvedBackup)) throw new Error("The previous Vortex archive order backup is missing.");
  return fs.readFileSync(resolvedBackup);
}

function rollbackOrder(response, context) {
  if (!response || response.applied !== true) return;
  const orderPath = path.join(context.gameRoot, "archive", "pc", "mod", "modlist.txt");
  const original = rollbackSnapshots.get(response);
  if (!original || original.orderPath !== orderPath || (original.bytes === null ? null : sha(original.bytes)) !== original.sha256)
    throw new Error("The original Vortex archive order could not be verified. The current order was left untouched.");
  const current = readOptionalOrder(orderPath);
  const currentSha = current === null ? null : sha(current);
  if (currentSha !== response.writtenSha256) throw new Error("The Vortex archive order changed again before the previous order could be restored. The newer change was left untouched.");
  if (original.bytes === null) {
    if (current !== null) fs.unlinkSync(orderPath);
  } else {
    fs.writeFileSync(orderPath, original.bytes, { flag: current === null ? "wx" : "w" });
  }
  const restored = readOptionalOrder(orderPath);
  if ((restored === null ? null : sha(restored)) !== original.sha256) throw new Error("The Vortex archive order rollback did not verify.");
}

async function completeOrder(response, context, refresh, publish) {
  try {
    const updated = await refresh();
    response.contextId = updated && updated.contextId;
    publish(response);
    return response;
  } catch (error) {
    rollbackOrder(response, context);
    try { await refresh(); }
    catch {}
    throw error;
  } finally {
    rollbackSnapshots.delete(response);
  }
}

function createOrderSession(request, readRequest, readLease, publishProgress, now = () => new Date()) {
  const expiresAt = new Date(request.expiresAtUtc);
  if (!Number.isFinite(expiresAt.getTime()) || now() > expiresAt) throw new Error("The archive order request expired. Preview the order again.");
  let sequence = 0;
  let lastProgress = -Infinity;
  function authorize() {
    const pending = readRequest();
    const lease = readLease();
    const remaining = new Date(lease && lease.expiresAtUtc).getTime() - now().getTime();
    if (!pending || pending.requestId !== request.requestId || !lease || lease.schemaVersion !== 2 || lease.requestId !== request.requestId || !Number.isFinite(remaining) || remaining <= 0 || remaining > 60000) throw new Error("Conflict Studio is no longer waiting for this archive order. Scan again before retrying.");
  }
  function progress(force = false) {
    const timestamp = now().getTime();
    if (!force && timestamp - lastProgress < 1000) return;
    authorize();
    publishProgress({ schemaVersion: 2, requestId: request.requestId, sequence: ++sequence });
    lastProgress = timestamp;
  }
  return { authorize, progress };
}

function requireRequest(request, context, now, guards) {
  if (![1, 2, 3].includes(request.schemaVersion) || !/^[0-9a-f]{32}$/.test(request.requestId) || request.contextId !== context.contextId || request.profileId !== context.profileId) throw new Error("The archive order request is invalid or does not match the current Vortex profile information.");
  if (request.schemaVersion === 3 && request.restorePrevious === true && request.expectedRestoreSha256 === undefined) throw new Error("The archive order restore request is missing the original verification code. Scan again before retrying.");
  if (!context.deploymentFresh) throw new Error("Deploy the active Vortex profile before applying an archive order.");
  if (context.archiveOrderUnavailable) throw new Error("Vortex could not read the archive order. Check modlist.txt access and refresh the profile.");
  if (!Array.isArray(request.inventory) || !Array.isArray(request.proposedOrder)) throw new Error("The archive order request is incomplete.");
  const requestedAt = new Date(request.requestedAtUtc);
  const expiresAt = new Date(request.expiresAtUtc);
  const age = now.getTime() - requestedAt.getTime();
  if (!Number.isFinite(requestedAt.getTime()) || !Number.isFinite(expiresAt.getTime()) || expiresAt <= requestedAt || expiresAt.getTime() - requestedAt.getTime() > 60000 || age < -5000) throw new Error("The archive order request expired. Preview the order again.");
  requireRequestTime(request, now, guards);
}

function requireRequestTime(request, now, guards) {
  if (request.schemaVersion === 2 || request.schemaVersion === 3) {
    if (!guards.authorize) throw new Error("Archive verification requires permission from Conflict Studio.");
    guards.authorize();
    return;
  }
  if (now.getTime() > new Date(request.expiresAtUtc).getTime()) throw new Error("The archive order request expired. Preview the order again.");
}

async function requireWriteAuthorized(request, context, archiveRoot, orderPath, inventory, currentSha, gameRunning, currentTime, guards) {
  const currentRevision = guards.stateRevision;
  if (currentRevision && currentRevision() !== guards.expectedRevision) throw new Error("The active Vortex profile changed during archive-order preparation. Scan again before applying.");
  const currentContext = guards.currentContext ? guards.currentContext() : context;
  if (!currentContext) throw new Error("The active Vortex profile context disappeared during archive-order preparation.");
  requireRequest(request, currentContext, currentTime(), guards);
  const commitInventory = await archiveInventoryAsync(archiveRoot, guards);
  if (!sameInventory(commitInventory, inventory) || !sameInventory(commitInventory, request.inventory)) throw new Error("The deployed archive inventory changed after Conflict Studio previewed it.");
  if (gameRunning()) throw new Error("Archive order cannot be written while Cyberpunk2077 is running.");
  requireRequestTime(request, currentTime(), guards);
  if (currentRevision && currentRevision() !== guards.expectedRevision) throw new Error("The active Vortex profile changed during archive-order preparation. Scan again before applying.");
  const current = readOptionalOrder(orderPath);
  const currentOrderSha = current === null ? null : sha(current);
  if (currentOrderSha !== currentSha) throw new Error("The deployed archive order changed after Conflict Studio previewed it.");
}

function archiveInventory(archiveRoot) {
  return archiveNames(archiveRoot)
    .map((name) => ({ name, ...fingerprintFile(path.join(archiveRoot, name)) }));
}

async function archiveInventoryAsync(archiveRoot, options = {}) {
  const inventory = [];
  for (const name of archiveNames(archiveRoot)) inventory.push({ name, ...await fingerprintFileAsync(path.join(archiveRoot, name), options) });
  return inventory;
}

function readArchiveOrder(archiveRoot) {
  let contents;
  try { contents = readOptionalOrder(path.join(archiveRoot, "modlist.txt")); }
  catch (error) {
    if (!error.code) throw error;
    return { archiveOrder: [], archiveOrderSha256: null, archiveOrderUnavailable: true };
  }
  if (contents === null) return { archiveOrder: archiveNames(archiveRoot), archiveOrderSha256: null };
  return {
    archiveOrder: contents.toString("utf8").split(/[\r\n]/).map(entry => entry.trim()).filter(Boolean),
    archiveOrderSha256: sha(contents),
  };
}

function readOptionalOrder(orderPath) {
  try { return fs.readFileSync(orderPath); }
  catch (error) {
    if (error.code === "ENOENT") return null;
    throw error;
  }
}

function archiveNames(archiveRoot) {
  if (!fs.existsSync(archiveRoot)) return [];
  return fs.readdirSync(archiveRoot, { withFileTypes: true })
    .filter((entry) => entry.isFile() && entry.name.toLowerCase().endsWith(".archive"))
    .map((entry) => entry.name)
    .sort();
}

async function selectDeploymentWinners(manifests, modPaths, gameRoot, mods, yieldEvery = 2000, yieldNow = () => new Promise((resolve) => setImmediate(resolve))) {
  const providerIds = new Map();
  for (const mod of Object.values(mods)) {
    if (mod.id) providerIds.set(String(mod.id).toLowerCase(), mod.id);
    if (mod.installationPath) providerIds.set(String(mod.installationPath).toLowerCase(), mod.id);
  }
  const winners = {};
  let deploymentFileCount = 0;
  let relevantDeploymentFileCount = 0;
  let unmappedRelevantFileCount = 0;
  let targetRelocatedFileCount = 0;
  for (const [typeId, files] of Object.entries(manifests || {})) {
    const typeTarget = modPaths[typeId] || gameRoot;
    for (const file of files || []) {
      deploymentFileCount++;
      if (deploymentFileCount % yieldEvery === 0) await yieldNow();
      const target = file.target ? path.join(typeTarget, file.target) : typeTarget;
      const prefix = path.relative(gameRoot, target);
      const relative = path.join(prefix, file.relPath).replaceAll("/", "\\").replace(/^\\+/, "");
      if (!isRelevantDeploymentPath(relative)) continue;
      relevantDeploymentFileCount++;
      if (file.target) {
        unmappedRelevantFileCount++;
        targetRelocatedFileCount++;
        continue;
      }
      const providerId = providerIds.get(String(file.source || "").toLowerCase());
      if (!providerId) {
        unmappedRelevantFileCount++;
        continue;
      }
      winners[relative] = providerId;
    }
  }
  return { winners, deploymentFileCount, relevantDeploymentFileCount, unmappedRelevantFileCount, targetRelocatedFileCount };
}

function isRelevantDeploymentPath(relativePath) {
  const normalized = relativePath.replaceAll("/", "\\").replace(/^\\+/, "").toLowerCase();
  return normalized.endsWith(".xl")
    || normalized.startsWith("archive\\pc\\mod\\")
    || normalized.startsWith("bin\\x64\\plugins\\")
    || normalized.startsWith("engine\\config\\")
    || normalized.startsWith("mods\\")
    || normalized.startsWith("r6\\input\\")
    || normalized.startsWith("r6\\scripts\\")
    || normalized.startsWith("r6\\tweaks\\")
    || normalized.startsWith("red4ext\\plugins\\")
    || normalized === "r6\\cache\\modded\\mo_redmod_load_order.txt";
}

function fingerprintFile(filePath, fileSystem = fs) {
  const handle = fileSystem.openSync(filePath, "r");
  try {
    const size = fileSystem.fstatSync(handle).size;
    const hash = crypto.createHash("sha256");
    const buffer = Buffer.allocUnsafe(1024 * 1024);
    for (;;) {
      const bytesRead = fileSystem.readSync(handle, buffer, 0, buffer.length, null);
      if (bytesRead === 0) break;
      hash.update(buffer.subarray(0, bytesRead));
    }
    return { size, sha256: hash.digest("hex") };
  } finally {
    fileSystem.closeSync(handle);
  }
}

async function fingerprintFileAsync(filePath, options = {}) {
  const yieldEveryBytes = options.yieldEveryBytes || 8 * 1024 * 1024;
  const yieldNow = options.yieldNow || (() => new Promise((resolve) => setImmediate(resolve)));
  const handle = await fs.promises.open(filePath, "r");
  try {
    const before = await handle.stat();
    const hash = crypto.createHash("sha256");
    const buffer = Buffer.allocUnsafe(1024 * 1024);
    let bytesSinceYield = 0;
    for (;;) {
      const { bytesRead } = await handle.read(buffer, 0, buffer.length, null);
      if (bytesRead === 0) break;
      hash.update(buffer.subarray(0, bytesRead));
      options.progress?.();
      bytesSinceYield += bytesRead;
      if (bytesSinceYield >= yieldEveryBytes) {
        bytesSinceYield = 0;
        await yieldNow();
      }
    }
    const after = await handle.stat();
    options.progress?.();
    if (before.size !== after.size || before.mtimeMs !== after.mtimeMs) throw new Error(`Archive changed while it was being fingerprinted: ${path.basename(filePath)}`);
    return { size: after.size, sha256: hash.digest("hex") };
  } finally {
    await handle.close();
  }
}

function shaFile(filePath, fileSystem = fs) {
  return fingerprintFile(filePath, fileSystem).sha256;
}

function sameInventory(left, right) {
  if (left.length !== right.length) return false;
  const values = new Map(right.map((entry) => [entry.name.toLowerCase(), entry]));
  return left.every((entry) => {
    const other = values.get(entry.name.toLowerCase());
    return other !== undefined && other.size === entry.size && other.sha256 === entry.sha256;
  });
}

function mergeOrder(existing, proposedOrder) {
  if (existing === null) return Buffer.from(`${proposedOrder.join("\r\n")}\r\n`, "utf8");
  const archives = [...proposedOrder];
  const active = new Set(archives.map(name => name.toLowerCase()));
  let index = 0;
  const lines = [];
  for (const entry of existing.toString("utf8").split(/[\r\n]/).map((value) => value.trim()).filter(Boolean)) {
    const comment = entry.startsWith("#") || entry.startsWith(";") || entry.startsWith("//");
    if (entry.toLowerCase().endsWith(".archive") && (!comment || active.has(entry.toLowerCase()))) {
      if (index < archives.length) lines.push(archives[index++]);
    } else {
      lines.push(entry);
    }
  }
  while (index < archives.length) lines.push(archives[index++]);
  return Buffer.from(`${lines.join("\r\n")}\r\n`, "utf8");
}

function sortObject(value) {
  return Object.fromEntries(Object.entries(value).sort(([left], [right]) => left < right ? -1 : left > right ? 1 : 0));
}

function sha(value) {
  return crypto.createHash("sha256").update(value).digest("hex");
}

module.exports = { applyOrderRequest, archiveInventory, archiveInventoryAsync, archiveNames, completeOrder, createContext, createOrderSession, isRelevantDeploymentPath, readArchiveOrder, rollbackOrder, selectDeploymentWinners, sha, shaFile };
