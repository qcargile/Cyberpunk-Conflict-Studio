using ConflictStudio.App;
using ConflictStudio.Core;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using static ConflictStudio.App.Tests.SetupWindow;

namespace ConflictStudio.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ArchiveTreeViewportTests
{
    [TestMethod]
    public void OffscreenFindAndExpandedBranchesSurviveRecyclingWithoutMaterializingTheWholeTree()
    {
        WithWindow((window, _) =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Invoke(string name) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, []);
            void Flush()
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            ShowWindow(window);
            string[] names = Enumerable.Range(0, 1100).Select(i => $"pack-{i:D4}.archive").ToArray();
            var inventory = names.Select((name, index) => new Mo2Archive($"Supplier {index}", name, name, 1, new string('a', 64))).ToArray();
            var resources = names.Select((name, index) => new ResourceProvider(name, (ulong)(index % 550 + 1), "shared.mesh", new string(index < 550 ? 'a' : 'b', 40))).ToArray();
            var summaries = ArchiveResourceIndexBuilder.Build(resources, inventory, names);
            ProfileScanReceipt scan = new(2, "Large", DateTimeOffset.UtcNow, [], names, [], [], [], [], [], [], [], [], [], [], ArchiveSummaries: summaries, ArchiveInventory: inventory);
            typeof(MainWindow).GetField("_receipt", flags)!.SetValue(window, scan);
            typeof(MainWindow).GetField("_archiveRelationshipResources", flags)!.SetValue(window, resources);
            Invoke("UpdateShell");
            ((ArchiveOrderWorkspaceViewModel)window.DataContext).SetProposedOrder(names);
            Invoke("RefreshArchiveRail");
            var model = (ArchiveConflictTreeViewModel)typeof(MainWindow).GetField("_archiveTree", flags)!.GetValue(window)!;
            model.Load(summaries);
            Invoke("ApplyArchiveTreeFilter");
            Flush();

            var tree = Get<TreeView>(window, "ArchiveConflictTreeView");
            var rail = Get<ListBox>(window, "ArchiveOrderListBox");
            var search = Get<TextBox>(window, "ArchiveSearchTextBox");
            var markers = Get<ArchiveOverviewBar>(window, "ConflictOverviewBar");
            var scroll = Get<ScrollBar>(window, "ConflictScrollBar");
            TreeViewItem? Row(int index) => tree.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
            Assert.HasCount(names.Length, tree.Items);
            Assert.IsNull(Row(1099));
            Assert.IsTrue(scroll.Maximum > names.Length);
            search.Text = names[0];
            Flush();
            double collapsed = markers.Entries.Single(entry => entry.Position == 550).TrackRatio!.Value;
            Row(0)!.IsExpanded = true;
            Flush();
            ((TreeViewItem)Row(0)!.ItemContainerGenerator.ContainerFromIndex(0)).IsExpanded = true;
            Flush();
            Assert.IsTrue(markers.Entries.Single(entry => entry.Position == 550).TrackRatio > collapsed);

            search.Text = "Supplier 1099";
            Flush();
            Assert.AreEqual(names[1099], ((ArchiveConflictNode)tree.SelectedItem).ArchiveName);
            Assert.AreEqual(1099, rail.SelectedIndex);
            Assert.IsTrue(scroll.Value > scroll.Maximum / 2);
            Assert.IsFalse(Row(1099)!.IsExpanded);
            Assert.IsNull(Row(0));
            Assert.IsTrue(markers.Entries.Single(entry => entry.Position == 1099).TrackRatio > .99);
            Assert.IsTrue(markers.Entries.Single(entry => entry.Position == 549).TrackRatio is > .48 and < .52);

            scroll.Value = 0;
            Flush();
            Assert.IsTrue(Row(0)!.IsExpanded);
            Assert.IsTrue(((TreeViewItem)Row(0)!.ItemContainerGenerator.ContainerFromIndex(0)).IsExpanded);
            search.Text = "No such supplier";
            Flush();
            Assert.IsNull(tree.SelectedItem);
            Assert.AreEqual(-1, rail.SelectedIndex);
            search.Text = names[1];
            Flush();
            Assert.AreEqual(1, rail.SelectedIndex);
            Assert.AreEqual(names[1], ((ArchiveConflictNode)tree.SelectedItem).ArchiveName);
        });
    }
}
