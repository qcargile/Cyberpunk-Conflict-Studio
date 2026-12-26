using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using static ConflictStudio.App.Tests.SetupWindow;

namespace ConflictStudio.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ArchiveStartupTests
{
    [TestMethod]
    [DataRow("0", false)]
    [DataRow("1", false)]
    [DataRow("2", false)]
    [DataRow("3", false)]
    [DataRow("4", false)]
    [DataRow("5", false)]
    [DataRow("99", false)]
    [DataRow("missing tab", false)]
    [DataRow("missing file", false)]
    [DataRow("malformed", false)]
    [DataRow("3", true)]
    public void SavedProfileRestoresFiltersWithoutRedirectingTheWindow(string saved, bool navigate)
    {
        WithWindow((window, root) =>
        {
            string state = Path.Combine(root, "state");
            string instance = Path.Combine(root, "instance");
            string profile = Directory.CreateDirectory(Path.Combine(instance, "profiles", "Current")).FullName;
            File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)");
            File.WriteAllText(Path.Combine(profile, "modlist.txt"), "");
            new WorkspacePreferenceStore(state).Save(new WorkspacePreference(instance, "Current"));
            string installation = ProfileInstallationIdentity.Create(instance);
            if (saved != "missing file")
            {
                var store = new ProfileViewStateStore(state);
                Assert.IsTrue(store.TrySave(new ProfileViewState(ModManagerKind.Mo2, installation, "Current") { ArchiveModFilter = "City Lights" }));
                string path = Directory.GetFiles(Path.Combine(state, "views")).Single();
                var document = JsonNode.Parse(File.ReadAllText(path))!;
                var view = document["state"]!.AsObject();
                if (saved == "missing tab") view.Remove("selectedTab");
                else if (saved != "malformed") view["selectedTab"] = JsonNode.Parse(saved);
                File.WriteAllText(path, saved == "malformed" ? "{" : document.ToJsonString());
            }
            var gate = (SemaphoreSlim)typeof(MainWindow).GetField("_historyGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.IsTrue(gate.Wait(0));
            var tabs = Get<TabControl>(window, "MainTabControl");
            List<object> transitions = [];
            tabs.SelectionChanged += (_, args) =>
            {
                if (args.OriginalSource == tabs && tabs.SelectedItem is TabItem item) transitions.Add(item);
            };
            try
            {
                ShowArchiveFirst(window);
                PumpUntil(() => !HistoryIdle(window));
                Assert.IsEmpty(transitions);
                if (navigate) SelectLink(window, "InvestigateLink");
            }
            finally { gate.Release(); }
            PumpUntil(() => window.InvestigationReady.IsCompleted && HistoryIdle(window));
            Assert.HasCount(navigate ? 1 : 0, transitions);
            Assert.AreSame(Get<TabItem>(window, navigate ? "InvestigateTab" : "ArchiveTab"), tabs.SelectedItem);
            Assert.AreEqual(saved is "missing file" or "malformed" ? "" : "City Lights", Get<TextBox>(window, "ArchiveModFilterTextBox").Text);
            if (!navigate) Assert.IsFalse(Get<Button>(window, "BackButton").IsEnabled);
        }, startup: true);
    }

