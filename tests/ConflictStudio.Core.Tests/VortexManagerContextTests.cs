using ConflictStudio.Core;
using System.IO;
using System.Text.Json;

namespace ConflictStudio.Core.Tests;

[TestClass]
public sealed class VortexManagerContextTests
{
    [TestMethod]
    public void ContextIdMatchesVortexBridgeUnicodeAndEscaping()
    {
        VortexManagerContext context = new(1, "", DateTimeOffset.UtcNow, "p", "V🌃\u3000\u00a0\u000b\\u1234", @"D:\Game", @"D:\Stage", true,
            [new("b", "夜", @"D:\Stage\b", 1), new("a", "夜", @"D:\Stage\a", 0)],
            new() { ["z.archive"] = "b", ["a.archive"] = "a" }, ["z.archive", "a.archive"], null,
            DeploymentInventoryComplete: true, DeploymentFileCount: 2, RelevantDeploymentFileCount: 2);
        const string bridgeId = "b597b2537f73378907c69171c9c4f2ad13aae4a26b2b2bf14bdd7a310c077ef9";
        Assert.AreEqual(bridgeId, VortexManagerContextStore.ComputeContextId(context));
        Assert.AreNotEqual(bridgeId, VortexManagerContextStore.ComputeContextId(context with { ProfileName = context.ProfileName.Replace("\\u1234", "\u1234", StringComparison.Ordinal) }));
    }

