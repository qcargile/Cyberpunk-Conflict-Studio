using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.ComponentModel;
using ConflictStudio.App;
using ConflictStudio.Core;

namespace ConflictStudio.App.Tests;

[TestClass]
public sealed class ProfileInvestigationWindowTests
{
    [TestMethod]
    [DataRow("A.archive\nA.archive\nB.archive\n", true)]
    [DataRow("Other.archive\n", false)]
    public void PreparedArchiveChangesResolveUncertainWinnersInBothViews(string contents, bool repair)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "A.archive", 42);
            fixture.WriteArchive("Beta", "B.archive", 42);
            fixture.WriteArchive("Beta", "Other.archive", 99);
            string list = Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "modlist.txt");
            File.WriteAllText(list, contents);
            MainWindow window = new(fixture.State);
            var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            try
            {
                window.Show();
                var receipt = fixture.Scan(2, 0);
                await Load(window, fixture, receipt);
                Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                Assert.AreEqual(ResourceConflictKind.Unresolved, receipt.ResourceConflicts.Single().Kind);
                if (repair) Get<Button>(window, "ResetArchiveOrderButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!repair)
                {
                    StringAssert.Contains(Get<TextBlock>(window, "ArchiveSelectedTitleTextBlock").Text, "verified winner");
                    window.UpdateLayout();
                    SetupWindow.ClickVisible(window, "SelectionAction");
                }
                else Get<Button>(window, "ArchiveOrderActionButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(view.CanApply, view.PreviewStatus);
                Assert.AreEqual("Unresolved", view.WinnerDeltas.Single().BeforeWinner);
                Assert.AreEqual("A.archive", view.WinnerDeltas.Single().AfterWinner);
                var visible = Get<TreeView>(window, "ArchiveConflictTreeView").Items.Cast<ArchiveConflictNode>().ToArray();
                Assert.IsTrue(visible.Single(row => row.ArchiveName == "A.archive").HasWinning);
                Assert.IsFalse(visible.Any(row => row.HasUnknown));
                Assert.AreEqual(contents, File.ReadAllText(list));
            }
            finally { view.ClearProfileState(); await Finish(window); }
        });
    }

    [TestMethod]
    public void ManualArchiveFileIsOptionalUntilConfirmedAndUndoRestoresAbsenceOrBytes()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Manual", "Only.archive", 42);
            string root = Path.Combine(fixture.Mo2, "mods", "Manual");
            Directory.CreateDirectory(Path.Combine(root, "archive", "pc", "content"));
            string path = Path.Combine(root, "archive", "pc", "mod", "modlist.txt");
            MainWindow window = new(fixture.State) { Width = 1024, Height = 640 };
            var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            async Task Click(string name)
            {
                await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle, deadline.Token);
                Button button = Get<Button>(window, name);
                if (name == "UndoArchiveOrderButton") Assert.IsTrue(view.CanUndo, $"No Undo handle. {view.PreviewStatus}");
                Assert.IsTrue(button.IsEnabled, $"{name} disabled. {view.PreviewStatus}");
                Assert.AreEqual(Visibility.Visible, button.Visibility, $"{name} visibility. {view.PreviewStatus}");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!Get<Grid>(window, "ArchiveOrderTabContent").IsEnabled) await Task.Delay(10, deadline.Token);
                await window.InvestigationReady;
                window.UpdateLayout();
            }
            try
            {
                window.Show();
                var pick = typeof(MainWindow).GetMethod("SelectInstallationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)pick.Invoke(window, [new InstallationCandidate(ModManagerKind.Manual, root, "Game", "")])!;
                await window.InvestigationReady;
                Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                window.UpdateLayout();
                Assert.IsFalse(File.Exists(path));
                Assert.IsTrue(view.CanCreateOrder);
                await Click("PersistOrderButton");
                Assert.IsFalse(File.Exists(path));
                Assert.IsTrue(view.CanApply);
                Assert.IsEmpty(view.WinnerDeltas);
                await Click("ResetArchiveOrderButton");
                Assert.IsFalse(File.Exists(path));
                await Click("PersistOrderButton");
                await Click("ApplyArchiveOrderButton");
                Assert.AreEqual("Only.archive", File.ReadAllText(path).Trim());
                await Click("UndoArchiveOrderButton");
                Assert.IsFalse(File.Exists(path));
                fixture.WriteArchive("Manual", "Earlier.archive", 42);
                const string custom = "# chosen\r\nOnly.archive\r\nEarlier.archive\r\n";
                File.WriteAllText(path, custom);
                await Click("HeaderRefresh");
                Assert.AreEqual("Only.archive", view.ProposedOrder[0]);
                await Click("PersistOrderButton");
                Assert.IsTrue(view.ReturningToInherited);
                Assert.AreEqual("Earlier.archive", view.ProposedOrder[0]);
                Assert.AreEqual("Only.archive", view.WinnerDeltas.Single().BeforeWinner);
                Assert.AreEqual(custom, File.ReadAllText(path));
                await Click("ApplyArchiveOrderButton");
                Assert.IsFalse(File.Exists(path));
                await Click("UndoArchiveOrderButton");
                Assert.AreEqual(custom, File.ReadAllText(path));
            }
            finally
            {
                view.ClearProfileState();
                await Finish(window);
            }
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchReflectsReviewAndReopenWithoutLosingContext(bool byProvider)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            MainWindow window = new(fixture.State);
            try
            {
                window.Show();
                await Load(window, fixture, fixture.Scan(2, 0));
                void Click(string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (byProvider) Invoke(window, "ShowMod", "Alpha");
                else Click("GlobalFindButton");
                Get<ComboBox>(window, "SearchScope").SelectedIndex = 2;
                Get<TextBox>(window, "GlobalSearch").Text = "Items.Test";
                var results = Get<ListBox>(window, "SearchResults");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                while (results.Items.Count == 0) await Task.Delay(15, deadline.Token);
                ScanMatch selected = (ScanMatch)results.SelectedItem;
                Click("OpenSearchResult");
                Get<ComboBox>(window, "ReviewOutcomeComboBox").SelectedIndex = 0;
                Click("SaveReviewButton");
                Click("BackButton");
                Assert.AreEqual(ConflictWorkState.Reviewed, ((ScanMatch)results.SelectedItem).Finding!.State);
                StringAssert.Contains(((ScanMatch)results.SelectedItem).Detail, "Reviewed");
                Click("OpenSearchResult");
                Click("ReopenButton");
                Click("BackButton");
                Assert.AreEqual(selected.Detail, ((ScanMatch)results.SelectedItem).Detail);
                Assert.AreEqual("Items.Test", Get<TextBox>(window, "GlobalSearch").Text);
                Assert.AreEqual(2, Get<ComboBox>(window, "SearchScope").SelectedIndex);
                if (byProvider) Assert.AreEqual("Alpha", Get<TextBlock>(window, "SearchHeading").Text);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void MaintenanceDoesNotDetermineCoverage(bool inactive, bool damaged)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "A.archive", 42);
            string directory = Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod");
            File.WriteAllText(Path.Combine(directory, "modlist.txt"), inactive ? "A.archive\nOld.archive\n" : "A.archive\n");
            if (damaged) File.WriteAllText(Path.Combine(directory, "Broken.archive"), "bad data");
            MainWindow window = new(fixture.State);
            try
            {
                var scan = fixture.Scan(2, 0);
                await Load(window, fixture, scan);
                Assert.AreEqual(damaged, Get<TextBlock>(window, "OverviewTitle").Text.Contains("incomplete", StringComparison.Ordinal));
                Assert.AreEqual(inactive, Get<TextBlock>(window, "OverviewSubtitle").Text.Contains("Optional cleanup", StringComparison.Ordinal));
                Get<Button>(window, "ProblemsTile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rows = Get<DataGrid>(window, "WorkQueueDataGrid").Items.Cast<ConflictWorkItem>().ToArray();
                Assert.AreEqual($"{rows.Length:N0}", Get<TextBlock>(window, "ProblemsValue").Text);
                Assert.AreEqual(inactive, rows.Any(row => row.Target == "Archive order maintenance"));
                Assert.AreEqual(damaged, rows.Any(row => row.Target.Contains("Broken.archive", StringComparison.Ordinal)));
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void BackFromModEvidenceRestoresTheOriginalPairAndSelection()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            var original = fixture.Scan(2, 0);
            foreach (string provider in original.ActiveProviders)
                File.AppendAllText(Path.Combine(fixture.Mo2, "mods", provider, "r6", "tweaks", provider + ".yaml"), $"\nItems.Second.value: {(provider == "Alpha" ? 3 : 4)}\n");
            var receipt = ProfileScanCoordinator.Scan(fixture.Mo2, fixture.Profile, DateTimeOffset.UtcNow);
            MainWindow window = new(fixture.State);
            try
            {
                window.Show();
                await Load(window, fixture, receipt);
                Invoke(window, "OpenInvestigation", "All", "Alpha", null!);
                Get<ComboBox>(window, "QueueOtherProviderComboBox").SelectedItem = "Beta";
                Get<TextBox>(window, "QueueSearchTextBox").Text = "Items.Test";
                var grid = Get<DataGrid>(window, "WorkQueueDataGrid");
                Assert.AreEqual("Items.Test.value", ((ConflictWorkItem)grid.SelectedItem).Target);
                Get<Button>(window, "InspectModButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var results = Get<ListBox>(window, "SearchResults");
                for (int i = 0; i < 100 && results.Items.Count == 0; i++) await Task.Delay(20);
                results.SelectedItem = results.Items.Cast<ScanMatch>().Single(row => row.Finding?.Target == "Items.Second.value");
                Get<Button>(window, "OpenSearchResult").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Items.Second.value", ((ConflictWorkItem)grid.SelectedItem).Target);
                Get<Button>(window, "BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(results.IsVisible);
                Get<Button>(window, "BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Alpha", Get<ComboBox>(window, "QueueProviderComboBox").SelectedItem);
                Assert.AreEqual("Beta", Get<ComboBox>(window, "QueueOtherProviderComboBox").SelectedItem);
                Assert.AreEqual("Items.Test", Get<TextBox>(window, "QueueSearchTextBox").Text);
                Assert.AreEqual("Items.Test.value", ((ConflictWorkItem)grid.SelectedItem).Target);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void ManualSetupDistinguishesNoFindingsFromIncompleteCoverage()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            string game = Path.Combine(fixture.Mo2, "deployed");
            Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "content"));
            MainWindow window = new(fixture.State) { Width = 1024, Height = 640 };
            try
            {
                window.Show();
                var select = typeof(MainWindow).GetMethod("SelectInstallationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)select.Invoke(window, [new InstallationCandidate(ModManagerKind.Manual, game, "Deployed", "Manual")])!;
                await window.InvestigationReady;
                StringAssert.Contains(Get<TextBlock>(window, "ShellIdentity").Text, "Deployed game");
                Assert.AreEqual("0", Get<TextBlock>(window, "ConfirmedValue").Text);
                StringAssert.Contains(Get<TextBlock>(window, "OverviewTitle").Text, "No open");
                string mods = Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "mod")).FullName;
                File.WriteAllText(Path.Combine(mods, "Broken.archive"), "incomplete");
                await (Task)typeof(MainWindow).GetMethod("RefreshCurrentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                await window.InvestigationReady;
                StringAssert.Contains(Get<TextBlock>(window, "OverviewTitle").Text, "incomplete");
                Get<Button>(window, "ProblemsTile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var grid = Get<DataGrid>(window, "WorkQueueDataGrid");
                Assert.IsTrue(grid.Items.Cast<ConflictWorkItem>().Any(row => row.Target.Contains("Broken.archive", StringComparison.Ordinal)));
                Assert.AreEqual(Get<TextBlock>(window, "ProblemsValue").Text, $"{grid.Items.Count:N0}");
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void ArchiveSearchAndBackKeepTheScannedEvidence()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            var receipt = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State) { Width = 1152, Height = 670 };
            try
            {
                window.Show();
                await Load(window, fixture, receipt);
                Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
                Assert.AreEqual("1", Get<TextBlock>(window, "NeedsValue").Text);
                StringAssert.Contains((string)Get<Button>(window, "ChangesTile").ToolTip, "reference");
                Get<Button>(window, "NeedsTile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
                Assert.AreEqual("Items.Test.value", Get<DataGrid>(window, "WorkQueueDataGrid").Items.Cast<ConflictWorkItem>().Single().Target);
                Get<Button>(window, "BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
                Get<Button>(window, "GlobalFindButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Get<TextBox>(window, "GlobalSearch").Text = "Alpha.yaml";
                var results = Get<ListBox>(window, "SearchResults");
                for (int step = 0; step < 100 && results.Items.Count == 0; step++) await Task.Delay(20);
                Assert.AreEqual("Items.Test.value", results.Items.Cast<ScanMatch>().Single(value => value.Finding is not null).Finding?.Target);
                Assert.AreEqual("Alpha", results.Items.Cast<ScanMatch>().Single(value => value.File is not null).File?.Provider);
                var many = receipt with { ActiveProviders = Enumerable.Range(1, 450).Select(number => $"Alpha {number}").ToArray() };
                Assert.IsTrue(ScanSearch.Find(many, ConflictWorkQueueBuilder.Build(receipt, []), "Alpha", null, "Findings", CancellationToken.None).Any(row => row.Finding is not null));
                Get<Button>(window, "OpenSearchResult").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
                Assert.AreEqual("Items.Test.value", ((ConflictWorkItem)Get<DataGrid>(window, "WorkQueueDataGrid").SelectedItem).Target);
                Get<Button>(window, "BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(results.IsVisible);
                Assert.AreEqual("Alpha.yaml", Get<TextBox>(window, "GlobalSearch").Text);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void DefaultSupportExportExcludesPersonalTextAndFailedAttemptExcludesPriorProfile()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            var receipt = fixture.Scan(2, 0);
            var finding = ConflictWorkQueueBuilder.Build(receipt, []).Single(item => item.IsCodeCase);
            EvidenceDecision decision = new(receipt.ProfileName, finding.Target, finding.Providers, finding.EvidenceSha256, "personal decision", DateTimeOffset.UtcNow, receipt.InstallationId!, finding.Surface);
            EvidenceNote note = new(receipt.ProfileName, receipt.InstallationId!, finding.Surface, finding.Target, finding.Providers, finding.EvidenceSha256, "personal note", DateTimeOffset.UtcNow);
            void CheckExport(bool include)
            {
                var bundle = MainWindow.BuildShareableBundle(receipt, [decision], [note], include);
                string json = System.Text.Json.JsonSerializer.Serialize(bundle);
                Assert.AreEqual(include, json.Contains("personal decision", StringComparison.Ordinal));
                Assert.AreEqual(include, json.Contains("personal note", StringComparison.Ordinal));
                Assert.HasCount(1, bundle.Decisions);
            }
            CheckExport(false);
            CheckExport(true);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, receipt);
                typeof(MainWindow).GetField("_scanAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, new ManagerStartupSelection(ModManagerKind.Vortex, "other", "Second", null, null));
                Invoke(window, "RecordAction", "profile-scan", "cancelled", "Cancelled");
                Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text = "Showing the private previous profile";
                Get<TabItem>(window, "SupportTab").IsSelected = true;
                string report = Get<TextBox>(window, "DiagnosticsTextBox").Text;
                StringAssert.Contains(report, "Profile: Second");
                StringAssert.Contains(report, "Scan cancelled");
                Assert.IsFalse(report.Contains("private previous", StringComparison.Ordinal));
                Assert.IsFalse(report.Contains("scan scale", StringComparison.Ordinal));
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    [DataRow("A.archive\nB.archive\nC.archive\n", "A.archive", false)]
    [DataRow("A.archive\nB.archive\nGone.archive\n", "A.archive", true)]
    [DataRow("C.archive\n", "Unresolved", true)]
    [DataRow("B.archive\nA.archive\nGone.archive\n", "", true)]
    public void PriorityButtonReportsChangesIndependentOfMaintenance(string list, string before, bool maintenance)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "B.archive", 42);
            fixture.WriteArchive("Beta", "A.archive", 42);
            fixture.WriteArchive("Beta", "C.archive", 43);
            string order = Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "modlist.txt");
            File.WriteAllText(order, list);
            ProfileScanReceipt receipt = fixture.Scan(2, 0);
            Assert.IsEmpty(receipt.ArchiveFailures);
            const string r = "REDmod/R/R.archive";
            const string s = "REDmod/S/S.archive";
            string[] combined = [.. receipt.ArchiveOrder, r, s];
            ResourceProvider[] extra = [
                new("A.archive", 44, "mixed", "a"), new("B.archive", 44, "mixed", "b"), new(r, 44, "mixed", "r"),
                new("A.archive", 45, "single", "a"), new(r, 45, "single", "r"),
                new(r, 46, "fixed", "r"), new(s, 46, "fixed", "s")];
            receipt = receipt with
            {
                ArchiveOrder = combined,
                ResourceConflicts = [.. receipt.ResourceConflicts, .. ResourceConflictAnalyzer.Analyze(extra, combined, unlistedArchives: receipt.EditableArchiveOrderEvidence!.UnlistedArchives)]
            };
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, receipt);
                var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
                Get<Button>(window, "Mo2PriorityButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(view.CanApply, view.PreviewStatus);
                Assert.AreEqual(maintenance, view.PreviewStatus.Contains("unlisted", StringComparison.Ordinal));
                if (before.Length == 0) Assert.IsEmpty(view.WinnerDeltas);
                else
                {
                    Assert.HasCount(2, view.WinnerDeltas);
                    foreach (ulong hash in new ulong[] { 42, 44 })
                    {
                        ArchiveWinnerDelta delta = view.WinnerDeltas.Single(value => value.ResourceHash == hash);
                        Assert.AreEqual(before, delta.BeforeWinner);
                        Assert.AreEqual("B.archive", delta.AfterWinner);
                    }
                }
                Assert.HasCount(3, view.ProposedOrder);
                if (maintenance) StringAssert.Contains(view.PreviewStatus, before == "A.archive" ? "Known winner changes: 2." : "Known winner changes: 0.");
                if (before == "Unresolved") StringAssert.Contains(view.PreviewStatus, "Previously unresolved winners: 2.");
                if (list.Contains("Gone", StringComparison.Ordinal)) StringAssert.Contains(view.PreviewStatus, "inactive");
                Assert.AreEqual(list, File.ReadAllText(order));
                view.ResetProposedOrder();
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void PreviewMo2PriorityKeepsTheScannedOrderAndDiskUntouched()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            string first = Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod");
            string second = Path.Combine(fixture.Mo2, "mods", "Beta", "archive", "pc", "mod");
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            File.WriteAllText(Path.Combine(first, "Z.archive"), "Alpha");
            File.WriteAllText(Path.Combine(second, "A.archive"), "Beta");
            ProfileScanReceipt current = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, current);
                ArchiveOrderWorkspaceViewModel workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
                Assert.AreEqual("A.archive", workspace.ProposedOrder[0]);
                Assert.AreEqual(2, Get<ListBox>(window, "Mo2ProviderList").Items.Count);
                Button preview = Get<Button>(window, "Mo2PriorityButton");
                Assert.AreEqual(Visibility.Visible, preview.Visibility);
                preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Z.archive", workspace.ProposedOrder[0]);
                Assert.AreEqual("A.archive", current.EditableArchiveOrder![0]);
                Assert.IsFalse(workspace.CanApply);
                Assert.IsFalse(File.Exists(Mo2ArchiveWriteTargetResolver.Resolve(fixture.Mo2).ModlistPath));
                Assert.AreEqual("+Alpha\n+Beta\n", File.ReadAllText(fixture.Profile.ModlistPath));
                workspace.ResetProposedOrder();
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void InvestigationControlsAreAvailableWithoutClaimingAScan()
    {
        Run(() =>
        {
            MainWindow window = new();
            try
            {
                Assert.IsNotNull(window.FindName("ScanCoverageExpander"));
                Assert.IsNotNull(window.FindName("HistoryTab"));
                Assert.IsNull(window.FindName("RuntimeChecksTab"));
                Assert.IsNull(window.FindName("CheckInGameButton"));
                Assert.IsNull(window.FindName("OverviewTab"));
                Assert.AreEqual(4, ((TabControl)window.FindName("MainTabControl")).Items.Count);
                Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
                Assert.IsFalse(((Button)window.FindName("PinBaselineButton")).IsEnabled);
                Assert.IsFalse(((Button)window.FindName("OpenHistoryFindingButton")).IsEnabled);
                Assert.IsFalse(((Button)window.FindName("SaveOpenNoteButton")).IsEnabled);
                StringAssert.Contains(((TextBlock)window.FindName("CoverageSummaryTextBlock")).Text, "Run a scan");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void ExpiredReviewAndOpenNoteRemainVisibleWithoutAcceptingChangedEvidence()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt previous = fixture.Scan(2, 0);
            ConflictWorkItem oldItem = Item(previous);
            EvidenceDecisionStore decisions = new(Path.Combine(fixture.State, "decisions"));
            decisions.Review(previous.InstallationId!, "Test", oldItem, "Works as intended: original decision", DateTimeOffset.UtcNow);
            EvidenceNoteStore notes = new(Path.Combine(fixture.State, "decisions"));
            notes.SaveMany(previous.InstallationId!, "Test", [oldItem], "Check the new value", DateTimeOffset.UtcNow);
            ProfileScanReceipt current = fixture.Scan(3, 1);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, current);
                DataGrid grid = Get<DataGrid>(window, "WorkQueueDataGrid");
                ConflictWorkItem item = grid.Items.Cast<ConflictWorkItem>().Single();
                Assert.AreEqual(ConflictWorkState.ReviewWhenRelevant, item.State);
                StringAssert.Contains(Get<TextBlock>(window, "ReviewContextTextBlock").Text, "original decision");
                StringAssert.Contains(Get<TextBlock>(window, "SelectedClassificationTextBlock").Text, "values");
                Assert.AreEqual("Check the new value", Get<TextBox>(window, "ReviewRationaleTextBox").Text);
                Get<TextBox>(window, "ReviewRationaleTextBox").Text = "Still investigating";
                Get<Button>(window, "SaveOpenNoteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.PendingUserStateWrites;
                Assert.AreEqual(ConflictWorkState.ReviewWhenRelevant, grid.Items.Cast<ConflictWorkItem>().Single().State);
                Assert.AreEqual("Still investigating", notes.Load().Single().Text);
                Assert.AreEqual(current.InstallationId, notes.Load().Single().InstallationId);
                Assert.AreEqual(oldItem.EvidenceSha256, decisions.Load().Single().EvidenceSha256);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void HistoryShowsChangedEvidenceAndNavigatesOnlyCurrentFindings()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt previous = fixture.Scan(2, 0);
            ProfileScanReceiptPersistence.Save(fixture.History(previous), previous);
            ProfileScanReceipt current = fixture.Scan(3, 1);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, current);
                DataGrid grid = Get<DataGrid>(window, "HistoryDataGrid");
                ScanHistoryEntry entry = grid.Items.Cast<ScanHistoryEntry>().Single();
                Assert.AreEqual(ScanHistoryChangeKind.Changed, entry.ChangeKind);
                StringAssert.Contains(Get<TextBox>(window, "HistoryBeforeTextBox").Text, entry.Before!.Summary);
                StringAssert.Contains(Get<TextBox>(window, "HistoryAfterTextBox").Text, entry.After!.Summary);
                Get<TabItem>(window, "HistoryTab").IsSelected = true;
                Get<Button>(window, "OpenHistoryFindingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
                Assert.AreEqual(entry.After.EvidenceSha256, ((ConflictWorkItem)Get<DataGrid>(window, "WorkQueueDataGrid").SelectedItem).EvidenceSha256);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void RemovedFindingCannotOpenCurrentSourceOrClaimAFix()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt previous = fixture.Scan(2, 0);
            ProfileScanReceiptPersistence.Save(fixture.History(previous), previous);
            ProfileScanReceipt current = previous with { ScannedAtUtc = previous.ScannedAtUtc.AddSeconds(1), InteractionFindings = [], TweakOverlaps = [], CodeEvidence = [] };
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, current);
                ScanHistoryEntry entry = Get<DataGrid>(window, "HistoryDataGrid").Items.Cast<ScanHistoryEntry>().Single();
                Assert.AreEqual(ScanHistoryChangeKind.NoLongerDetected, entry.ChangeKind);
                Assert.IsFalse(Get<Button>(window, "OpenHistoryFindingButton").IsEnabled);
                StringAssert.Contains(Get<TextBox>(window, "HistoryAfterTextBox").Text, "does not prove it was fixed");
                Get<TabItem>(window, "HistoryTab").IsSelected = true;
                Get<Button>(window, "OpenHistoryFindingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "HistoryTab").IsSelected);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void PinAndClearButtonsRetainAnExplicitBaseline()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt previous = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, previous);
                Get<Button>(window, "PinBaselineButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.PendingUserStateWrites;
                Assert.AreEqual(previous.ScannedAtUtc, new ScanBaselineStore(fixture.History(previous)).Load(previous).Receipt!.ScannedAtUtc);
                ProfileScanReceipt current = fixture.Scan(3, 1);
                await Load(window, fixture, current);
                Assert.AreEqual("baseline", ((ComboBoxItem)Get<ComboBox>(window, "HistoryReferenceComboBox").SelectedItem).Tag);
                Assert.AreEqual(ScanHistoryChangeKind.Changed, Get<DataGrid>(window, "HistoryDataGrid").Items.Cast<ScanHistoryEntry>().Single().ChangeKind);
                Get<Button>(window, "ClearBaselineButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.PendingUserStateWrites;
                Assert.AreEqual(ScanBaselineState.Missing, new ScanBaselineStore(fixture.History(current)).Load(current).State);
                Assert.AreEqual("previous", ((ComboBoxItem)Get<ComboBox>(window, "HistoryReferenceComboBox").SelectedItem).Tag);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void InvestigationShowsActionsAtLaptopWidthAndKeepsDraftsWithTheirFinding()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt receipt = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, receipt);
                Invoke(window, "OpenInvestigation", "NeedsDecision", "Alpha", null!);
                DataGrid grid = Get<DataGrid>(window, "WorkQueueDataGrid");
                Assert.AreEqual(1, grid.Items.Count);
                TextBox note = Get<TextBox>(window, "ReviewRationaleTextBox");
                note.Text = "Hold this decision";
                Get<TextBox>(window, "QueueSearchTextBox").Text = "No such result";
                Assert.AreEqual(0, grid.Items.Count);
                Assert.AreEqual(Visibility.Collapsed, Get<StackPanel>(window, "ReviewPanel").Visibility);
                Get<Button>(window, "ClearQueueSearchTextBox").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Alpha", Get<ComboBox>(window, "QueueProviderComboBox").SelectedItem);
                Assert.AreEqual("Hold this decision", note.Text);
                Get<Button>(window, "DiscardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(string.Empty, note.Text);
                Get<Button>(window, "ClearFindingFiltersButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("All mods", Get<ComboBox>(window, "QueueProviderComboBox").SelectedItem);
                FrameworkElement layout = (FrameworkElement)window.Content;
                foreach (double width in new double[] { 1000, 1280, 1900 })
                {
                    double height = width == 1000 ? 600 : 700;
                    layout.Measure(new Size(width, height));
                    layout.Arrange(new Rect(0, 0, width, height));
                    layout.UpdateLayout();
                    Assert.IsTrue(grid.ActualHeight > 140, $"Result grid height {grid.ActualHeight}.");
                    double detailHeight = Get<ScrollViewer>(window, "CodeCaseDetailScrollViewer").ActualHeight;
                    Assert.IsTrue(detailHeight > 70, $"Inspector at {width} × {height} had {detailHeight} and grid {grid.ActualHeight}.");
                    Button save = Get<Button>(window, "SaveOpenNoteButton");
                    Point bottom = save.TranslatePoint(new Point(save.ActualWidth, save.ActualHeight), layout);
                    Assert.IsTrue(bottom.X <= width && bottom.Y <= height, $"Note action is outside {width} × {height} at {bottom}.");
                }
                Assert.IsFalse(Get<Button>(window, "SaveReviewButton").IsEnabled);
                Invoke(window, "SetScanLocked", true);
                Assert.IsFalse(note.IsEnabled);
                Invoke(window, "SetScanLocked", false);
                Get<ComboBox>(window, "ReviewOutcomeComboBox").SelectedIndex = 0;
                Assert.IsTrue(Get<Button>(window, "SaveReviewButton").IsEnabled);
                Get<Button>(window, "SaveReviewButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(0, grid.Items.Count);
                Invoke(window, "OpenInvestigation", "Reviewed", null!, null!);
                Assert.AreEqual(1, grid.Items.Count);
                Get<TextBox>(window, "ReviewRationaleTextBox").Text = "Unsaved revision";
                Assert.IsFalse(Get<Button>(window, "ReopenButton").IsEnabled);
                Get<Button>(window, "ReopenButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Unsaved revision", Get<TextBox>(window, "ReviewRationaleTextBox").Text);
                Assert.AreEqual(1, grid.Items.Count);
                Get<Button>(window, "DiscardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<Button>(window, "ReopenButton").IsEnabled);
                Get<Button>(window, "ReopenButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(0, grid.Items.Count);
            }
            finally
            {
                Invoke(window, "DiscardReviewDrafts");
                await Finish(window);
            }
        });
    }

    [TestMethod]
    public void ViewRestoresColumnsFiltersAndSortThenResets()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt receipt = fixture.Scan(2, 0);
            MainWindow first = new(fixture.State);
            try
            {
                await Load(first, fixture, receipt);
                Get<TextBox>(first, "QueueSearchTextBox").Text = "Items.Test";
                DataGrid grid = Get<DataGrid>(first, "WorkQueueDataGrid");
                grid.Columns[0].Width = 333;
                grid.Columns[4].Visibility = Visibility.Collapsed;
                ICollectionView view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
                view.SortDescriptions.Add(new SortDescription("Target", ListSortDirection.Descending));
                view.SortDescriptions.Add(new SortDescription("ProviderSummary", ListSortDirection.Ascending));
                Invoke(first, "SaveCurrentView");
                await first.PendingUserStateWrites;
                Assert.AreEqual("Items.Test", new ProfileViewStateStore(fixture.State).Load(receipt.ManagerKind, receipt.InstallationId!, receipt.ProfileName).CodeSearch);
            }
            finally { await Finish(first); }
            MainWindow second = new(fixture.State);
            try
            {
                await Load(second, fixture, receipt);
                DataGrid grid = Get<DataGrid>(second, "WorkQueueDataGrid");
                Assert.AreEqual("Items.Test", Get<TextBox>(second, "QueueSearchTextBox").Text);
                Assert.AreEqual(333d, grid.Columns[0].Width.Value);
                Assert.AreEqual(Visibility.Collapsed, grid.Columns[4].Visibility);
                SortDescription[] sort = CollectionViewSource.GetDefaultView(grid.ItemsSource).SortDescriptions.ToArray();
                Assert.AreEqual("Target", sort[0].PropertyName);
                Assert.AreEqual(ListSortDirection.Descending, sort[0].Direction);
                Assert.AreEqual("ProviderSummary", sort[1].PropertyName);
                Invoke(second, "ResetViewClicked", new object(), new RoutedEventArgs());
                await second.PendingUserStateWrites;
                Assert.AreEqual(string.Empty, Get<TextBox>(second, "QueueSearchTextBox").Text);
                Assert.AreEqual(3, grid.Columns.Count(column => column.Visibility == Visibility.Visible));
                Assert.IsTrue(grid.Columns.Where(column => column.Visibility == Visibility.Visible).All(column => column.Width.IsStar));
                Assert.AreEqual(Visibility.Visible, grid.Columns[4].Visibility);
                Assert.IsEmpty(new ProfileViewStateStore(fixture.State).Load(receipt.ManagerKind, receipt.InstallationId!, receipt.ProfileName).Columns);
            }
            finally { await Finish(second); }
        });
    }

    [TestMethod]
    public void CoverageShowsUnsupportedInputsAndLimitedManagerEvidence()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt receipt = fixture.Scan(2, 0) with { DeploymentFresh = false, CodeCoverage = new(1, [new("CET Lua", 2)], 31, 0, 2, 86, ["A coverage limitation"]) };
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, receipt);
                string summary = Get<TextBlock>(window, "CoverageSummaryTextBlock").Text;
                StringAssert.Contains(summary, "31 unsupported");
                StringAssert.Contains(summary, "86 dynamic");
                StringAssert.Contains(summary, "limited manager evidence");
                StringAssert.Contains(Get<TextBlock>(window, "CoverageDetailsTextBlock").Text, "A coverage limitation");
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void CoverageIsReachableInSupportWhenCollapsedAndExpanded()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, fixture.Scan(2, 0));
                Expander coverage = Get<Expander>(window, "ScanCoverageExpander");
                ScrollViewer overview = Get<ScrollViewer>(window, "CoverageScroll");
                Get<Button>(window, "CoverageLink").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "SupportTab").IsSelected);
                Assert.IsTrue(coverage.IsExpanded);
                FrameworkElement content = (FrameworkElement)window.Content;
                for (int expanded = 0; expanded < 2; expanded++)
                {
                    coverage.IsExpanded = expanded == 1;
                    content.Measure(new Size(1180, 720));
                    content.Arrange(new Rect(0, 0, 1180, 720));
                    content.UpdateLayout();
                    Point bottom = coverage.TranslatePoint(new Point(0, coverage.ActualHeight), overview);
                    Assert.IsTrue(coverage.ActualHeight > 0 && bottom.Y <= overview.ActualHeight + overview.ScrollableHeight,
                        $"Coverage bottom {bottom.Y} exceeds available space {overview.ExtentHeight}.");
                }
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void NotesLoadEvenWhenTheInitialFilterHasNoRows()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt receipt = fixture.Scan(2, 0);
            new EvidenceNoteStore(Path.Combine(fixture.State, "decisions")).SaveMany(receipt.InstallationId!, receipt.ProfileName, [Item(receipt)], "Retain this investigation", DateTimeOffset.UtcNow);
            MainWindow window = new(fixture.State);
            try
            {
                Get<TextBox>(window, "QueueSearchTextBox").Text = "no matching finding";
                await Load(window, fixture, receipt);
                Get<TextBox>(window, "QueueSearchTextBox").Text = string.Empty;
                Assert.AreEqual("Retain this investigation", Get<TextBox>(window, "ReviewRationaleTextBox").Text);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    public void ClosingFlushesTheLastViewChange()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt receipt = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State);
            await Load(window, fixture, receipt);
            Get<TextBox>(window, "QueueSearchTextBox").Text = "Items.Test";
            window.Close();
            await window.PendingUserStateWrites;
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.AreEqual("Items.Test", new ProfileViewStateStore(fixture.State).Load(receipt.ManagerKind, receipt.InstallationId!, receipt.ProfileName).CodeSearch);
            window.Dispose();
        });
    }

    [TestMethod]
    [DataRow("_noteSaveTask")]
    [DataRow("_baselineWriteTask")]
    public void RescanWaitsForPendingUserWritesBeforeReadingState(string pendingField)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            ProfileScanReceipt before = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State);
            TaskCompletionSource pendingWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await Load(window, fixture, before);
                typeof(MainWindow).GetField(pendingField, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, pendingWrite.Task);
                ProfileScanReceipt current = fixture.Scan(3, 1);
                Task loading = Load(window, fixture, current);
                Task first = await Task.WhenAny(loading, Task.Delay(300));
                Assert.AreNotSame(loading, first, "The rescan read persisted state before the pending user write finished.");
                if (pendingField == "_noteSaveTask")
                    new EvidenceNoteStore(Path.Combine(fixture.State, "decisions")).SaveMany(before.InstallationId!, before.ProfileName, [Item(before)], "Written during rescan", DateTimeOffset.UtcNow);
                else new ScanBaselineStore(fixture.History(before)).Pin(before);
                pendingWrite.SetResult();
                await loading;
                if (pendingField == "_noteSaveTask") Assert.AreEqual("Written during rescan", Get<TextBox>(window, "ReviewRationaleTextBox").Text);
                else StringAssert.Contains(Get<TextBlock>(window, "BaselineStatusTextBlock").Text, "Saved reference scan");
            }
            finally { pendingWrite.TrySetResult(); await Finish(window); }
        });
    }

    [TestMethod]
    public void ExportWaitsUntilSavedNotesHaveLoaded()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            MainWindow window = new(fixture.State);
            TaskCompletionSource pendingView = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                typeof(MainWindow).GetField("_viewSaveTask", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, pendingView.Task);
                Task loading = Load(window, fixture, fixture.Scan(2, 0));
                Assert.IsFalse(Get<Button>(window, "ExportButton").IsEnabled);
                pendingView.SetResult();
                await loading;
                Assert.IsTrue(Get<Button>(window, "ExportButton").IsEnabled);
            }
            finally { pendingView.TrySetResult(); await Finish(window); }
        });
    }

    [TestMethod]
    public void ArchiveXlFailuresRemainExplicitInCoverage()
    {
        using Fixture fixture = new();
        ArchiveXlSourceFailure[] unavailable = ArchiveXlSourceScanner.Scan([new("Unavailable", Path.Combine(fixture.Mo2, "missing"))]).Failures;
        ArchiveXlSourceFailure[] analyzed = ArchiveXlManifestAnalyzer.AnalyzeDetailed([
            new("Malformed", "broken.xl", "resource:\n  patch: [\n"),
            new("Malformed", "also-broken.xl", "resource:\n  patch: [\n"),
            new("Unsupported", "future.xl", "resource:\n  transform:\n    base\\shared.mesh: future\\shared.mesh\n"),
            new("Unsupported", "future-two.xl", "resource:\n  transform:\n    base\\shared.mesh: future\\shared.mesh\n"),
            new("Unsupported", "future-three.xl", "resource:\n  transform:\n    base\\shared.mesh: future\\shared.mesh\n")]).Failures;
        ProfileScanReceipt receipt = fixture.Scan(2, 0) with { ArchiveXlFailures = [.. unavailable, .. analyzed] };
        Assert.AreEqual(1, receipt.ArchiveXlFailures.Count(value => value.Kind == ArchiveXlFailureKind.Operational));
        Assert.AreEqual(2, receipt.ArchiveXlFailures.Count(value => value.Kind == ArchiveXlFailureKind.Malformed));
        Assert.AreEqual(3, receipt.ArchiveXlFailures.Count(value => value.Kind == ArchiveXlFailureKind.Coverage));
        ScanCoveragePresentation coverage = ScanCoveragePresentation.Create(receipt);
        StringAssert.Contains(coverage.Summary, "6 ArchiveXL issues");
        StringAssert.Contains(coverage.Details, "ArchiveXL unavailable inputs: 1");
        StringAssert.Contains(coverage.Details, "ArchiveXL malformed data: 2");
        StringAssert.Contains(coverage.Details, "ArchiveXL unsupported operations: 3");
    }

    [TestMethod]
    public void PairViewKeepsTheThirdProviderAndFindingNavigationUsesVisibleRows()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.Scan(2, 0);
            File.AppendAllText(fixture.Profile.ModlistPath, "+Gamma\n");
            string gamma = Path.Combine(fixture.Mo2, "mods", "Gamma", "r6", "tweaks");
            Directory.CreateDirectory(gamma);
            File.WriteAllText(Path.Combine(gamma, "Gamma.yaml"), "Items.Test.value: 3\nItems.Second.value: 3\n");
            File.AppendAllText(Path.Combine(fixture.Mo2, "mods", "Alpha", "r6", "tweaks", "Alpha.yaml"), "\nItems.Second.value: 1\n");
            File.AppendAllText(Path.Combine(fixture.Mo2, "mods", "Beta", "r6", "tweaks", "Beta.yaml"), "\nItems.Second.value: 2\n");
            ProfileScanReceipt receipt = ProfileScanCoordinator.Scan(fixture.Mo2, fixture.Profile, DateTimeOffset.UtcNow);
            MainWindow window = new(fixture.State);
            try
            {
                await Load(window, fixture, receipt);
                Get<ComboBox>(window, "QueueProviderComboBox").SelectedItem = "Alpha";
                Get<ComboBox>(window, "QueueOtherProviderComboBox").SelectedItem = "Beta";
                DataGrid grid = Get<DataGrid>(window, "WorkQueueDataGrid");
                Assert.AreEqual(2, grid.Items.Count);
                Assert.IsTrue(grid.Items.Cast<ConflictWorkItem>().All(item => item.Providers.Contains("Gamma", StringComparer.Ordinal)));
                string first = ((ConflictWorkItem)grid.SelectedItem).Target;
                Get<Button>(window, "NextFindingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreNotEqual(first, ((ConflictWorkItem)grid.SelectedItem).Target);
                Assert.IsFalse(Get<Button>(window, "NextFindingButton").IsEnabled);
                Get<Button>(window, "PreviousFindingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(first, ((ConflictWorkItem)grid.SelectedItem).Target);
                Invoke(window, "SaveCurrentView");
                await window.PendingUserStateWrites;
                Assert.AreEqual("Beta", new ProfileViewStateStore(fixture.State).Load(receipt.ManagerKind, receipt.InstallationId!, receipt.ProfileName).CodeOtherProvider);
                await Load(window, fixture, receipt with { ScannedAtUtc = receipt.ScannedAtUtc.AddSeconds(1) });
                Assert.AreEqual("Alpha", Get<ComboBox>(window, "QueueProviderComboBox").SelectedItem);
                Assert.AreEqual("Beta", Get<ComboBox>(window, "QueueOtherProviderComboBox").SelectedItem);
                grid.SelectAll();
                Assert.AreEqual(2, grid.SelectedItems.Count);
                Get<TextBox>(window, "ReviewRationaleTextBox").Text = "Both settings are intentional";
                Get<TextBox>(window, "QueueSearchTextBox").Text = "Items.Test";
                Assert.AreEqual(1, grid.SelectedItems.Count);
                Assert.AreEqual(string.Empty, Get<TextBox>(window, "ReviewRationaleTextBox").Text);
                Get<Button>(window, "ResumeDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(2, grid.SelectedItems.Count);
                Assert.AreEqual("Both settings are intentional", Get<TextBox>(window, "ReviewRationaleTextBox").Text);
                Get<Button>(window, "DiscardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                Invoke(window, "DiscardReviewDrafts");
                await Finish(window);
            }
        });
    }

    private static ConflictWorkItem Item(ProfileScanReceipt receipt) => ConflictWorkQueueBuilder.Build(receipt, []).Single(item => item.Target == "Items.Test.value");
    [TestMethod]
    [DataRow("RetryArchiveScanButton")]
    [DataRow("PendingButton")]
    [DataRow("HeaderRefresh")]
    [DataRow("ScanProfileButton")]
    public void VerifiedApplyWithFailedRefreshRetriesWithoutWritingAndRetainsUndo(string retry)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "B.archive", 42);
            fixture.WriteArchive("Beta", "A.archive", 42);
            string original = fixture.Profile.ModlistPath;
            string paused = original + ".unavailable";
            string order = Path.Combine(fixture.Mo2, "overwrite", "archive", "pc", "mod", "modlist.txt");
            MainWindow window = new(fixture.State);
            var view = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            void Interrupt(object? sender, PropertyChangedEventArgs change)
            {
                if (change.PropertyName == nameof(view.CanUndo) && view.CanUndo) File.Move(original, paused);
            }
            async Task ClickAsync(string name)
            {
                Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
                while (!Get<Grid>(window, "ArchiveOrderTabContent").IsEnabled) await Task.Delay(10, deadline.Token);
                await window.InvestigationReady;
            }
            try
            {
                window.Show();
                await Load(window, fixture, fixture.Scan(2, 0));
                Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                Get<Button>(window, "Mo2PriorityButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(view.CanApply);
                Invoke(window, "ShowSearch", false, null!);
                Assert.AreEqual(Visibility.Visible, Get<Grid>(window, "SearchPanel").Visibility);
                Get<Button>(window, "PendingButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
                Assert.AreEqual(Visibility.Collapsed, Get<Grid>(window, "SearchPanel").Visibility);
                Assert.IsTrue(view.CanApply);
                view.PropertyChanged += Interrupt;
                await ClickAsync("ApplyArchiveOrderButton");
                view.PropertyChanged -= Interrupt;
                Assert.IsTrue(File.Exists(order));
                Assert.IsTrue(File.Exists(paused));
                Assert.IsFalse(view.CanApply);
                Assert.IsTrue(view.CanUndo);
                Assert.AreEqual(Visibility.Visible, Get<Button>(window, "RetryArchiveScanButton").Visibility);
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveOutcome").Text, "Order applied and verified.");
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveOutcome").Text, "Scan incomplete");
                Invoke(window, "OpenResourceDetails", 42UL, "B.archive", "Alpha");
                Assert.IsTrue(Get<Border>(window, "ArchiveInspector").IsVisible);
                StringAssert.Contains(Get<TextBlock>(window, "InspectorMode").Text, "Earlier scan");
                Assert.IsFalse(Get<TextBlock>(window, "ResourceWinners").Text.Contains("Preview", StringComparison.Ordinal));
                Assert.AreEqual(Visibility.Collapsed, Get<DataGrid>(window, "ResourceSources").Columns[3].Visibility);
                Get<Button>(window, "InspectorBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Earlier scan", Get<TextBlock>(window, "ArchiveListTitle").Text);
                {
                    string other = Path.Combine(fixture.Mo2, "other");
                    Directory.CreateDirectory(Path.Combine(other, "mods"));
                    string missing = Directory.CreateDirectory(Path.Combine(other, "profiles", "ForeignProfile")).FullName;
                    File.WriteAllText(Path.Combine(missing, "modlist.txt"), "+Gone\n");
                    File.WriteAllText(Path.Combine(other, "ModOrganizer.ini"), "selected_profile=ForeignProfile");
                    Invoke(window, "DiscoverMo2Location", other);
                    await ClickAsync("ScanProfileButton");
                    Get<TabItem>(window, "SupportTab").IsSelected = true;
                    StringAssert.Contains(Get<TextBox>(window, "DiagnosticsTextBox").Text, "ForeignProfile");
                    Assert.IsFalse(Get<TextBox>(window, "DiagnosticsTextBox").Text.Contains("archive-apply", StringComparison.Ordinal));
                    Invoke(window, "RestoreCommittedSelection");
                    Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                    Assert.AreEqual("Retry archive scan", Get<Button>(window, "PendingButton").Content);
                    using (FileStream locked = File.OpenRead(order)) await ClickAsync(retry);
                    Assert.IsTrue(view.CanUndo);
                    Assert.AreEqual(Visibility.Visible, Get<Button>(window, "RetryArchiveScanButton").Visibility);
                    Get<TabItem>(window, "SupportTab").IsSelected = true;
                    string failed = SavedReport("failed.txt");
                    Assert.IsFalse(failed.Contains("ForeignProfile", StringComparison.Ordinal));
                    StringAssert.Contains(failed, "archive-apply");
                    StringAssert.Contains(failed, retry is "PendingButton" or "RetryArchiveScanButton" ? "archive-refresh" : "profile-scan");
                }
                File.Move(paused, original);
                using (FileStream readOnly = File.OpenRead(order)) await ClickAsync(retry);
                {
                    string refreshed = SavedReport("recovered.txt");
                    Assert.IsFalse(refreshed.Contains("ForeignProfile", StringComparison.Ordinal));
                    StringAssert.Contains(refreshed, "archive-apply");
                    StringAssert.Contains(refreshed, "Profile: Test");
                    Assert.AreEqual(Visibility.Collapsed, Get<Button>(window, "PendingButton").Visibility);
                }
                Assert.IsTrue(view.CanUndo);
                Assert.AreEqual(Visibility.Collapsed, Get<Button>(window, "RetryArchiveScanButton").Visibility);
                Assert.AreEqual("B.archive", File.ReadLines(order).First());
                typeof(MainWindow).GetField("_scanAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, new ManagerStartupSelection(ModManagerKind.Vortex, "other", "Other user profile", null, null));
                Invoke(window, "RecordAction", "profile-scan", "failed", "Other user profile");
                Get<TabItem>(window, "SupportTab").IsSelected = true;
                await ClickAsync("UndoArchiveOrderButton");
                Assert.IsFalse(Get<TextBox>(window, "DiagnosticsTextBox").Text.Contains("Other user profile", StringComparison.Ordinal));
                StringAssert.Contains(Get<TextBlock>(window, "DiagnosticsSummaryTextBlock").Text, "Completed scan");
                StringAssert.Contains(Get<TextBox>(window, "DiagnosticsTextBox").Text, "archive-undo");
                Assert.IsFalse(view.CanUndo);
                Assert.IsFalse(File.Exists(order));
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveOutcome").Text, "Previous order restored.");
                string SavedReport(string name)
                {
                    string path = Path.Combine(fixture.State, name);
                    Invoke(window, "WriteSupportReport", path);
                    return File.ReadAllText(path);
                }
            }
            finally
            {
                view.PropertyChanged -= Interrupt;
                view.ClearProfileState();
                await Finish(window);
            }
        });
    }

    private static T Get<T>(MainWindow window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Invoke(MainWindow window, string method, params object[] args) => typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    private static async Task Load(MainWindow window, Fixture fixture, ProfileScanReceipt receipt)
    {
        typeof(MainWindow).GetField("_restoringWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
        Get<TextBox>(window, "Mo2RootTextBox").Text = fixture.Mo2;
        Get<ComboBox>(window, "ProfileComboBox").ItemsSource = new[] { fixture.Profile };
        Get<ComboBox>(window, "ProfileComboBox").SelectedIndex = 0;
        await (Task)typeof(MainWindow).GetMethod("LoadReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [receipt, fixture.Mo2, fixture.Profile, false])!;
        await window.InvestigationReady;
    }

    private static async Task Finish(MainWindow window)
    {
        Invoke(window, "SaveCurrentView");
        await window.PendingUserStateWrites;
        await window.InvestigationReady;
        window.Close();
    }

    private static void RunAsync(Func<Task> action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); }
                catch (Exception exception) { failure = exception; }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)));
        if (failure is not null) throw new AssertFailedException(failure.ToString(), failure);
    }

    [TestMethod]
    public void SharedResourcesDetourKeepsBackHistoryAndProfileSwitchClearsMoveTargets()
    {
        RunAsync(async () =>
        {
            using Fixture first = new();
            using Fixture second = new();
            foreach (var fixture in new[] { first, second })
            {
                fixture.WriteArchive("Alpha", "A.archive", 1);
                fixture.WriteArchive("Beta", "B.archive", 1);
                fixture.WriteArchive("Beta", "C.archive", 1);
            }
            MainWindow window = new(first.State);
            try
            {
                window.Show();
                await Load(window, first, first.Scan(2, 0));
                Get<TabItem>(window, "InvestigateTab").IsSelected = true;
                Get<Button>(window, "PackedTile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Get<TabItem>(window, "SupportTab").IsSelected = true;
                Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                Get<Button>(window, "BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(Get<TabItem>(window, "SupportTab").IsSelected);
                Get<TabItem>(window, "ArchiveTab").IsSelected = true;
                var list = Get<ListBox>(window, "ArchiveOrderListBox");
                list.SelectedIndex = 1;
                Assert.IsTrue(Get<Button>(window, "MoveTopButton").IsEnabled);
                Assert.IsTrue(Get<Button>(window, "MoveBottomButton").IsEnabled);
                await Load(window, second, second.Scan(2, 1));
                Assert.AreEqual(0, list.SelectedItems.Count);
                Assert.IsFalse(Get<Button>(window, "MoveTopButton").IsEnabled);
                Assert.IsFalse(Get<Button>(window, "MoveBottomButton").IsEnabled);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    [DataRow("Archive")]
    [DataRow("Finding")]
    [DataRow("Shared")]
    public void ArchiveBackRestoresPositionFiltersSelectionAndDraft(string route)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            for (int i = 0; i < 25; i++)
            {
                fixture.WriteArchive("Alpha", $"Z{i:D2}.archive", (ulong)i + 1);
                fixture.WriteArchive("Beta", $"A{i:D2}.archive", (ulong)i + 1);
            }
            MainWindow window = new(fixture.State) { Width = 1240, Height = 760 };
            var workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            void Click(string name)
            {
                var button = Get<Button>(window, name);
                Assert.IsTrue(button.IsVisible && button.IsEnabled, name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            try
            {
                window.Show();
                await Load(window, fixture, fixture.Scan(2, 0));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Click("Mo2PriorityButton");
                Assert.IsTrue(workspace.HasPendingOrder);
                var order = workspace.ProposedOrder.ToArray();
                var list = Get<ListBox>(window, "ArchiveOrderListBox");
                var find = Get<TextBox>(window, "ArchiveSearchTextBox");
                var mod = Get<TextBox>(window, "ArchiveModFilterTextBox");
                var file = Get<TextBox>(window, "ArchiveFileFilterTextBox");
                var unique = Get<CheckBox>(window, "ShowNonConflictingFilesCheckBox");
                var conflicting = Get<CheckBox>(window, "OnlyConflictingArchivesCheckBox");
                find.Text = "A18.archive";
                list.SelectedItems.Add(list.Items.Cast<ArchiveRailItem>().Single(row => row.ArchiveName == "A19.archive"));
                mod.Text = "Beta";
                file.Text = "Z";
                unique.IsChecked = conflicting.IsChecked = true;
                await Task.Delay(240);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var scroll = Get<System.Windows.Controls.Primitives.ScrollBar>(window, "LoadOrderScrollBar");
                string[] selection = list.SelectedItems.Cast<ArchiveRailItem>().Select(row => row.ArchiveName).ToArray();
                Assert.HasCount(2, selection);
                Assert.IsTrue(scroll.Value > 0);
                var treeScroll = Get<System.Windows.Controls.Primitives.ScrollBar>(window, "ConflictScrollBar");
                scroll.Value = Math.Floor(scroll.Maximum / 2);
                treeScroll.Value = Math.Floor(treeScroll.Maximum / 2);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                double offset = scroll.Value;
                double treeOffset = treeScroll.Value;
                Assert.IsTrue(offset > 0 && treeOffset > 0);
                if (route == "Shared")
                {
                    Click("PackedTile");
                    Assert.AreEqual("", find.Text);
                    Assert.AreEqual("", mod.Text);
                }
                else
                {
                    Click("GlobalFindButton");
                    var results = Get<ListBox>(window, "SearchResults");
                    string query = route == "Finding" ? "Items.Test.value" : "Z01.archive";
                    Get<TextBox>(window, "GlobalSearch").Text = query;
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                    while (results.Items.Count == 0) await Task.Delay(20, timeout.Token);
                    results.SelectedItem = results.Items.Cast<ScanMatch>().Single(row => route == "Finding" ? row.Finding is not null : row.Archive == query && row.Resource is null);
                    Click("OpenSearchResult");
                    if (route == "Finding") Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
                    else Assert.AreEqual("Z01.archive", ((ArchiveRailItem)list.SelectedItem).ArchiveName);
                    Click("BackButton");
                    Assert.IsTrue(results.IsVisible);
                    Assert.AreEqual(query, Get<TextBox>(window, "GlobalSearch").Text);
                }
                Click("BackButton");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
                Assert.AreEqual("A18.archive", find.Text);
                Assert.AreEqual("Beta", mod.Text);
                Assert.AreEqual("Z", file.Text);
                Assert.IsTrue(unique.IsChecked == true && conflicting.IsChecked == true);
                CollectionAssert.AreEquivalent(selection, list.SelectedItems.Cast<ArchiveRailItem>().Select(row => row.ArchiveName).ToArray());
                Assert.AreEqual(offset, scroll.Value, 0.01);
                Assert.AreEqual(treeOffset, treeScroll.Value, 0.01);
                Assert.IsTrue(workspace.HasPendingOrder);
                CollectionAssert.AreEqual(order, workspace.ProposedOrder.ToArray());
                Assert.IsFalse(Get<Button>(window, "BackButton").IsEnabled);
            }
            finally
            {
                workspace.ResetProposedOrder();
                await Finish(window);
            }
        });
    }

    [TestMethod]
    [DataRow("Unchanged", "1/1", "B.archive")]
    [DataRow("Replaced", "No match", "")]
    [DataRow("Removed", "No match", "")]
    [DataRow("Other match", "1 found", "")]
    [DataRow("Filename", "1/1", "B.archive")]
    [DataRow("Manual", "No match", "C.archive")]
    [DataRow("Multiple", "No match", "C.archive,D.archive")]
    public void RefreshRestoresOnlyCurrentFindTargetsAndManualSelections(string change, string count, string retained)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "B.archive", 1);
            foreach (char name in "ABCDE") fixture.WriteArchive("Beta", name + ".archive", 1);
            MainWindow window = new(fixture.State);
            var workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            void Click(string name)
            {
                var button = Get<Button>(window, name);
                Assert.IsTrue(button.IsVisible && button.IsEnabled, name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            try
            {
                window.Show();
                await Load(window, fixture, fixture.Scan(2, 0));
                if (!Get<Button>(window, "HeaderRefresh").IsVisible) Click("ChangeProfileButton");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var list = Get<ListBox>(window, "ArchiveOrderListBox");
                ArchiveRailItem Row(string name) => list.Items.Cast<ArchiveRailItem>().Single(item => item.ArchiveName == name);
                var find = Get<TextBox>(window, "ArchiveSearchTextBox");
                string query = change == "Filename" ? "B.archive" : "Alpha";
                find.Text = query;
                Assert.AreEqual(Row("B.archive"), list.SelectedItem);
                Assert.AreEqual("Alpha", Row("B.archive").Provider);
                if (change == "Manual") list.SelectedItem = Row("C.archive");
                if (change == "Multiple")
                {
                    list.SelectedItems.Add(Row("C.archive"));
                    list.SelectedItems.Add(Row("D.archive"));
                }
                if (change == "Other match") fixture.WriteArchive("Alpha", "C.archive", 1);
                if (change == "Removed") File.WriteAllText(fixture.Profile.ModlistPath, "+Beta\n");
                else if (change != "Unchanged") File.Delete(Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "B.archive"));
                Click("HeaderRefresh");
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
                while (!Get<Grid>(window, "ArchiveOrderTabContent").IsEnabled) await Task.Delay(10, timeout.Token);
                await window.InvestigationReady;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.AreEqual(change == "Unchanged" ? "Alpha" : "Beta", Row("B.archive").Provider);
                Assert.AreEqual(query, find.Text);
                Assert.AreEqual(count, Get<TextBlock>(window, "ArchiveMatchCount").Text);
                string[] expected = retained.Split(',', StringSplitOptions.RemoveEmptyEntries);
                CollectionAssert.AreEquivalent(expected, list.SelectedItems.Cast<ArchiveRailItem>().Select(row => row.ArchiveName).ToArray());
                Assert.AreEqual(expected.Length > 0, Get<Button>(window, "MoveTopButton").IsEnabled);
                Assert.AreEqual(expected.Length > 0, Get<Button>(window, "MoveBottomButton").IsEnabled);
                Assert.IsFalse(workspace.HasPendingOrder);
                if (change == "Other match")
                {
                    Click("NextArchiveMatch");
                    Assert.AreEqual(Row("C.archive"), list.SelectedItem);
                    Assert.AreEqual("1/1", Get<TextBlock>(window, "ArchiveMatchCount").Text);
                    expected = ["C.archive"];
                }
                if (expected.Length > 0)
                {
                    string[] proposed = [.. expected, .. workspace.ProposedOrder.Except(expected)];
                    Click("MoveTopButton");
                    Assert.IsTrue(workspace.HasPendingOrder);
                    CollectionAssert.AreEqual(proposed, workspace.ProposedOrder.ToArray());
                }
            }
            finally
            {
                workspace.ResetProposedOrder();
                await Finish(window);
            }
        });
    }

    [TestMethod]
    [DataRow(1024, 640)]
    [DataRow(1366, 800)]
    public void CompareArchivesKeepsTheMoveTargetAndExplainsThirdPartyWinners(int width, int height)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "A.archive", 12);
            fixture.WriteArchive("Beta", "B.archive", 12);
            fixture.WriteArchive("Alpha", "C.archive", 12);
            fixture.WriteArchive("Beta", "D.archive", 20);
            var receipt = fixture.Scan(2, 0);
            MainWindow window = new(fixture.State) { Width = width, Height = height };
            var workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            void Click(string name)
            {
                window.UpdateLayout();
                SetupWindow.ClickVisible(window, name);
            }
            try
            {
                window.Show();
                await Load(window, fixture, receipt);
                var list = Get<ListBox>(window, "ArchiveOrderListBox");
                var others = Get<ListBox>(window, "Competitors");
                var files = Get<DataGrid>(window, "PairFiles");
                list.SelectedIndex = 2;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveSelectedMeaningTextBlock").Text, "Alpha");
                var middle = Get<TreeView>(window, "ArchiveConflictTreeView").Items.Cast<ArchiveConflictNode>().Single(row => row.ArchiveName == "B.archive");
                Assert.AreEqual(0, middle.WinningCount);
                Assert.AreEqual(1, middle.LosingCount);
                Assert.IsTrue(middle.Children.Any(group => group.Header.StartsWith("Overrides lower copies", StringComparison.Ordinal)));
                Click("CompareArchives");
                Assert.AreEqual(2, others.Items.Count);
                others.SelectedItem = others.Items.Cast<ArchiveCompetitor>().Single(row => row.Archive == "B.archive");
                Assert.AreEqual("A.archive", ((SharedFile)files.Items[0]).Winner);
                Click("PreviewAbove");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.AreEqual("C.archive", workspace.ProposedOrder[1]);
                var file = (SharedFile)files.Items[0];
                Assert.AreEqual(PairResult.Higher, file.Result);
                Assert.AreEqual("A.archive", file.Winner);
                StringAssert.Contains(Get<TextBlock>(window, "CompetitorEffect").Text, "Another supplier");
                Click("InspectFile");
                Assert.AreEqual(3, Get<DataGrid>(window, "ResourceSources").Items.Count);
                Click("InspectorBack");
                Assert.AreEqual("B.archive", ((ArchiveCompetitor)others.SelectedItem).Archive);
                others.SelectedItem = others.Items.Cast<ArchiveCompetitor>().Single(row => row.Archive == "A.archive");
                Click("PreviewAbove");
                Assert.AreEqual("C.archive", workspace.ProposedOrder[0]);
                Assert.AreEqual("C.archive", ((SharedFile)files.Items[0]).Winner);
                Assert.AreEqual("A.archive", ((SharedFile)files.Items[0]).ScannedWinner);
                Assert.IsTrue(workspace.HasPendingOrder);
                Click("ReviewAllChanges");
                Assert.IsTrue(Get<DataGrid>(window, "WinnerChangesGrid").IsVisible);
                Click("ResetArchiveOrderButton");
                Assert.IsFalse(workspace.HasPendingOrder);
                list.SelectedIndex = 1;
                list.SelectedItems.Add(list.Items[2]);
                Assert.AreEqual(2, list.SelectedItems.Count);
                Assert.IsFalse(Get<Button>(window, "OpenSelectedArchiveButton").IsEnabled);
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveSelectedTitleTextBlock").Text, "2 archives");
                list.SelectedItems.Remove(list.Items[2]);
                Assert.IsTrue(Get<Button>(window, "OpenSelectedArchiveButton").IsEnabled);
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveSelectedTitleTextBlock").Text, "B.archive");
                list.SelectedItems.Add(list.Items[2]);
                Click("CompareArchives");
                others.SelectedItem = others.Items.Cast<ArchiveCompetitor>().Single(row => row.Archive == "C.archive");
                Assert.IsFalse(Get<Button>(window, "PreviewAbove").IsEnabled);
                others.SelectedItem = others.Items.Cast<ArchiveCompetitor>().Single(row => row.Archive == "A.archive");
                Click("PreviewAbove");
                Assert.AreEqual("B.archive", workspace.ProposedOrder[0]);
                Assert.AreEqual("C.archive", workspace.ProposedOrder[1]);
                Click("InspectorBack");
                Assert.AreEqual(2, list.SelectedItems.Count);
                Assert.IsFalse(Get<Button>(window, "OpenSelectedArchiveButton").IsEnabled);
                Assert.IsFalse(File.Exists(Path.Combine(fixture.Mo2, "overwrite", "archive", "pc", "mod", "modlist.txt")));
            }
            finally
            {
                workspace.ResetProposedOrder();
                await Finish(window);
            }
        });
    }

    [TestMethod]
    public void IdenticalCopiesAndUncertainWinnersGetDifferentAdvice()
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "A1.archive", 12);
            fixture.WriteArchive("Beta", "A2.archive", 12);
            MainWindow window = new(fixture.State);
            try
            {
                window.Show();
                var receipt = fixture.Scan(2, 0);
                await Load(window, fixture, receipt);
                Get<ListBox>(window, "ArchiveOrderListBox").SelectedIndex = 1;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                StringAssert.Contains(Get<TextBlock>(window, "ArchiveSelectedMeaningTextBlock").Text, "identical");
                var matching = receipt.ResourceConflicts.Single();
                var index = new ArchiveCompetition(receipt.ResourceConflicts);
                var identical = index.Compare("A1.archive", receipt.ResourceConflicts, ["A1.archive", "A2.archive"]).Single();
                Assert.AreEqual(1, identical.Identical);
                Assert.IsTrue(identical.UnlistedPair);
                fixture.WriteArchive("Alpha", "B.archive", 12);
                File.WriteAllText(Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "modlist.txt"), "A1.archive\n");
                var mixed = fixture.Scan(2, 1);
                await Load(window, fixture, mixed);
                var tree = Get<TreeView>(window, "ArchiveConflictTreeView");
                var same = tree.Items.Cast<ArchiveConflictNode>().Single(row => row.ArchiveName == "A2.archive")
                    .Children.Single(row => row.Tone == ArchiveTreeTone.Same).Children.Single();
                Assert.AreEqual("Matches the winning copy in A1.archive", same.ProviderContext);
                CollectionAssert.Contains(same.OtherArchives, "B.archive");
                var pair = new ArchiveCompetition(mixed.ResourceConflicts)
                    .Compare("A2.archive", mixed.ResourceConflicts, mixed.ArchiveOrderEvidence!.UnlistedArchives);
                Assert.AreEqual(1, pair.Single(row => row.Archive == "A1.archive").Identical);
                Assert.AreEqual(1, pair.Single(row => row.Archive == "B.archive").Unknown);
                File.WriteAllText(Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "modlist.txt"), "A1.archive\nA1.archive\n");
                var uncertain = fixture.Scan(2, 2);
                Assert.AreEqual(ResourceConflictKind.Unresolved, uncertain.ResourceConflicts.Single().Kind);
                var other = new ArchiveCompetition(uncertain.ResourceConflicts).Compare("B.archive", uncertain.ResourceConflicts, []);
                Assert.IsTrue(other.All(row => row.Unknown == 1));
                Assert.AreEqual(2, other.Length);
                Assert.AreEqual(matching.ResourceHash, other[0].Files[0].Hash);
            }
            finally { await Finish(window); }
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void KnownWinnerDoesNotRankUnlistedCompetitors(bool useInherited)
    {
        RunAsync(async () =>
        {
            using Fixture fixture = new();
            fixture.WriteArchive("Alpha", "A.archive", 102);
            fixture.WriteArchive("Beta", "B.archive", 102);
            fixture.WriteArchive("Alpha", "C.archive", 102);
            string supplied = Path.Combine(fixture.Mo2, "mods", "Alpha", "archive", "pc", "mod", "modlist.txt");
            string saved = Path.Combine(fixture.Mo2, "overwrite", "archive", "pc", "mod", "modlist.txt");
            File.WriteAllText(supplied, "A.archive\n");
            if (useInherited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                File.WriteAllText(saved, "A.archive\nB.archive\nC.archive\n");
            }
            var receipt = fixture.Scan(2, 0);
            var window = new MainWindow(fixture.State);
            var workspace = (ArchiveOrderWorkspaceViewModel)window.DataContext;
            void Click(string name)
            {
                window.UpdateLayout();
                SetupWindow.ClickVisible(window, name);
            }
            void Inspect(string selected, string other, PairResult expected)
            {
                var list = Get<ListBox>(window, "ArchiveOrderListBox");
                list.SelectedItem = list.Items.Cast<ArchiveRailItem>().Single(item => item.ArchiveName == selected);
                Click("CompareArchives");
                var competitors = Get<ListBox>(window, "Competitors");
                var row = competitors.Items.Cast<ArchiveCompetitor>().Single(item => item.Archive == other);
                Assert.AreEqual(1, competitors.Items.Cast<ArchiveCompetitor>().Single(item => item.Archive == "A.archive").Lower);
                competitors.SelectedItem = row;
                var files = Get<DataGrid>(window, "PairFiles");
                var file = (SharedFile)files.Items[0];
                Assert.AreEqual("A.archive", file.Winner);
                Assert.AreEqual(expected, file.Result);
                bool omitted = expected == PairResult.Unknown;
                Assert.AreEqual(omitted ? 1 : 0, row.Unknown);
                Assert.AreEqual(omitted ? 0 : 1, row.Higher + row.Lower);
                Assert.AreEqual(omitted, Get<TextBlock>(window, "CompetitorEffect").Text.Contains("relative priority is unknown", StringComparison.Ordinal));
                var scope = Get<ComboBox>(window, "PairScope");
                scope.SelectedItem = scope.Items.Cast<ComboBoxItem>().Single(item => item.Tag?.ToString() == "Unknown");
                Assert.AreEqual(omitted ? 1 : 0, files.Items.Count);
                scope.SelectedIndex = 0;
                Assert.IsTrue(Get<Button>(window, "PreviewAbove").IsEnabled);
            }
            void CheckTree(bool bOverridesC)
            {
                var tree = Get<TreeView>(window, "ArchiveConflictTreeView");
                var b = tree.Items.Cast<ArchiveConflictNode>().Single(item => item.ArchiveName == "B.archive");
                Assert.AreEqual(bOverridesC, b.Children.Any(group => group.Tone == ArchiveTreeTone.Winning));
                Assert.AreEqual("A.archive", b.Children.Single(group => group.Tone == ArchiveTreeTone.Losing).Children.Single().Outcome.WinnerArchive);
            }
            try
            {
                window.Show();
                await Load(window, fixture, receipt);
                CheckTree(useInherited);
                if (useInherited)
                {
                    Click("PersistOrderButton");
                    Assert.IsTrue(workspace.ReturningToInherited);
                    Assert.HasCount(2, workspace.ProposedUnlisted);
                }
                CheckTree(false);
                Inspect("B.archive", "C.archive", PairResult.Unknown);
                Click("InspectorBack");
                Inspect("C.archive", "B.archive", PairResult.Unknown);
                if (!useInherited)
                {
                    Click("PreviewAbove");
                    Assert.IsEmpty(workspace.ProposedUnlisted);
                    var preview = (SharedFile)Get<DataGrid>(window, "PairFiles").Items[0];
                    Assert.AreEqual(PairResult.Higher, preview.Result);
                    Assert.AreEqual("A.archive", preview.Winner);
                }
                Click("InspectorBack");
                Click("ResetArchiveOrderButton");
                CheckTree(useInherited);
                Inspect("B.archive", "C.archive", useInherited ? PairResult.Higher : PairResult.Unknown);
                Click("InspectorBack");
                Assert.AreEqual("A.archive\n", File.ReadAllText(supplied));
                Assert.AreEqual(useInherited, File.Exists(saved));
            }
            finally
            {
                workspace.ClearProfileState();
                await Finish(window);
            }
        });
    }

    private sealed class Fixture : IDisposable
    {
        public void WriteArchive(string mod, string name, ulong resource)
        {
            string folder = Directory.CreateDirectory(Path.Combine(Mo2, "mods", mod, "archive", "pc", "mod")).FullName;
            using BinaryWriter archive = new(File.Create(Path.Combine(folder, name)));
            archive.Write("RDAR"u8);
            archive.Write(12U);
            archive.Write(172UL);
            archive.Write(84U);
            archive.Seek(32, SeekOrigin.Begin);
            archive.Write(256UL);
            archive.Seek(172, SeekOrigin.Begin);
            archive.Write(8U);
            archive.Write(56U);
            archive.Write(0UL);
            archive.Write(1U);
            archive.Seek(200, SeekOrigin.Begin);
            archive.Write(resource);
            archive.Seek(236, SeekOrigin.Begin);
            archive.Write(Enumerable.Repeat((byte)name[0], 20).ToArray());
        }

        private readonly string _root = Path.Combine(Path.GetTempPath(), "conflict-studio-investigation-" + Guid.NewGuid().ToString("N"));
        public string Mo2 => Path.Combine(_root, "mo2");
        public string State => Path.Combine(_root, "state");
        public Mo2Profile Profile => new("Test", Path.Combine(Mo2, "profiles", "Test", "modlist.txt"));
        public string History(ProfileScanReceipt receipt) => Path.Combine(State, "receipts", receipt.InstallationId!, "Test");

        public ProfileScanReceipt Scan(int value, int sequence)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Profile.ModlistPath)!);
            File.WriteAllText(Profile.ModlistPath, "+Alpha\n+Beta\n");
            foreach (string provider in new[] { "Alpha", "Beta" })
            {
                string directory = Path.Combine(Mo2, "mods", provider, "r6", "tweaks");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, provider + ".yaml"), "Items.Test.value: " + (provider == "Alpha" ? 1 : value));
            }
            return ProfileScanCoordinator.Scan(Mo2, Profile, new DateTimeOffset(2026, 9, 12, 12, 0, sequence, TimeSpan.Zero));
        }

        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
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
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)));
        if (failure is not null) throw new AssertFailedException(failure.Message, failure);
    }
}
