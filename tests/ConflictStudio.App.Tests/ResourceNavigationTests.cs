using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using static ConflictStudio.App.Tests.SetupWindow;

namespace ConflictStudio.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ResourceNavigationTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void LooseWinnerChangesOpenTheirCurrentGroupOncePerPath(int changedPaths)
    {
        WithWindow((window, root) =>
        {
            ShowWindow(window);
            VirtualFileShadow Shadow(string path, string first, string second, char fingerprint) =>
                new(path, first, VirtualFileRelation.Different,
                    [new(first, Path.Combine(root, first, path), 1, new string(fingerprint, 64), 1),
                     new(second, Path.Combine(root, second, path), 1, new string('f', 64), 0)]);
            var original = Scan(root, true);
            string[] paths = Enumerable.Range(1, changedPaths).Select(index => $"clouds-{index}.ini").ToArray();
            var previous = original with
            {
                ActiveProviders = ["Weather", "Sky", "Fog"],
                VirtualFileShadows = [.. paths.Select(path => Shadow(path, "Weather", "Sky", 'a')), Shadow("fog.ini", "Fog", "Weather", 'c')]
            };
            var current = previous with
            {
                ScannedAtUtc = previous.ScannedAtUtc.AddMinutes(1),
                VirtualFileShadows = [.. paths.Select(path => Shadow(path, "Sky", "Weather", 'b')), Shadow("fog.ini", "Fog", "Weather", 'd')]
            };
            ProfileScanReceiptPersistence.Save(Path.Combine(root, "state", "receipts", current.InstallationId!, current.ProfileName), previous);
            var load = (Task)typeof(MainWindow).GetMethod("LoadReceipt", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [current, root, new ManualProfileOption(current.ProfileName, root), false])!;
            PumpUntil(() => load.IsCompleted);
            load.GetAwaiter().GetResult();
            PumpUntil(() => window.InvestigationReady.IsCompleted);
            ClickVisible(window, "ChangesTile");
            var filter = Get<ComboBox>(window, "HistoryFilterComboBox");
            PumpUntil(() => filter.IsVisible && filter.IsEnabled);
            filter.SelectedItem = filter.Items.Cast<ComboBoxItem>().Single(item => item.Tag?.ToString() == "Winners");
            var grid = Get<DataGrid>(window, "HistoryDataGrid");
            var rows = grid.Items.Cast<HistoryInspection>().ToArray();
            CollectionAssert.AreEquivalent(paths, rows.Select(row => row.Target).ToArray());
            foreach (var row in rows)
            {
                StringAssert.Contains(row.BeforeText, "Weather");
                StringAssert.Contains(row.AfterText, "Sky");
                grid.SelectedItem = row;
                ClickVisible(window, "OpenHistoryFindingButton");
                var findings = Get<DataGrid>(window, "WorkQueueDataGrid");
                PumpUntil(() => findings.IsVisible);
                var selected = (ConflictWorkItem)findings.SelectedItem;
                Assert.AreEqual("Sky", selected.Winner);
                CollectionAssert.AreEquivalent(paths, selected.RelatedTargets);
                ClickVisible(window, "BackButton");
                PumpUntil(() => grid.IsVisible);
                Assert.AreSame(row, grid.SelectedItem);
            }
        });
    }

    [TestMethod]
    public void SearchAndComparisonOpenOnlyTheSelectedResourceAndKeepTheirContext()
    {
        WithWindow((window, root) =>
        {
            ShowWindow(window);
            var previous = Scan(root, false);
            var current = Scan(root, true);
            var decisions = new EvidenceDecisionStore(Path.Combine(root, "state", "decisions"));
            decisions.Review(previous.InstallationId!, previous.ProfileName, ConflictWorkQueueBuilder.Build(previous, []).Single(item => item.Surface == ConflictSurface.VirtualFile), "Accepted older override", DateTimeOffset.UtcNow);
            string history = Path.Combine(root, "state", "receipts", current.InstallationId!, current.ProfileName);
            ProfileScanReceiptPersistence.Save(history, previous);
            new ScanBaselineStore(history).Pin(current);
            var load = (Task)typeof(MainWindow).GetMethod("LoadReceipt", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [current, root, new ManualProfileOption(current.ProfileName, root), false])!;
            PumpUntil(() => load.IsCompleted);
            load.GetAwaiter().GetResult();
            PumpUntil(() => window.InvestigationReady.IsCompleted);
            ClickVisible(window, "GlobalFindButton");
            var query = Get<TextBox>(window, "GlobalSearch");
            var results = Get<ListBox>(window, "SearchResults");
            query.Text = "same.mesh";
            PumpUntil(() => results.Items.Count > 0);
            Assert.HasCount(5, results.Items);
            var target = results.Items.Cast<ScanMatch>().Single(item => item.ResourceHash == 22 && item.Archive == "B.archive");
            results.SelectedItem = target;
            ClickVisible(window, "OpenSearchResult");
            StringAssert.Contains(Get<TextBlock>(window, "ResourceIdentity").Text, "Resource 22 ");
            var suppliers = Get<DataGrid>(window, "ResourceSources");
            Assert.HasCount(2, suppliers.Items);
            Assert.IsNotNull(suppliers.SelectedItem);
            Assert.AreEqual("B.archive", suppliers.SelectedItem.GetType().GetProperty("ArchiveName")!.GetValue(suppliers.SelectedItem));
            ClickVisible(window, "InspectorBack");
            Assert.IsTrue(results.IsVisible);
            Assert.AreSame(target, results.SelectedItem);
            Assert.AreEqual("same.mesh", query.Text);
            ClickVisible(window, "BackButton");
            ClickVisible(window, "ChangesTile");
            var grid = Get<DataGrid>(window, "HistoryDataGrid");
            PumpUntil(() => grid.IsVisible);
            Assert.AreEqual(grid.Items.Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), Get<TextBlock>(window, "ChangesValue").Text);
            Assert.AreEqual(2, grid.Items.OfType<HistoryInspection>().Count());
            var changed = grid.Items.OfType<ScanHistoryEntry>().Single(row => row.After?.ResourceHash == 22);
            Assert.AreEqual(ScanHistoryChangeKind.Changed, changed.ChangeKind);
            Assert.IsTrue(changed.WinnerChanged);
            grid.SelectedItem = changed;
            ClickVisible(window, "OpenHistoryFindingButton");
            StringAssert.Contains(Get<TextBlock>(window, "ResourceIdentity").Text, "Resource 22 ");
            ClickVisible(window, "InspectorBack");
            Assert.IsTrue(grid.IsVisible);
            Assert.AreSame(changed, grid.SelectedItem);
            void Scope(string tag)
            {
                var box = Get<ComboBox>(window, "HistoryFilterComboBox");
                box.SelectedItem = box.Items.Cast<ComboBoxItem>().Single(item => item.Tag?.ToString() == tag);
            }
            Scope("Winners");
            var winners = grid.Items.Cast<HistoryInspection>().ToArray();
            Assert.HasCount(3, winners);
            var replaced = winners.Single(row => row.ResourceHash == 22);
            StringAssert.Contains(replaced.BeforeText, "Old textures");
            StringAssert.Contains(replaced.AfterText, "New textures");
            grid.SelectedItem = winners.Single(row => row.ResourceHash == 33);
            ClickVisible(window, "OpenHistoryFindingButton");
            StringAssert.Contains(Get<TextBlock>(window, "ResourceIdentity").Text, "Resource 33 ");
            Assert.HasCount(1, suppliers.Items);
            ClickVisible(window, "InspectorBack");
            Scope("Providers");
            Assert.HasCount(2, grid.Items);
            grid.SelectedItem = grid.Items.Cast<HistoryInspection>().Single(row => row.Target == "Old textures");
            Assert.IsFalse(Get<Button>(window, "OpenHistoryFindingButton").IsEnabled);
            grid.SelectedItem = grid.Items.Cast<HistoryInspection>().Single(row => row.Target == "New textures");
            ClickVisible(window, "OpenHistoryFindingButton");
            Assert.IsTrue(results.IsVisible);
            ClickVisible(window, "BackButton");
            Scope("Unlisted");
            Assert.AreEqual("B.archive", grid.Items.Cast<HistoryInspection>().Single().Target);
            ClickVisible(window, "OpenHistoryFindingButton");
            Assert.AreEqual("B.archive", ((ArchiveRailItem)Get<ListBox>(window, "ArchiveOrderListBox").SelectedItem).ArchiveName);
            ClickVisible(window, "BackButton");
            PumpUntil(() => grid.IsVisible);
            Scope("Expired");
            Assert.AreEqual("shared.ini", grid.Items.Cast<HistoryInspection>().Single().Target);
            ClickVisible(window, "OpenHistoryFindingButton");
            PumpUntil(() => Get<DataGrid>(window, "WorkQueueDataGrid").IsVisible);
            var finding = (ConflictWorkItem)Get<DataGrid>(window, "WorkQueueDataGrid").SelectedItem;
            Assert.AreEqual("shared.ini", finding.Target);
            Assert.AreEqual("Accepted older override", finding.PreviousReview?.Rationale);
            ClickVisible(window, "BackButton");
            PumpUntil(() => grid.IsVisible);
            Scope("Winners");
            var reference = Get<ComboBox>(window, "HistoryReferenceComboBox");
            reference.SelectedItem = reference.Items.Cast<ComboBoxItem>().Single(item => item.Tag?.ToString() == "baseline");
            PumpUntil(() => window.InvestigationReady.IsCompleted);
            Assert.IsEmpty(grid.Items);
        });
    }

    [TestMethod]
    public void ThreeWaySearchCountsMiddleAndIdenticalCopiesOnce()
    {
        string[] order = ["A.archive", "B.archive", "C.archive"];
        Mo2Archive[] archives = order.Select(name => new Mo2Archive(name, name, name, 1, new string('a', 64))).ToArray();
        ResourceProvider[] providers = [new(order[0], 11, "base.mesh", "a"), new(order[1], 11, "base.mesh", "b"), new(order[2], 11, "base.mesh", "a")];
        var receipt = Scan(Path.GetTempPath(), true) with
        {
            ArchiveOrder = order,
            ArchiveSummaries = ArchiveResourceIndexBuilder.Build(providers, archives, order)
        };
        var matches = ScanSearch.Find(receipt, [], "", null, "Archives", CancellationToken.None).ToArray();
        StringAssert.Contains(matches[1].Detail, "Wins 0  ·  Loses 1");
        StringAssert.Contains(matches[2].Detail, "Loses 0  ·  Identical 1");
        var files = ScanSearch.Find(receipt, [], "11", null, "Resources", CancellationToken.None).ToArray();
        Assert.HasCount(3, files);
        Assert.AreEqual("C.archive", files[2].Archive);
        Assert.AreEqual(11UL, files[2].ResourceHash);
    }

    private static ProfileScanReceipt Scan(string root, bool current)
    {
        string[] names = ["A.archive", "B.archive"];
        string[] mods = [current ? "New textures" : "Old textures", "Other"];
        var archives = names.Select((name, index) => new Mo2Archive(mods[index], name, Path.Combine(root, name), 1, new string('a', 64))).ToArray();
        List<ResourceProvider> resources = [];
        foreach (ulong hash in new ulong[] { 11, 22, 33 })
        {
            if (!current || hash != 33) resources.Add(new(names[0], hash, "same.mesh", new string('a', 40), ProviderName: mods[0]));
            resources.Add(new(names[1], hash, "same.mesh", new string(hash == 11 ? 'a' : 'b', 40), ProviderName: mods[1]));
        }
        var order = new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.ManagedModlist, "Game", null, "Archive order")
        {
            UnlistedArchives = current ? [names[1]] : []
        };
        VirtualFileShadow shadow = new("shared.ini", mods[1], VirtualFileRelation.Different,
            [new(mods[1], Path.Combine(root, "other.ini"), 1, new string('a', 64), 1), new(mods[0], Path.Combine(root, "texture.ini"), 1, new string('b', 64), 0)]);
        return new ProfileScanReceipt(2, "Manual", DateTimeOffset.UtcNow.AddMinutes(current ? 0 : -1), mods, names, [],
            ResourceConflictAnalyzer.Analyze(resources, names), [shadow], [], [], [], [], [], [], [],
            InstallationId: ProfileInstallationIdentity.Create("Manual", root), ArchiveSummaries: ArchiveResourceIndexBuilder.Build(resources, archives, names),
            ArchiveOrderEvidence: order, ArchiveInventory: archives, EditableArchiveInventory: archives, EditableArchiveOrder: names,
            EditableArchiveOrderEvidence: order, ManagerKind: ModManagerKind.Manual);
    }
}