    [TestMethod]
    public void CompleteDeploymentMapTreatsAbsentPathsAsGameFilesOnly()
    {
        Dictionary<string, string> winners = new(StringComparer.OrdinalIgnoreCase);

        Assert.IsFalse(VortexDeploymentFiles.IsEffective("alpha", "r6\\scripts\\ghost.reds", winners));
        Assert.IsTrue(VortexDeploymentFiles.IsEffective("game-directory", "r6\\scripts\\base.reds", winners));
        Assert.IsTrue(VortexDeploymentFiles.IsEffective("alpha", "r6\\scripts\\ghost.reds", null));
    }
    [TestMethod]
    public void ReadAcceptsFreshProfileAndAuthoritativeDeploymentWinners()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-context-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string alpha = Path.Combine(staging, "Alpha");
            string beta = Path.Combine(staging, "Beta");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(alpha);
            Directory.CreateDirectory(beta);
            VortexManagerContext expected = Context(game, staging, [new("alpha", "Alpha", alpha, 0), new("beta", "Beta", beta, 1)], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["r6\\scripts\\shared.reds"] = "beta" });
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(expected));

            VortexManagerContext actual = VortexManagerContextStore.Read(path);

            Assert.AreEqual("Standard", actual.ProfileName);
            Assert.IsTrue(actual.DeploymentFresh);
            Assert.AreEqual("beta", actual.DeployedWinners["r6\\scripts\\shared.reds"]);
            Assert.AreEqual(2, actual.Providers.Length);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadAcceptsDuplicateArchiveEntriesForRepair()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-context-repair-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            VortexManagerContext changed = Context(game, staging, [], new Dictionary<string, string>()) with { ArchiveOrder = ["Alpha.archive", "Alpha.archive"] };
            VortexManagerContext context = changed with { ContextId = VortexManagerContextStore.ComputeContextId(changed) };
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(context));

            VortexManagerContext actual = VortexManagerContextStore.Read(path);

            Assert.HasCount(2, actual.ArchiveOrder);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadRejectsProviderOutsideTheDeclaredStagingRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-escape-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(outside);
            VortexManagerContext context = Context(game, staging, [new("alpha", "Alpha", outside, 0)], new Dictionary<string, string>());
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(context));

            Assert.Throws<InvalidDataException>(() => VortexManagerContextStore.Read(path));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadKeepsAMissingProviderForScanDiagnostics()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-missing-provider-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string missing = Path.Combine(staging, "Missing");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            VortexManagerContext context = Context(game, staging, [new("missing", "Missing provider", missing, 0)], new Dictionary<string, string>());
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(context));

            VortexManagerContext actual = VortexManagerContextStore.Read(path);

            Assert.AreEqual(missing, actual.Providers.Single().RootPath);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadRejectsWinnerWhoseProviderIsNotActive()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-winner-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string alpha = Path.Combine(staging, "Alpha");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(alpha);
            VortexManagerContext context = Context(game, staging, [new("alpha", "Alpha", alpha, 0)], new Dictionary<string, string> { ["r6\\scripts\\shared.reds"] = "missing" });
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(context));

            Assert.Throws<InvalidDataException>(() => VortexManagerContextStore.Read(path));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void ReadDisambiguatesDuplicateProviderNamesWithTheirIds()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-names-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string alpha = Path.Combine(staging, "Alpha");
            string beta = Path.Combine(staging, "Beta");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(alpha);
            Directory.CreateDirectory(beta);
            VortexManagerContext context = Context(game, staging, [new("alpha", "Same name", alpha, 0), new("beta", "Same name", beta, 1)], new Dictionary<string, string>());
            string path = Path.Combine(root, "context.json");
            File.WriteAllText(path, JsonSerializer.Serialize(context));

            VortexManagerContext actual = VortexManagerContextStore.Read(path);

            Assert.AreEqual("Same name [alpha]", actual.Providers[0].Name);
            Assert.AreEqual("Same name [beta]", actual.Providers[1].Name);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardRejectsAStillDeployedVortexProfileInTheSameGameRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-mo2-overlap-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string provider = Path.Combine(staging, "Alpha");
            string source = Path.Combine(provider, "r6", "scripts", "shared.reds");
            string deployed = Path.Combine(game, "r6", "scripts", "shared.reds");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.CreateDirectory(Path.GetDirectoryName(deployed)!);
            File.WriteAllText(source, "deployed");
            File.WriteAllText(deployed, "deployed");
            VortexManagerContext changed = Context(game, staging, [new("alpha", "Alpha", provider, 0)], new Dictionary<string, string> { ["r6\\scripts\\shared.reds"] = "alpha", ["r6\\scripts\\absent.reds"] = "alpha" }) with { ProfileName = "Vortex Default" };
            VortexManagerContext context = changed with { ContextId = VortexManagerContextStore.ComputeContextId(changed) };
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, JsonSerializer.Serialize(context));

            CrossManagerDeploymentException exception = Assert.ThrowsExactly<CrossManagerDeploymentException>(() => VortexDeploymentGuard.RequireNoDeployment(game, contextPath));

            StringAssert.Contains(exception.Message, "Vortex Default");
            StringAssert.Contains(exception.Message, "1 deployed file");
            StringAssert.Contains(exception.Message, "Purge");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardDoesNotDemandPurgeForAStaleWinnerPathOwnedByDifferentBytes()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-stale-winner-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string provider = Path.Combine(staging, "Alpha");
            string source = Path.Combine(provider, "r6", "scripts", "shared.reds");
            string deployed = Path.Combine(game, "r6", "scripts", "shared.reds");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.CreateDirectory(Path.GetDirectoryName(deployed)!);
            File.WriteAllText(source, "old-vortex-bytes");
            File.WriteAllText(deployed, "current-mo2-bytes");
            VortexManagerContext context = Context(game, staging, [new("alpha", "Alpha", provider, 0)], new Dictionary<string, string> { ["r6\\scripts\\shared.reds"] = "alpha" });
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, JsonSerializer.Serialize(context));

            VortexDeploymentGuard.RequireNoDeployment(game, contextPath);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardIgnoresACorruptContextThatCannotBeMatchedToTheGame()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-corrupt-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, "invalid");

            VortexDeploymentGuard.RequireNoDeployment(game, contextPath);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardBlocksACorruptContextThatStillNamesTheSameGame()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-corrupt-matching-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, JsonSerializer.Serialize(new { gameRoot = game, schemaVersion = "bad" }));

            CrossManagerDeploymentException exception = Assert.ThrowsExactly<CrossManagerDeploymentException>(() => VortexDeploymentGuard.RequireNoDeployment(game, contextPath));

            StringAssert.Contains(exception.Message, "cannot confirm");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardBlocksAMatchingWinnerWhoseStagedSourceIsMissing()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-missing-staged-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            string provider = Path.Combine(staging, "Alpha");
            string deployed = Path.Combine(game, "r6", "scripts", "shared.reds");
            Directory.CreateDirectory(Path.GetDirectoryName(deployed)!);
            Directory.CreateDirectory(provider);
            File.WriteAllText(deployed, "deployed");
            VortexManagerContext context = Context(game, staging, [new("alpha", "Alpha", provider, 0)], new Dictionary<string, string> { ["r6\\scripts\\shared.reds"] = "alpha" });
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, JsonSerializer.Serialize(context));

            CrossManagerDeploymentException exception = Assert.ThrowsExactly<CrossManagerDeploymentException>(() => VortexDeploymentGuard.RequireNoDeployment(game, contextPath));

            StringAssert.Contains(exception.Message, "cannot confirm");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void Mo2GuardAllowsAContextForAnotherGameOrACompletedPurge()
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-mo2-clean-" + Guid.NewGuid().ToString("N"));
        try
        {
            string game = Path.Combine(root, "game");
            string otherGame = Path.Combine(root, "other-game");
            string staging = Path.Combine(root, "staging");
            string provider = Path.Combine(staging, "Alpha");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(otherGame);
            Directory.CreateDirectory(provider);
            VortexManagerContext context = Context(otherGame, staging, [new("alpha", "Alpha", provider, 0)], new Dictionary<string, string> { ["r6\\scripts\\absent.reds"] = "alpha" });
            string contextPath = Path.Combine(root, "context.json");
            File.WriteAllText(contextPath, JsonSerializer.Serialize(context));

            VortexDeploymentGuard.RequireNoDeployment(game, contextPath);
            VortexDeploymentGuard.RequireNoDeployment(otherGame, contextPath);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static VortexManagerContext Context(string game, string staging, VortexProviderContext[] providers, IReadOnlyDictionary<string, string> winners)
    {
        VortexManagerContext context = new(1, string.Empty, new DateTimeOffset(2026, 8, 29, 18, 0, 0, TimeSpan.Zero), "profile-1", "Standard", game, staging, true, providers, new Dictionary<string, string>(winners, StringComparer.OrdinalIgnoreCase), ["Alpha.archive", "Beta.archive"], null);
        return context with { ContextId = VortexManagerContextStore.ComputeContextId(context) };
    }
}
