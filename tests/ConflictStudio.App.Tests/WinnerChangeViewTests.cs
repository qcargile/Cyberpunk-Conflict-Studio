using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using static ConflictStudio.App.Tests.SetupWindow;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class WinnerChangeViewTests
{
    [TestMethod]
    public void ContentFollowsTheTwoActualSuppliersAndRequiresComparableEvidence()
    {
        ArchiveWinnerDelta[] changes =
        [
            new(1, "same.mesh", "A.archive", "C.archive"),
            new(2, "mixed.mesh", "A.archive", "C.archive"),
            new(3, "uncertain.mesh", "Unresolved", "C.archive"),
            new(4, "missing.mesh", "A.archive", "C.archive")
        ];
        ResourceConflict? Resolve(ulong hash) => hash == 4 ? null : new(hash, "file", ResourceConflictKind.Divergent, "A.archive",
        [
            new("A.archive", hash, "file", "a", ProviderName: "Day"),
            new("B.archive", hash, "file", "b", ProviderName: "Evening"),
            new("C.archive", hash, "file", hash == 2 ? null : "a", ProviderName: "Night", CookedPayloadSha256: "a")
        ]);
        var view = new WinnerChangeView(changes, Resolve);
        Assert.AreEqual(ArchivePayloadRelation.Identical, view[1].Content);
        Assert.AreEqual(ArchivePayloadRelation.Unknown, view[2].Content);
        Assert.AreEqual(ArchivePayloadRelation.Unknown, view[3].Content);
        Assert.AreEqual(ArchivePayloadRelation.Unknown, view[4].Content);
        Assert.AreEqual("Night", view[3].Pair.After);
        Assert.AreEqual("Unresolved", view[3].Pair.Before);
        Assert.AreEqual(3UL, view.Filter("0x3", null).Single().ResourceHash);
        Assert.AreEqual(1UL, view.Filter("IDENTICAL", null).Single().ResourceHash);
        Assert.HasCount(2, view.Filter("night", new WinnerPair("Day", "Night")));
        Assert.IsEmpty(view.Filter("evening", null));
    }

    [TestMethod]
    public void LargePreviewKeepsTheEntireOrderWhenNarrowedAndDiscardsOutdatedResults()
    {
        WithWindow((window, root) =>
        {
            ShowWindow(window);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            string[] order = ["A.archive", "B.archive", "C.archive"];
            string[] mods = ["Day", "Evening", "Night"];
            var archives = order.Select((name, index) => new Mo2Archive(mods[index], name, Path.Combine(root, name), 1, new string('a', 64))).ToArray();
            List<ResourceProvider> providers = [];
            for (ulong i = 1; i <= 1000; i++)
            {
                int first = i <= 620 ? 0 : 1;
                string name = $"base/streets/{i:D4}.mesh";
                providers.Add(new(order[first], i, name, new string('a', 40), ProviderName: mods[first]));
                providers.Add(new(order[2], i, name, i == 1 ? null : new string(i % 2 == 0 ? 'a' : 'b', 40), ProviderName: mods[2]));
            }
            var conflicts = ResourceConflictAnalyzer.Analyze(providers, order);
            var summaries = ArchiveResourceIndexBuilder.Build(providers, archives, order);
            var evidence = new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.FilenameFallback, null, null, "Filename order");
            ProfileScanReceipt receipt = new(2, "Manual", DateTimeOffset.UtcNow, mods, order, [], conflicts, [], [], [], [], [], [], [], [],
                InstallationId: ProfileInstallationIdentity.Create("Manual", root), ArchiveSummaries: summaries, ArchiveOrderEvidence: evidence,
                ArchiveInventory: archives, EditableArchiveInventory: archives, EditableArchiveOrder: order, EditableArchiveOrderEvidence: evidence, ManagerKind: ModManagerKind.Manual);
            var load = (Task)typeof(MainWindow).GetMethod("LoadReceipt", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [receipt, root, new ManualProfileOption("Manual", root), false])!;
            PumpUntil(() => load.IsCompleted);
            load.GetAwaiter().GetResult();
            PumpUntil(() => window.InvestigationReady.IsCompleted);
            var model = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            try
            {
                Get<ListBox>(window, "ArchiveOrderListBox").SelectedIndex = 2;
                ClickVisible(window, "MoveTopButton");
                Assert.IsTrue(model.CanApply, model.PreviewStatus);
                ClickVisible(window, "WinnerChangesButton");
                window.UpdateLayout();
                var grid = Get<DataGrid>(window, "WinnerChangesGrid");
                var groups = Get<ComboBox>(window, "WinnerSuppliers");
                var search = Get<TextBox>(window, "WinnerQuery");
                Assert.HasCount(1000, grid.Items);
                Assert.IsTrue(grid.IsVisible && grid.ActualHeight > 60);
                StringAssert.Contains(Get<TextBlock>(window, "WinnerSummary").Text, "499 different");
                StringAssert.Contains(Get<TextBlock>(window, "WinnerSummary").Text, "500 identical");
                StringAssert.Contains(Get<TextBlock>(window, "WinnerSummary").Text, "1 unknown");
                StringAssert.Contains(Get<TextBlock>(window, "LargestWinnerGroup").Text, "620 · Day → Night");
                groups.SelectedIndex = 1;
                Assert.HasCount(620, grid.Items);
                search.Text = "Evening";
                Assert.IsEmpty(grid.Items);
                StringAssert.Contains(Get<TextBlock>(window, "WinnerScope").Text, "full order");
                Assert.IsTrue(Get<Button>(window, "ApplyArchiveOrderButton").IsEnabled);
                ClickVisible(window, "ClearWinnerFilters");
                search.Text = "B.archive";
                Assert.HasCount(380, grid.Items);
                search.Text = "Evening";
                Assert.HasCount(380, grid.Items);
                search.Text = "0991.mesh";
                grid.SelectedIndex = 0;
                Assert.AreEqual(991UL, ((ArchiveWinnerDelta)grid.Items.Cast<object>().Single()).ResourceHash);
                window.UpdateLayout();
                Assert.AreEqual("Different", ((TextBlock)grid.Columns[3].GetCellContent(grid.SelectedItem)).Text);
                ClickVisible(window, "InspectWinnerButton");
                window.UpdateLayout();
                Assert.IsTrue(Get<Border>(window, "ArchiveInspector").IsVisible);
                StringAssert.Contains(Get<TextBlock>(window, "ResourceIdentity").Text, "991");
                Assert.HasCount(2, Get<DataGrid>(window, "ResourceSources").Items);
                ClickVisible(window, "InspectorBack");
                Assert.AreEqual("0991.mesh", search.Text);
                Assert.AreEqual(991UL, ((ArchiveWinnerDelta)grid.SelectedItem).ResourceHash);
                Assert.HasCount(1000, model.WinnerDeltas);
                Assert.AreEqual(order[2], model.ProposedOrder[0]);
                Get<ListBox>(window, "ArchiveOrderListBox").SelectedIndex = 2;
                ClickVisible(window, "MoveTopButton");
                window.UpdateLayout();
                Assert.AreEqual("", search.Text);
                Assert.IsFalse(Get<Button>(window, "InspectWinnerButton").IsEnabled);
                Assert.HasCount(620, grid.Items);
                Assert.HasCount(620, model.WinnerDeltas);
                Assert.IsTrue(grid.Items.Cast<ArchiveWinnerDelta>().All(item => item.ResourceHash <= 620));
                ClickVisible(window, "ResetArchiveOrderButton");
                window.UpdateLayout();
                Assert.IsFalse(Get<Border>(window, "WinnerChangesPanel").IsVisible);
                Assert.IsEmpty(grid.Items);
                Assert.AreEqual("", search.Text);
                CollectionAssert.AreEqual(order, model.ProposedOrder.ToArray());
            }
            finally { model.ClearProfileState(); }
        });
    }
}
