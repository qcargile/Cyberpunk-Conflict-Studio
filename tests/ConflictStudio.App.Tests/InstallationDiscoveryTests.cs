using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class InstallationDiscoveryTests
{
    [TestMethod]
    public void DiscoveryKeepsDistinctInstancesWithMatchingProfilesAndDeduplicatesRecognizedGameRoots()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string game = Path.Combine(root, "Cyberpunk 2077");
            Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "content"));
            string instances = Path.Combine(root, "ModOrganizer");
            string first = Path.Combine(root, "Portable");
            string second = Path.Combine(instances, "Night City");
            string other = Path.Combine(instances, "Skyrim");
            string nested = Path.Combine(other, "Ignored");
            foreach (string location in new[] { first, second, other, nested })
            {
                Directory.CreateDirectory(Path.Combine(location, "profiles", "Street Kid"));
                File.WriteAllText(Path.Combine(location, "profiles", "Street Kid", "modlist.txt"), "+Alpha\n");
                File.WriteAllText(Path.Combine(location, "ModOrganizer.ini"),
                    $"gameName={(location == other ? "Skyrim" : "Cyberpunk 2077")}\ngamePath={game}\nselected_profile=@ByteArray(Street Kid)\n");
            }
            string bridge = Path.Combine(root, "context.json");
            File.WriteAllText(bridge, "not a usable context");
            WorkspacePreference preference = new(first, "Street Kid");
            InstallationCandidate[] choices = InstallationDiscovery.Find(first, Path.Combine(root, "studio.exe"), instances, bridge, preference, game, CancellationToken.None);
            Assert.HasCount(4, choices);
            Assert.AreEqual(first, choices[0].Root);
            Assert.AreEqual(second, choices.Single(choice => choice.Manager == ModManagerKind.Mo2 && choice.Root != first).Root);
            Assert.AreEqual(game, choices.Single(choice => choice.Manager == ModManagerKind.Manual).Root);
            Assert.AreEqual(bridge, choices.Single(choice => choice.Manager == ModManagerKind.Vortex).Root);
            Assert.IsFalse(File.Exists(Path.Combine(root, "context-request.json")));
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => InstallationDiscovery.Find(first, Path.Combine(root, "studio.exe"), instances, bridge, preference, game, cancelled.Token));
        }
        finally { Directory.Delete(root, true); }
    }
}
