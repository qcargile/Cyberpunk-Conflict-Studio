using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class MainWindowArchiveInteractionTests
{
    private static readonly string[] SelectedRange = ["A.archive", "B.archive", "C.archive"];
    private static readonly string[] SelectedPair = ["A.archive", "B.archive"];

    [TestMethod]
    public void ArchiveActionsRemainReachableWithExpandedWinnersAtMinimumSize()
    {
        RunArchiveSelectionScenario((window, rail, order) =>
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            string root = Directory.CreateTempSubdirectory().FullName;
            try
            {
                var archives = order.Select(name => new Mo2Archive(name, name, Path.Combine(root, name), 1, new string('a', 64))).ToArray();
                Mo2ArchiveProfile profile = new("Profile", Path.Combine(root, "modlist.txt"), archives, order);
                string id = ProfileInstallationIdentity.Create("Manual", root);
                view.LoadProfile(profile, new Mo2ArchiveWriteTarget(profile.ProfileModlistPath, "Game directory", ModManagerKind.Manual), root, () => profile, id);
                ResourceProvider[] resources = [new(order[0], 1, "shared.mesh", "a"), new(order[1], 1, "shared.mesh", "b")];
                view.SetResourceProviders(id, "Profile", resources);
                FieldInfo active = typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var receipt = (ProfileScanReceipt)active.GetValue(window)!;
                active.SetValue(window, receipt with { ResourceConflicts = ResourceConflictAnalyzer.Analyze(resources, order) });
                rail.SelectedIndex = 1;
                ((Expander)window.FindName("MoveArchiveExpander")).IsExpanded = true;
                ((TextBox)window.FindName("ArchiveDestination")).Text = "NovaSc";
                var move = (Button)window.FindName("MoveBeforeButton");
                move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(order[1], view.ProposedOrder[0]);
                Assert.IsTrue(view.CanApply, view.PreviewStatus);
                ((Button)window.FindName("WinnerChangesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                var grid = (DataGrid)window.FindName("WinnerChangesGrid");
                Assert.AreEqual(order[1], ((ArchiveWinnerDelta)grid.Items[0]).AfterWinner);
                var content = (FrameworkElement)window.Content;
                string[] names = ["ApplyArchiveOrderButton", "ResetArchiveOrderButton", "MoveBeforeButton", "WinnerChangesGrid"];
                foreach (string name in names)
                {
                    var control = (FrameworkElement)window.FindName(name);
                    Rect bounds = control.TransformToAncestor(content).TransformBounds(new Rect(control.RenderSize));
                    Assert.IsTrue(control.IsVisible && bounds.Height >= 24 && bounds.Top >= 0 && bounds.Bottom <= content.ActualHeight && bounds.Right <= content.ActualWidth, $"{name} {bounds}");
                }
                grid.SelectedIndex = 0;
                SetupWindow.ClickVisible(window, "InspectWinnerButton");
                Assert.AreEqual("shared.mesh", SetupWindow.Get<TextBlock>(window, "InspectorTitle").Text);
                StringAssert.Contains(SetupWindow.Get<TextBlock>(window, "ResourceIdentity").Text, "Resource 1 ");
                SetupWindow.ClickVisible(window, "InspectorBack");
                Assert.IsTrue(grid.IsVisible);
                Assert.IsTrue(view.HasPendingOrder);
                ((Button)window.FindName("ResetArchiveOrderButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CollectionAssert.AreEqual(order, view.ProposedOrder.ToArray());
                Assert.IsFalse(view.HasPendingOrder);
                rail.SelectedIndex = 0;
                ((TextBox)window.FindName("ArchiveDestination")).Text = order[1];
                ((Button)window.FindName("MoveAfterButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(order[0], view.ProposedOrder[1]);
                ((Button)window.FindName("ResetArchiveOrderButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsFalse(File.Exists(profile.ProfileModlistPath));
            }
            finally
            {
                view.ClearProfileState();
                Directory.Delete(root, true);
            }
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LoadOrderSelectionSurvivesMissingOrVisibleConflictResults(bool showUnique)
    {
        RunArchiveSelectionScenario((window, rail, order) =>
        {
            if (showUnique)
            {
                ((CheckBox)window.FindName("ShowNonConflictingFilesCheckBox")).IsChecked = true;
                typeof(MainWindow).GetMethod("ApplyArchiveTreeFilter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
            }
            rail.SelectedItem = rail.Items.Cast<ArchiveRailItem>().First();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            rail.Focus();
            rail.SelectedItem = rail.Items.Cast<ArchiveRailItem>().Last();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.AreEqual(order[2], ((ArchiveRailItem)rail.SelectedItem).ArchiveName);
            string[] selected = (string[])typeof(MainWindow).GetField("_selectedArchiveNames", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.AreEqual(order[2], selected.Single());
            object? node = typeof(MainWindow).GetField("_selectedArchiveNode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
            if (showUnique) Assert.AreEqual(order[2], ((ArchiveConflictNode)node!).ArchiveName);
            else Assert.IsNull(node);
            Assert.IsTrue(rail.IsKeyboardFocusWithin);
            CollectionAssert.AreEqual(order, ((ArchiveOrderWorkspaceViewModel)window.DataContext).ProposedOrder.ToArray());
        });
    }

    [TestMethod]
    public void DeferredFilterSelectionCannotReplaceANewerLoadOrderChoice()
    {
        RunArchiveSelectionScenario((window, rail, order) =>
        {
            rail.SelectedItem = rail.Items.Cast<ArchiveRailItem>().First();
            typeof(MainWindow).GetMethod("ApplyArchiveTreeFilter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);

            rail.SelectedItem = rail.Items.Cast<ArchiveRailItem>().ElementAt(1);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.AreEqual(order[1], ((ArchiveRailItem)rail.SelectedItem).ArchiveName);
            string[] selected = (string[])typeof(MainWindow).GetField("_selectedArchiveNames", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.AreEqual(order[1], selected.Single());
            Assert.AreEqual(order[1], ((ArchiveConflictNode)((TreeView)window.FindName("ArchiveConflictTreeView")).SelectedItem).ArchiveName);
        });
    }

    [TestMethod]
    public void NewArchiveGuidanceLocatesAdditionsWithoutMovingOrSavingThem()
    {
        Run(() =>
        {
            string applicationData = Path.Combine(Path.GetTempPath(), "conflict-studio-new-archives-" + Guid.NewGuid().ToString("N"));
            MainWindow window = new(applicationData);
            try
            {
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.Show();
                ((TabItem)window.FindName("ArchiveTab")).IsSelected = true;
                string[] order = ["ZExisting.archive", "AExisting.archive", "PeachuNew.archive"];
                string details = "PeachuNew.archive is unlisted. Old.archive is inactive. " + new string('x', 4000);
                ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.ManagedModlist, "Profile", "archive-order.txt", details)
                {
                    UnlistedArchives = ["PeachuNew.archive"], IgnoredEntries = ["Old.archive"], PreserveInactiveArchives = true
                };
                ProfileScanReceipt receipt = new(2, "Profile", DateTimeOffset.UtcNow, [], order, [], [], [], [], [], [], [], [], [], [], ArchiveOrderEvidence: evidence);
                typeof(MainWindow).GetMethod("SetScanLocked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false]);
                typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, receipt);
                typeof(MainWindow).GetMethod("UpdateShell", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                ArchiveOrderWorkspaceViewModel workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
                workspace.SetProposedOrder(order);
                typeof(MainWindow).GetMethod("RefreshArchiveRail", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                typeof(MainWindow).GetMethod("PresentArchiveOrderEvidence", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [evidence]);
                Button find = (Button)window.FindName("FindUnlistedArchivesButton");
                window.UpdateLayout();
                Assert.IsTrue(find.IsEnabled && find.IsVisible, $"Find archives enabled={find.IsEnabled} visible={find.IsVisible} selected={((TabControl)window.FindName("MainTabControl")).SelectedIndex}");
                Assert.IsFalse(((Expander)window.FindName("ArchiveOrderDetailsExpander")).IsExpanded);
                Assert.IsFalse(((TextBlock)window.FindName("ArchiveOrderEvidenceTextBlock")).Text.Contains("PeachuNew.archive", StringComparison.Ordinal));
                Assert.AreEqual(evidence.Message, ((TextBlock)window.FindName("ArchiveOrderDetailsTextBlock")).Text);
                window.UpdateLayout();
                Assert.IsLessThan(180d, ((Border)window.FindName("ArchiveOrderEvidenceBorder")).ActualHeight);

                find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                ListBox rail = (ListBox)window.FindName("ArchiveOrderListBox");
                Assert.AreEqual("PeachuNew.archive", ((ArchiveRailItem)rail.SelectedItems.Cast<object>().Single()).ArchiveName);
                Assert.AreEqual("PeachuNew.archive", rail.Items.Cast<ArchiveRailItem>().Single(value => value.IsUnlisted).ArchiveName);
                CollectionAssert.AreEqual(order, workspace.ProposedOrder.ToArray());
                Assert.IsFalse(workspace.CanApply);
                typeof(MainWindow).GetMethod("SetScanLocked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [true]);
                Assert.IsFalse(find.IsEnabled);
                typeof(MainWindow).GetMethod("InvalidateReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                Assert.AreEqual(Visibility.Collapsed, find.Visibility);
            }
            finally
            {
                window.Close();
                if (Directory.Exists(applicationData)) Directory.Delete(applicationData, true);
            }
        });
    }

    [TestMethod]
    public void MinimumEditorWindowKeepsStatusAndSaveVisible()
    {
        Run(() =>
        {
            string applicationData = Path.Combine(Path.GetTempPath(), "conflict-studio-editor-layout-" + Guid.NewGuid().ToString("N"));
            MainWindow owner = new(applicationData);
            SourceEditorSettingsWindow? editor = null;
            try
            {
                owner.Show();
                editor = new(owner, new SourceEditorPreferenceStore(applicationData));
                editor.Width = editor.MinWidth;
                editor.Height = editor.MinHeight;
                editor.Show();
                editor.UpdateLayout();
                FrameworkElement root = (FrameworkElement)editor.Content;
                TextBlock status = (TextBlock)editor.FindName("EditorSettingsStatusTextBlock");
                Button save = (Button)editor.FindName("SaveEditorButton");
                Rect statusBounds = status.TransformToAncestor(root).TransformBounds(new Rect(status.RenderSize));
                Rect saveBounds = save.TransformToAncestor(root).TransformBounds(new Rect(save.RenderSize));
                Assert.IsTrue(statusBounds.Height >= 28 && statusBounds.Bottom <= saveBounds.Top);
                Assert.IsTrue(saveBounds.Bottom <= root.ActualHeight);
            }
            finally
            {
                editor?.Close();
                owner.Close();
                if (Directory.Exists(applicationData)) Directory.Delete(applicationData, true);
            }
        });
    }

    [TestMethod]
    public void MinimumWindowKeepsSetupAndFindingFiltersVisible()
    {
        Run(() =>
        {
            string applicationData = Path.Combine(Path.GetTempPath(), "conflict-studio-layout-" + Guid.NewGuid().ToString("N"));
            MainWindow window = new(applicationData);
            try
            {
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.Show();
                ((TabItem)window.FindName("InvestigateTab")).IsSelected = true;
                window.UpdateLayout();
                FrameworkElement root = (FrameworkElement)window.Content;
                string[] names = ["ManagerModeComboBox", "Mo2RootTextBox", "ProfileComboBox", "ScanProfileButton", "QueueSearchTextBox", "QueueViewComboBox", "QueueSurfaceComboBox", "QueueProviderComboBox", "QueueOtherProviderComboBox"];
                foreach (string name in names)
                {
                    FrameworkElement control = (FrameworkElement)window.FindName(name);
                    Rect bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
                    Assert.IsTrue(control.IsVisible && bounds.Width >= 90 && bounds.Height >= 30, $"{name} {bounds} {control.IsVisible}");
                    Assert.IsTrue(bounds.Left >= 0 && bounds.Right <= root.ActualWidth && bounds.Top >= 0 && bounds.Bottom <= root.ActualHeight, name);
                }
                ((TabItem)window.FindName("HistoryTab")).IsSelected = true;
                ProfileScanReceipt previous = new(2, "Profile", DateTimeOffset.UtcNow.AddMinutes(-1), [], [], [], [], [], [], [], [], [], [], [], [], InstallationId: "layout");
                ProfileScanReceipt current = previous with { ScannedAtUtc = DateTimeOffset.UtcNow };
                ScanHistoryComparison comparison = ScanHistoryComparison.Create(previous, current);
                typeof(MainWindow).GetField("_historyComparison", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, comparison);
                typeof(MainWindow).GetMethod("FilterHistoryRows", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                ((TextBlock)window.FindName("BaselineStatusTextBlock")).Text = "Saved reference scan from 2026-11-15 12:00:00Z";
                ((TextBlock)window.FindName("HistoryNoticeTextBlock")).Text = string.Join(Environment.NewLine, comparison.ToolVersionNotice, comparison.AnalysisNotice, comparison.CoverageNotice);
                string[] comparisonNames = ["HistoryReferenceComboBox", "PinBaselineButton", "HistoryDataGrid", "OpenHistoryFindingButton"];
                bool[] helpStates = [false, true];
                foreach (bool expanded in helpStates)
                {
                    ((Expander)window.FindName("HistoryHelpExpander")).IsExpanded = expanded;
                    window.UpdateLayout();
                    foreach (string name in comparisonNames)
                    {
                        FrameworkElement control = (FrameworkElement)window.FindName(name);
                        Rect bounds = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
                        Assert.IsTrue(control.IsVisible && bounds.Height >= 30, name);
                        Assert.IsTrue(bounds.Left >= 0 && bounds.Right <= root.ActualWidth && bounds.Top >= 0 && bounds.Bottom <= root.ActualHeight, $"{name} {bounds} inside {root.RenderSize}, help expanded={expanded}");
                    }
                }
            }
            finally
            {
                window.Close();
                if (Directory.Exists(applicationData)) Directory.Delete(applicationData, true);
            }
        });
    }

    [TestMethod]
    public void DragNearTheTopScrollsUp()
    {
        Assert.IsLessThan(0, ArchiveDragAutoScroll.LinesAt(1, 500));
        Assert.AreEqual(0, ArchiveDragAutoScroll.LinesAt(250, 500));
        Assert.IsGreaterThan(0, ArchiveDragAutoScroll.LinesAt(499, 500));
    }

    [TestMethod]
    public void WheelRemainderPreservesPartialNotches()
    {
        int remainder = 0;

        Assert.AreEqual(0, ArchiveDragAutoScroll.ConsumeWheelDelta(ref remainder, 60));
        Assert.AreEqual(60, remainder);
        Assert.AreEqual(-6, ArchiveDragAutoScroll.ConsumeWheelDelta(ref remainder, 60));
        Assert.AreEqual(0, remainder);
    }

    [TestMethod]
    public void DragCueMatchesTheBlockInsertionSide()
    {
        string[] order = ["A.archive", "B.archive", "C.archive", "D.archive"];

        Assert.AreEqual(ArchiveDropCue.After, ArchiveDropCueProjection.For(order, ["A.archive"], "C.archive"));
        Assert.AreEqual(ArchiveDropCue.Before, ArchiveDropCueProjection.For(order, ["D.archive"], "B.archive"));
        Assert.AreEqual(ArchiveDropCue.None, ArchiveDropCueProjection.For(order, ["B.archive", "D.archive"], "C.archive"));
    }

    [TestMethod]
    public void PendingCloseMapsDiscardAndApplyToTheirProductionOutcomes()
    {
        Assert.AreEqual(ArchivePendingCloseDisposition.ApplyThenClose, ArchivePendingClosePolicy.Resolve(ArchiveOrderCloseAction.ApplyAndClose));
        Assert.AreEqual(ArchivePendingCloseDisposition.CloseNow, ArchivePendingClosePolicy.Resolve(ArchiveOrderCloseAction.DiscardAndClose));
        Assert.AreEqual(ArchivePendingCloseDisposition.KeepOpen, ArchivePendingClosePolicy.Resolve(ArchiveOrderCloseAction.Cancel));
    }

    [TestMethod]
    public void ModifierSelectionIsCompleteBeforeDraggingBegins()
    {
        string[] archives = ArchiveDragSelection.Resolve("C.archive", false, ["A.archive"], ["A.archive", "B.archive", "C.archive"], true);

        CollectionAssert.AreEqual(SelectedRange, archives);
    }

    [TestMethod]
    public void PlainDragKeepsTheSelectionCapturedAtMouseDown()
    {
        string[] archives = ArchiveDragSelection.Resolve("B.archive", true, ["A.archive", "B.archive"], ["B.archive"], false);

        CollectionAssert.AreEqual(SelectedPair, archives);
    }

    [TestMethod]
    [DataRow(ArchiveOrderProblemLane.Legacy)]
    [DataRow(ArchiveOrderProblemLane.Redmod)]
    [DataRow(ArchiveOrderProblemLane.Combined)]
    public void IncompleteArchiveActionOpensTheSupportReportWithoutReplacingEvidence(ArchiveOrderProblemLane lane)
    {
        Run(() =>
        {
            string applicationData = Path.Combine(Path.GetTempPath(), "conflict-studio-archive-guidance-" + Guid.NewGuid().ToString("N"));
            MainWindow window = new(applicationData);
            try
            {
                window.Show();
                const string message = "Broken.archive could not be read.";
                ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.Unresolved, "Vortex", null, message)
                {
                    ProblemLane = lane,
                    IncompleteArchiveLane = lane
                };
                ProfileScanReceipt receipt = new(2, "Profile", DateTimeOffset.UtcNow, [], [], [new("Provider", "Broken.archive", message)], [], [], [], [], [], [], [], [], [], ArchiveOrderEvidence: evidence, ManagerKind: ModManagerKind.Vortex);
                typeof(MainWindow).GetMethod("SetScanLocked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false]);
                typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, receipt);
                typeof(MainWindow).GetMethod("PresentArchiveOrderEvidence", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [evidence]);

                TextBlock evidenceText = (TextBlock)window.FindName("ArchiveOrderEvidenceTextBlock");
                TabControl tabs = (TabControl)window.FindName("MainTabControl");
                TabItem support = (TabItem)window.FindName("SupportTab");
                TextBox report = (TextBox)window.FindName("DiagnosticsTextBox");
                Assert.AreEqual(lane, ((ProfileScanReceipt)typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).ArchiveOrderEvidence!.IncompleteArchiveLane);
                typeof(MainWindow).GetMethod("FocusArchiveLoadOrderClicked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window.FindName("ArchiveOrderActionButton"), new RoutedEventArgs(Button.ClickEvent)]);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.AreSame(support, tabs.SelectedItem);
                Assert.AreEqual(ArchiveOrderGuidance.Instruction(evidence), evidenceText.Text);
                Assert.AreEqual(message, ((TextBlock)window.FindName("ArchiveOrderDetailsTextBlock")).Text);
                StringAssert.Contains(report.Text, "Broken.archive");
                Assert.IsTrue(report.IsKeyboardFocusWithin);
            }
            finally
            {
                window.Close();
                if (Directory.Exists(applicationData)) Directory.Delete(applicationData, true);
            }
        });
    }

    [TestMethod]
    public void ArchivePanesHaveADraggableDivider()
    {
        Exception? failure = null;
        bool splitterFound = false;
        GridResizeDirection direction = default;
        GridResizeBehavior behavior = default;
        Thread thread = new(() =>
        {
            try
            {
                MainWindow window = new();
                GridSplitter? splitter = window.FindName("ArchivePaneSplitter") as GridSplitter;
                splitterFound = splitter is not null;
                if (splitter is not null)
                {
                    direction = splitter.ResizeDirection;
                    behavior = splitter.ResizeBehavior;
                }
                window.Close();
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null) throw failure;
        Assert.IsTrue(splitterFound);
        Assert.AreEqual(GridResizeDirection.Columns, direction);
        Assert.AreEqual(GridResizeBehavior.PreviousAndNext, behavior);
    }

    [TestMethod]
    public void ConflictingArchiveOptionFollowsUniqueFilesAndClearsWithFilters()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                MainWindow window = new();
                try
                {
                    CheckBox unique = (CheckBox)window.FindName("ShowNonConflictingFilesCheckBox");
                    CheckBox conflicting = (CheckBox)window.FindName("OnlyConflictingArchivesCheckBox");
                    Assert.IsFalse(conflicting.IsEnabled);
                    unique.IsChecked = true;
                    Assert.IsTrue(conflicting.IsEnabled);
                    conflicting.IsChecked = true;
                    unique.IsChecked = false;
                    Assert.IsFalse(conflicting.IsEnabled);
                    unique.IsChecked = true;
                    Assert.IsTrue(conflicting.IsChecked);
                    ((Button)window.FindName("ClearArchiveFiltersButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.IsFalse(unique.IsChecked);
                    Assert.IsFalse(conflicting.IsChecked);
                    Assert.IsFalse(conflicting.IsEnabled);
                }
                finally { window.Close(); }
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null) throw failure;
    }

    [TestMethod]
    public void FindTraversesProviderMatchesInFullOrderAndClearsAnUnrelatedSelection()
    {
        RunArchiveSelectionScenario((window, rail, order) =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var receipt = (ProfileScanReceipt)typeof(MainWindow).GetField("_receipt", flags)!.GetValue(window)!;
            var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            var inventory = Enumerable.Range(1, 500).Select(index => new Mo2Archive(index is 271 or 475 ? "City Lights" : $"Mod {index}", $"pack-{index}.archive", $"file-{index}", 1, new string('a', 64))).ToArray();
            string[] names = inventory.Select(item => item.ArchiveName).ToArray();
            string root = Directory.CreateTempSubdirectory().FullName;
            try
            {
                var profile = new Mo2ArchiveProfile("Profile", Path.Combine(root, "modlist.txt"), inventory, names);
                string id = ProfileInstallationIdentity.Create("Manual", root);
                view.LoadProfile(profile, new Mo2ArchiveWriteTarget(profile.ProfileModlistPath, "Game directory", ModManagerKind.Manual), root, () => profile, id);
                view.SetResourceProviders(id, "Profile", []);
                typeof(MainWindow).GetField("_receipt", flags)!.SetValue(window, receipt with { ArchiveInventory = inventory, ArchiveOrder = [.. names, "REDmod/Fixed/Package.archive"] });
                typeof(MainWindow).GetMethod("RefreshArchiveRail", flags)!.Invoke(window, []);
                window.UpdateLayout();
                var find = (TextBox)window.FindName("ArchiveSearchTextBox");
                var count = (TextBlock)window.FindName("ArchiveMatchCount");
                var mod = (TextBox)window.FindName("ArchiveModFilterTextBox");
                var file = (TextBox)window.FindName("ArchiveFileFilterTextBox");
                var top = (Button)window.FindName("MoveTopButton");
                var destination = (TextBox)window.FindName("ArchiveDestination");
                var before = (Button)window.FindName("MoveBeforeButton");
                void Click(string name)
                {
                    var button = (Button)window.FindName(name);
                    window.UpdateLayout();
                    Assert.IsTrue(button.IsVisible && button.IsEnabled, name);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Assert.IsTrue(find.IsVisible && find.IsEnabled);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var scroll = (System.Windows.Controls.Primitives.ScrollBar)window.FindName("LoadOrderScrollBar");
                Assert.IsTrue(scroll.IsEnabled && scroll.Maximum > 0);
                mod.Text = "Other";
                file.Text = "shared";
                typeof(MainWindow).GetMethod("ApplyArchiveTreeFilter", flags)!.Invoke(window, []);
                find.Text = "city lights";
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.IsGreaterThan(0.0, scroll.Value);
                Assert.AreEqual("1/2", count.Text);
                Assert.AreEqual(271, ((ArchiveRailItem)rail.SelectedItem).Position);
                Click("PreviousArchiveMatch");
                Assert.AreEqual("2/2", count.Text);
                Assert.AreEqual(475, ((ArchiveRailItem)rail.SelectedItem).Position);
                Click("NextArchiveMatch");
                Assert.AreEqual(270, rail.SelectedIndex);
                rail.SelectedItems.Add(rail.Items[474]);
                Assert.AreEqual(2, rail.SelectedItems.Count);
                find.Text = "pack-271.archive";
                Assert.AreEqual(1, rail.SelectedItems.Count);
                Assert.AreEqual(270, rail.SelectedIndex);
                Assert.AreEqual("Other", mod.Text);
                Assert.AreEqual("shared", file.Text);
                find.Text = "typo";
                Assert.AreEqual("No match", count.Text);
                Assert.IsNull(rail.SelectedItem);
                Assert.IsFalse(top.IsEnabled);
                find.Text = "Fixed";
                Assert.IsTrue(((ArchiveRailItem)rail.SelectedItem).IsRedmod);
                Assert.IsFalse(top.IsEnabled);
                find.Text = "pack-475.archive";
                destination.Text = "pack-47";
                Assert.IsFalse(before.IsEnabled);
                destination.Text = "pack-475.archive";
                Assert.IsFalse(before.IsEnabled);
                destination.Text = "pack-1.archive";
                Assert.IsTrue(before.IsEnabled);
                Click("MoveTopButton");
                Assert.AreEqual(1, ((ArchiveRailItem)rail.SelectedItem).Position);
                Assert.AreEqual("pack-475.archive", view.ProposedOrder[0]);
                Assert.IsTrue(view.HasPendingOrder);
                Click("ClearArchiveFind");
                Assert.AreEqual("", find.Text);
                Assert.AreEqual(501, rail.Items.Count);
                Assert.IsFalse(File.Exists(profile.ProfileModlistPath));
                Click("ResetArchiveOrderButton");
                CollectionAssert.AreEqual(names, view.ProposedOrder.ToArray());
            }
            finally
            {
                view.ClearProfileState();
                Directory.Delete(root, true);
            }
        });
    }

    private static void RunArchiveSelectionScenario(Action<MainWindow, ListBox, string[]> scenario)
    {
        Run(() =>
        {
            string applicationData = Path.Combine(Path.GetTempPath(), "conflict-studio-archive-selection-" + Guid.NewGuid().ToString("N"));
            MainWindow window = new(applicationData);
            try
            {
                window.Show();
                ((TabItem)window.FindName("ArchiveTab")).IsSelected = true;
                string[] order = ["NovaScanner.archive", "Other.archive", "NewUnique.archive"];
                ResourceProvider[] resources = [new(order[0], 1, "shared.mesh", new string('a', 40)), new(order[1], 1, "shared.mesh", new string('b', 40)), new(order[2], 2, "unique.mesh", new string('c', 40))];
                Mo2Archive[] archives = order.Select(name => new Mo2Archive(name, name, name, 1, new string('a', 64))).ToArray();
                ArchiveConflictSummary[] summaries = ArchiveResourceIndexBuilder.Build(resources, archives, order);
                ProfileScanReceipt receipt = new(2, "Profile", DateTimeOffset.UtcNow, [], order, [], [], [], [], [], [], [], [], [], [], ArchiveSummaries: summaries);
                typeof(MainWindow).GetMethod("SetScanLocked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false]);
                typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, receipt);
                typeof(MainWindow).GetMethod("UpdateShell", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                ((ArchiveOrderWorkspaceViewModel)window.DataContext).SetProposedOrder(order);
                typeof(MainWindow).GetMethod("RefreshArchiveRail", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                ArchiveConflictTreeViewModel tree = (ArchiveConflictTreeViewModel)typeof(MainWindow).GetField("_archiveTree", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                tree.Load(summaries);
                typeof(MainWindow).GetMethod("ApplyArchiveTreeFilter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, []);
                window.UpdateLayout();
                scenario(window, (ListBox)window.FindName("ArchiveOrderListBox"), order);
            }
            finally
            {
                window.Close();
                if (Directory.Exists(applicationData)) Directory.Delete(applicationData, true);
            }
        });
    }

    [TestMethod]
    public void OrderRecoveryUsesTheScannedProblemInTheArchiveViewAndQueue()
    {
        Run(() =>
        {
            string root = Directory.CreateTempSubdirectory().FullName;
            MainWindow window = new(Path.Combine(root, "state"));
            try
            {
                window.Show();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(MainWindow).GetMethod("SetScanLocked", flags)!.Invoke(window, [false]);
                var summary = (TextBlock)window.FindName("ArchiveOrderEvidenceTextBlock");
                var button = (Button)window.FindName("ArchiveOrderActionButton");
                void Check(ModManagerKind manager, Mo2ArchiveProfile legacy, RedmodArchiveProfile redmods, params string[] expected)
                {
                    var evidence = PackedArchiveTopology.Compose(legacy, redmods).OrderEvidence!;
                    ProfileScanReceipt receipt = new(2, "Profile", DateTimeOffset.UtcNow, [], [], [], [], [], [], [], [], [], [], [], [], ArchiveOrderEvidence: evidence, ManagerKind: manager, EditableArchiveOrderEvidence: legacy.OrderEvidence);
                    typeof(MainWindow).GetField("_receipt", flags)!.SetValue(window, receipt);
                    typeof(MainWindow).GetMethod("UpdateShell", flags)!.Invoke(window, []);
                    typeof(MainWindow).GetMethod("PresentArchiveOrderEvidence", flags)!.Invoke(window, [evidence]);
                    string action = ConflictWorkQueueBuilder.Build(receipt, []).Single(item => item.Target == "Archive load order").NextAction;
                    foreach (string text in expected) StringAssert.Contains(action, text);
                    if (manager == ModManagerKind.Manual) Assert.IsFalse(action.Contains("MO2", StringComparison.Ordinal));
                    Assert.AreEqual(action, summary.Text);
                    Assert.AreEqual(Visibility.Visible, button.Visibility);
                    summary.Text = "";
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual(action, summary.Text);
                    Assert.AreEqual(evidence.Message, ((TextBlock)window.FindName("ArchiveOrderDetailsTextBlock")).Text);
                }

                string game = Directory.CreateDirectory(Path.Combine(root, "mods", "Source")).FullName;
                string list = Path.Combine(Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "mod")).FullName, "modlist.txt");
                string profile = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "profiles", "Default")).FullName, "modlist.txt");
                File.WriteAllText(profile, "+Source\n");
                var clear = RedmodArchiveProfileScanner.Scan([new DeploymentProvider("Game", game, 1)]);
                var native = ManualArchiveProfileScanner.Scan(game);
                string mod = Directory.CreateDirectory(Path.Combine(game, "mods", "Alpha")).FullName;
                File.WriteAllText(Path.Combine(mod, "info.json"), """{"name":"Alpha","version":"1.0.0"}""");
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(mod, "archives")).FullName, "Alpha.archive"), "Alpha");
                string cache = Directory.CreateDirectory(Path.Combine(game, "r6", "cache", "modded")).FullName;
                File.WriteAllText(Path.Combine(cache, "MO_REDmod_load_order.txt"), "Other\n");
                var stale = RedmodArchiveProfileScanner.Scan([new DeploymentProvider("Game", game, 1)]);
                Check(ModManagerKind.Manual, native, stale, "REDlauncher");
                using (File.Open(Path.Combine(cache, "MO_REDmod_load_order.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var locked = RedmodArchiveProfileScanner.Scan([new DeploymentProvider("Game", game, 1)]);
                    Check(ModManagerKind.Manual, native, locked, "Restore access to MO_REDmod_load_order.txt");
                }
                File.WriteAllText(list, "folder\\bad.archive\n");
                using (File.Open(list, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var manual = ManualArchiveProfileScanner.Scan(game);
                    var managed = Mo2ArchiveProfileScanner.Scan(Path.Combine(root, "mods"), profile);
                    Check(ModManagerKind.Manual, manual, clear, "check file access");
                    Check(ModManagerKind.Manual, manual, stale, "check file access", "REDlauncher");
                    Check(ModManagerKind.Mo2, managed, clear, "check file access");
                    Check(ModManagerKind.Mo2, managed, stale, "check file access", "active MO2 profile");
                }
                Check(ModManagerKind.Manual, ManualArchiveProfileScanner.Scan(game), clear, "UTF-8");
                Check(ModManagerKind.Mo2, Mo2ArchiveProfileScanner.Scan(Path.Combine(root, "mods"), profile), stale, "UTF-8", "active MO2 profile");
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(profile)!, "archive-order.txt"), "");
                string instance = Directory.CreateDirectory(Path.Combine(root, "ModOrganizer", "Cyberpunk")).FullName;
                File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), $"base_directory={root}\n");
                Check(ModManagerKind.Mo2, Mo2ArchiveProfileScanner.ScanInstance(instance, profile), clear, "Start MO2 with the intended profile");
            }
            finally
            {
                window.Close();
                Directory.Delete(root, true);
            }
        });
    }

    private static void Run(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
}