    [TestMethod]
    public void EarlyReviewShortcutPreservesEachProfilesOtherPreferencesAcrossReopening()
    {
        WithWindow((window, root) =>
        {
            string state = Path.Combine(root, "state");
            string instance = Path.Combine(root, "MO2");
            Directory.CreateDirectory(Path.Combine(instance, "mods"));
            string id = ProfileInstallationIdentity.Create(instance);
            var store = new ProfileViewStateStore(state);
            var preferences = new WorkspacePreferenceStore(state);
            var first = new ProfileViewState(ModManagerKind.Mo2, id, "Day")
            {
                CodeView = "Reviewed", CodeSearch = "old", ArchiveModFilter = "Sun", ArchiveFileFilter = "glass",
                CodeDetailFraction = 0.35, Columns = [new("target", 197, true)], HistoryReference = "baseline", HistoryFilter = "New"
            };
            var second = first with
            {
                ProfileName = "Night", ArchiveModFilter = "Moon", ArchiveFileFilter = "lights", CodeDetailFraction = 0.62,
                Columns = [new("target", 241, true)], HistoryReference = "previous", HistoryFilter = "Changed"
            };
            foreach (var view in new[] { first, second })
            {
                string directory = Directory.CreateDirectory(Path.Combine(instance, "profiles", view.ProfileName)).FullName;
                File.WriteAllText(Path.Combine(directory, "modlist.txt"), "");
                Assert.IsTrue(store.TrySave(view));
            }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Check(MainWindow current, ProfileViewState expected)
            {
                Assert.AreEqual(expected.ArchiveModFilter, Get<TextBox>(current, "ArchiveModFilterTextBox").Text);
                Assert.AreEqual(expected.ArchiveFileFilter, Get<TextBox>(current, "ArchiveFileFilterTextBox").Text);
                Assert.AreEqual("NeedsDecision", ((ComboBoxItem)Get<ComboBox>(current, "QueueViewComboBox").SelectedItem).Tag);
                Assert.AreEqual("", Get<TextBox>(current, "QueueSearchTextBox").Text);
                Assert.AreEqual(expected.HistoryReference, ((ComboBoxItem)Get<ComboBox>(current, "HistoryReferenceComboBox").SelectedItem).Tag);
                Assert.AreEqual(expected.HistoryFilter, ((ComboBoxItem)Get<ComboBox>(current, "HistoryFilterComboBox").SelectedItem).Tag);
                Assert.AreEqual(expected.Columns[0].Width, Get<DataGrid>(current, "WorkQueueDataGrid").Columns[3].Width.Value);
                var grid = (Grid)Get<GridSplitter>(current, "CodeDetailSplitter").Parent;
                Assert.AreEqual(expected.CodeDetailFraction, grid.ColumnDefinitions[2].Width.Value, 0.001);
            }
            foreach (var view in new[] { first, second })
            {
                var gate = (SemaphoreSlim)typeof(MainWindow).GetField("_historyGate", flags)!.GetValue(window)!;
                Assert.IsTrue(gate.Wait(0));
                try
                {
                    if (view == first)
                    {
                        File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), "selected_profile=@ByteArray(Day)");
                        preferences.Save(new WorkspacePreference(instance, view.ProfileName));
                        ShowArchiveFirst(window);
                    }
                    else
                    {
                        ClickVisible(window, "ChangeProfileButton");
                        var profiles = Get<ComboBox>(window, "ProfileComboBox");
                        profiles.SelectedItem = profiles.Items.OfType<Mo2Profile>().Single(profile => profile.Name == view.ProfileName);
                        ClickVisible(window, "ScanProfileButton");
                    }
                    PumpUntil(() => !HistoryIdle(window) && Get<Button>(window, "NeedsTile").IsEnabled);
                    ClickVisible(window, "NeedsTile");
                    Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
                    Check(window, view);
                    typeof(MainWindow).GetMethod("SaveCurrentView", flags)!.Invoke(window, null);
                    PumpUntil(() => window.PendingUserStateWrites.IsCompleted);
                }
                finally { gate.Release(); }
                PumpUntil(() => window.InvestigationReady.IsCompleted);
                Check(window, view);
                Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
            }
            foreach (var view in new[] { first, second })
            {
                File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), $"selected_profile=@ByteArray({view.ProfileName})");
                preferences.Save(new WorkspacePreference(instance, view.ProfileName));
                var reopened = new MainWindow(state);
                try
                {
                    ShowArchiveFirst(reopened);
                    PumpUntil(() => Get<Button>(reopened, "HeaderRefresh").IsVisible && reopened.InvestigationReady.IsCompleted);
                    Check(reopened, view);
                }
                finally { reopened.Close(); }
            }
        }, startup: true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ManualLaunchCanRefreshWithoutLeavingInvestigation(bool returning)
    {
        WithWindow((window, root) =>
        {
            string game = Path.Combine(root, "game");
            Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "content"));
            var store = new WorkspacePreferenceStore(Path.Combine(root, "state"));
            if (returning) store.Save(new WorkspacePreference(game, "Deployed game", ModManagerKind.Manual));
            ShowArchiveFirst(window);
            if (!returning)
            {
                var manager = Get<ComboBox>(window, "ManagerModeComboBox");
                Assert.IsTrue(manager.IsVisible && manager.IsEnabled);
                manager.SelectedItem = manager.Items.OfType<ComboBoxItem>().Single(item => item.Tag?.ToString() == "Manual");
                Get<TextBox>(window, "Mo2RootTextBox").Text = game;
                ClickVisible(window, "ScanProfileButton");
            }
            PumpUntil(() => Get<Button>(window, "HeaderRefresh").IsVisible && window.InvestigationReady.IsCompleted);
            Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
            Assert.AreEqual(ModManagerKind.Manual, store.Load()!.ManagerKind);
            var navigate = typeof(MainWindow).GetMethod("NavigateShortcut", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool Shortcut(Key key) => (bool)navigate.Invoke(window, [key, ModifierKeys.Control])!;
            ClickVisible(window, "GlobalFindButton");
            Assert.IsTrue(Get<Grid>(window, "SearchPanel").IsVisible);
            Assert.IsTrue(Shortcut(Key.D1));
            Assert.IsFalse(Get<Grid>(window, "SearchPanel").IsVisible);
            Assert.IsFalse(Shortcut(Key.D5));
            Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
            Assert.IsTrue(Shortcut(Key.D3));
            Assert.IsTrue(Get<TabItem>(window, "HistoryTab").IsSelected);
            Assert.IsTrue(Shortcut(Key.D4));
            Assert.IsTrue(Get<TabItem>(window, "SupportTab").IsSelected);
            Assert.IsTrue(Shortcut(Key.D2));
            Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
            Assert.IsTrue(Shortcut(Key.D1));
            SelectLink(window, "InvestigateLink");
            Task original = window.InvestigationReady;
            ClickVisible(window, "HeaderRefresh");
            PumpUntil(() => original != window.InvestigationReady && window.InvestigationReady.IsCompleted);
            Assert.IsTrue(Get<TabItem>(window, "InvestigateTab").IsSelected);
            string second = Path.Combine(root, "second");
            Directory.CreateDirectory(Path.Combine(second, "archive", "pc", "content"));
            ClickVisible(window, "ChangeProfileButton");
            Get<TextBox>(window, "Mo2RootTextBox").Text = second;
            original = window.InvestigationReady;
            ClickVisible(window, "ScanProfileButton");
            if (returning) SelectLink(window, "SupportLink");
            PumpUntil(() => original != window.InvestigationReady && window.InvestigationReady.IsCompleted);
            Assert.AreEqual(second, store.Load()!.Mo2Root);
            Assert.IsTrue(Get<TabItem>(window, returning ? "SupportTab" : "ArchiveTab").IsSelected);
            Assert.IsFalse(Get<Button>(window, "BackButton").IsEnabled);
        }, startup: true);
    }

    [TestMethod]
    public void SavedVortexCanCancelAndReconnectThroughVisibleControls()
    {
        WithWindow((window, root) =>
        {
            string game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            string staging = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
            string path = Path.Combine(root, "bridge", "context.json");
            var bridge = new VortexContextBridgeStore(Path.GetDirectoryName(path)!);
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(game, "Saved", ModManagerKind.Vortex, path));
            ShowArchiveFirst(window);
            PumpUntil(() => bridge.ReadRequest() is not null);
            SelectLink(window, "SupportLink");
            ClickVisible(window, Get<Button>(window, "HeaderCancel").IsVisible ? "HeaderCancel" : "CancelScanButton");
            PumpUntil(() => bridge.ReadRequest() is null && !Get<Button>(window, "CancelScanButton").IsEnabled);
            Assert.IsTrue(Get<TabItem>(window, "SupportTab").IsSelected);
            SelectLink(window, "ArchiveLink");
            Assert.AreEqual("Connect", Get<Button>(window, "FindProfilesButton").Content);
            ClickVisible(window, "FindProfilesButton");
            PumpUntil(() => bridge.ReadRequest() is not null);
            SelectLink(window, "SupportLink");
            VortexManagerContext pending = new(1, "", DateTimeOffset.UtcNow, "profile", "Current", game, staging, true, [], [], [], null, DeploymentInventoryComplete: true);
            var context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
            File.WriteAllText(path, JsonSerializer.Serialize(context));
            bridge.WriteResponse(new VortexContextRefreshResponse(1, bridge.ReadRequest()!.RequestId, true, "", context.ContextId, DateTimeOffset.UtcNow));
            PumpUntil(() => Get<Button>(window, "HeaderRefresh").IsVisible && window.InvestigationReady.IsCompleted);
            Assert.IsTrue(Get<TabItem>(window, "SupportTab").IsSelected);
            StringAssert.Contains(Get<TextBlock>(window, "ShellIdentity").Text, "Current");
        }, startup: true);
    }

    private static void ShowArchiveFirst(MainWindow window)
    {
        var tabs = Get<TabControl>(window, "MainTabControl");
        var archive = Get<TabItem>(window, "ArchiveTab");
        Assert.AreSame(archive, tabs.SelectedItem);
        Assert.HasCount(4, tabs.Items);
        object? firstFrame = null;
        window.ContentRendered += (_, _) => firstFrame ??= tabs.SelectedItem;
        ShowWindow(window);
        PumpUntil(() => firstFrame is not null);
        Assert.AreSame(archive, firstFrame);
        Assert.IsTrue(Get<RadioButton>(window, "ArchiveLink").IsChecked);
    }

    private static void SelectLink(MainWindow window, string name)
    {
        var link = Get<RadioButton>(window, name);
        Assert.IsTrue(link.IsVisible && link.IsEnabled, name);
        var peer = new RadioButtonAutomationPeer(link);
        ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)!).Select();
        Assert.IsTrue(link.IsChecked);
    }
}
