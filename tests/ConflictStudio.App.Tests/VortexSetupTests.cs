using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static ConflictStudio.App.Tests.SetupWindow;

namespace ConflictStudio.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class VortexSetupTests
{
    [TestMethod]
    public void StagedAndFailedSelectionsKeepThePreviousInvestigationUntilASuccessfulScan()
    {
        WithWindow((window, root) =>
        {
            string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            foreach (string instance in new[] { first, second })
            {
                string profile = Directory.CreateDirectory(Path.Combine(instance, "profiles", "Current")).FullName;
                File.WriteAllText(Path.Combine(profile, "modlist.txt"), "");
                File.WriteAllText(Path.Combine(instance, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)");
            }
            var state = new WorkspacePreferenceStore(Path.Combine(root, "state"));
            ProfileScanReceipt? Receipt() => (ProfileScanReceipt?)typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
            void Scan()
            {
                Get<Button>(window, "ScanProfileButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
            }
            var path = Get<TextBox>(window, "Mo2RootTextBox");
            Assert.IsFalse(Get<Button>(window, "ScanProfileButton").IsEnabled);
            path.Text = Path.Combine(first, "ModOrganizer.ini");
            Scan();
            ProfileScanReceipt original = Receipt()!;
            Assert.AreEqual(ProfileInstallationIdentity.Create(first), original.InstallationId);
            path.Text = second;
            Assert.AreSame(original, Receipt());
            File.WriteAllText(Path.Combine(second, "profiles", "Current", "modlist.txt"), "+Missing\n");
            Scan();
            Assert.AreSame(original, Receipt());
            Assert.AreEqual(first, state.Load()!.Mo2Root);
            StringAssert.Contains(Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text, "previous scan");
            File.WriteAllText(Path.Combine(second, "profiles", "Current", "modlist.txt"), "");
            Scan();
            Assert.AreEqual(ProfileInstallationIdentity.Create(second), Receipt()!.InstallationId);
            Assert.AreEqual(second, state.Load()!.Mo2Root);
            Get<Button>(window, "ChangeProfileButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(Visibility.Visible, Get<FrameworkElement>(window, "SetupPanel").Visibility);
            SelectVortex(window);
            Assert.AreEqual(ModManagerKind.Mo2, Receipt()!.ManagerKind);
            Assert.IsFalse(Get<Button>(window, "CancelScanButton").IsEnabled);
            Assert.IsFalse(File.Exists(Path.Combine(root, "state", "vortex", "context-request.json")));
            Get<Button>(window, "HeaderRefresh").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
            Assert.AreEqual(ProfileInstallationIdentity.Create(second), Receipt()!.InstallationId);
            Assert.AreEqual("Vortex", ((ComboBoxItem)Get<ComboBox>(window, "ManagerModeComboBox").SelectedItem).Tag);
            Get<Button>(window, "ChangeProfileButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(Visibility.Collapsed, Get<FrameworkElement>(window, "SetupPanel").Visibility);
            Assert.AreEqual(second, path.Text);
            Assert.AreEqual("Current", ((Mo2Profile)Get<ComboBox>(window, "ProfileComboBox").SelectedItem).Name);
            Assert.AreEqual(ProfileInstallationIdentity.Create(second), Receipt()!.InstallationId);
        });
    }

    [TestMethod]
    public void ResponseForAnAbandonedVortexLocationCannotReplaceTheScan()
    {
        WithWindow((window, root) =>
        {
            string contextPath = Path.Combine(root, "state", "vortex", "context.json");
            VortexContextBridgeStore bridge = new(Path.GetDirectoryName(contextPath)!);
            SelectVortex(window);
            PumpUntil(() => bridge.ReadRequest() is not null);
            Assert.IsFalse(Get<TextBox>(window, "Mo2RootTextBox").IsEnabled);
            string replacement = Path.Combine(root, "different", "context.json");
            Get<TextBox>(window, "Mo2RootTextBox").Text = replacement;
            VortexManagerContext pending = new(1, string.Empty, DateTimeOffset.UtcNow, "p", "Current",
                Directory.CreateDirectory(Path.Combine(root, "game")).FullName, Directory.CreateDirectory(Path.Combine(root, "staging")).FullName,
                true, [], [], [], null, DeploymentInventoryComplete: true);
            VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
            File.WriteAllText(contextPath, JsonSerializer.Serialize(context));
            bridge.WriteResponse(new VortexContextRefreshResponse(1, bridge.ReadRequest()!.RequestId, true, string.Empty, context.ContextId, DateTimeOffset.UtcNow));
            PumpUntil(() => !Get<Button>(window, "CancelScanButton").IsEnabled);
            StringAssert.Contains(Get<TextBlock>(window, "ErrorTextBlock").Text, "changed during the scan");
            Assert.AreEqual(replacement, Get<TextBox>(window, "Mo2RootTextBox").Text);
            Assert.IsNull(typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
            Assert.IsNull(new WorkspacePreferenceStore(Path.Combine(root, "state")).Load());
        });
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void ExplicitMo2SelectorsOverrideSavedVortex(bool explicitRoot, bool explicitProfile)
    {
        WithWindow((window, root) =>
        {
            string mo2 = Path.Combine(root, "mo2");
            Directory.CreateDirectory(Path.Combine(mo2, "profiles", "Current"));
            File.WriteAllText(Path.Combine(mo2, "profiles", "Current", "modlist.txt"), string.Empty);
            File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "selected_profile=@ByteArray(Current)\n");
            string contextPath = Path.Combine(root, "bridge", "context.json");
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(root, "Old", ModManagerKind.Vortex, contextPath));
            ApplicationLaunchOptions options = new(null, explicitRoot ? mo2 : null, explicitProfile ? "Current" : null, null);
            string previousDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = explicitRoot ? root : mo2;
                Task restore = (Task)typeof(MainWindow).GetMethod("RestoreWorkspaceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [options])!;
                PumpUntil(() => restore.IsCompleted && HistoryIdle(window));
                restore.GetAwaiter().GetResult();

                Assert.IsInstanceOfType<Mo2Profile>(Get<ComboBox>(window, "ProfileComboBox").SelectedItem);
                Assert.AreEqual(mo2, Get<TextBox>(window, "Mo2RootTextBox").Text);
                Assert.IsFalse(File.Exists(Path.Combine(root, "bridge", "context-request.json")));
            }
            finally { Environment.CurrentDirectory = previousDirectory; }
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SelectingVortexRefreshesAMissingOrInvalidSavedContext(bool invalidContext)
    {
        WithWindow((window, root) =>
        {
            string contextPath = invalidContext ? Path.Combine(root, "bridge", "context.json") : Path.Combine(root, "state", "vortex", "context.json");
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            if (invalidContext)
            {
                new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(game, "Old", ModManagerKind.Vortex, contextPath));
                Directory.CreateDirectory(Path.GetDirectoryName(contextPath)!);
                File.WriteAllText(contextPath, "not valid json");
            }
            VortexContextBridgeStore bridge = new(Path.GetDirectoryName(contextPath)!);
            VortexContextRefreshRequest? request = null;
            DispatcherTimer responder = new() { Interval = TimeSpan.FromMilliseconds(20) };
            responder.Tick += (_, _) =>
            {
                request = bridge.ReadRequest();
                if (request is null) return;
                responder.Stop();
                VortexManagerContext pending = new(1, string.Empty, DateTimeOffset.UtcNow, "profile", "Current", game, staging, true, [], [], [], null, DeploymentInventoryComplete: true);
                VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
                File.WriteAllText(contextPath, JsonSerializer.Serialize(context));
                bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, true, string.Empty, context.ContextId, DateTimeOffset.UtcNow));
            };
            responder.Start();
            if (invalidContext) typeof(MainWindow).GetMethod("RestoreWorkspacePreference", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            else SelectVortex(window);
            PumpUntil(() => Get<ComboBox>(window, "ProfileComboBox").SelectedItem is VortexProfileOption
                && Get<Button>(window, "CancelScanButton").IsEnabled == false && HistoryIdle(window));
            responder.Stop();

            Assert.IsNotNull(request);
            Assert.AreEqual("Current", ((VortexProfileOption)Get<ComboBox>(window, "ProfileComboBox").SelectedItem).Name);
            Assert.AreEqual("Connect", Get<Button>(window, "FindProfilesButton").Content);
            Assert.AreEqual(contextPath, new WorkspacePreferenceStore(Path.Combine(root, "state")).Load()!.ContextPath);
            var receipt = (ProfileScanReceipt)typeof(MainWindow).GetField("_receipt", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            VortexManagerContext active = VortexManagerContextStore.Read(contextPath);
            MainWindow.RequireVortexIdentity(receipt, active);
            Assert.Throws<InvalidDataException>(() => MainWindow.RequireVortexIdentity(receipt, active with { ProfileId = "another" }));
            Assert.Throws<InvalidDataException>(() => MainWindow.RequireVortexIdentity(receipt, active with { ContextId = new string('a', 64) }));
            Assert.AreEqual(Visibility.Collapsed, Get<TextBlock>(window, "ErrorTextBlock").Visibility);
        });
    }

    [TestMethod]
    public void CancelledVortexConnectionCanBeRetried()
    {
        WithWindow((window, root) =>
        {
            string contextPath = Path.Combine(root, "bridge", "context.json");
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(root, "Old", ModManagerKind.Vortex, contextPath));
            SelectVortex(window);
            PumpUntil(() => File.Exists(Path.Combine(root, "bridge", "context-request.json")));
            Get<Button>(window, "CancelScanButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !Get<Button>(window, "CancelScanButton").IsEnabled);
            Assert.AreEqual("Scan cancelled. No incomplete scan results were saved.", Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text);
            Assert.IsNull(Get<ComboBox>(window, "ProfileComboBox").SelectedItem);
            Assert.IsFalse(File.Exists(Path.Combine(root, "bridge", "context-request.json")));

            Get<Button>(window, "FindProfilesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => Get<Button>(window, "CancelScanButton").IsEnabled);
            Get<Button>(window, "CancelScanButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !Get<Button>(window, "CancelScanButton").IsEnabled);
            Assert.AreEqual(Visibility.Collapsed, Get<TextBlock>(window, "ErrorTextBlock").Visibility);
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ChangedArchiveListRefreshesOnceAndRejectsAnUnrelatedProfile(bool sameProfile)
    {
        WithWindow((window, root) =>
        {
            string contextPath = Path.Combine(root, "bridge", "context.json");
            string game = Path.Combine(root, "game");
            string staging = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
            string directory = Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "mod")).FullName;
            string path = Path.Combine(directory, "modlist.txt");
            File.WriteAllText(path, "Inactive.archive\n");
            string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(game, "Previous", ModManagerKind.Vortex, contextPath));
            VortexContextBridgeStore bridge = new(Path.GetDirectoryName(contextPath)!);
            HashSet<string> handled = [];
            DispatcherTimer responder = new() { Interval = TimeSpan.FromMilliseconds(20) };
            responder.Tick += (_, _) =>
            {
                var request = bridge.ReadRequest();
                if (request is null || !handled.Add(request.RequestId)) return;
                bool first = handled.Count == 1;
                string id = first || sameProfile ? "profile" : "foreign";
                VortexManagerContext pending = new(1, "", DateTimeOffset.UtcNow, id, "Current", game, staging, true, [], [], first ? [] : ["Inactive.archive"], first ? null : hash, DeploymentInventoryComplete: true);
                VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
                File.WriteAllText(contextPath, JsonSerializer.Serialize(context));
                bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, true, "", context.ContextId, DateTimeOffset.UtcNow));
            };
            responder.Start();
            try
            {
                SelectVortex(window);
                PumpUntil(() => handled.Count > 0 && !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
                Assert.HasCount(2, handled);
                Assert.AreEqual(sameProfile, Get<ComboBox>(window, "ProfileComboBox").SelectedItem is VortexProfileOption);
                if (!sameProfile) StringAssert.Contains(Get<TextBlock>(window, "ErrorTextBlock").Text, "changed profiles");
                Assert.AreEqual("Inactive.archive\n", File.ReadAllText(path));
            }
            finally { responder.Stop(); }
        });
    }

    [TestMethod]
    [DataRow("HeaderRefresh", "profile", false)]
    [DataRow("HeaderRefresh", "foreign", false)]
    [DataRow("F5", "Profile", false)]
    [DataRow("F5", "profile", true)]
    [DataRow("PendingButton", "profile", false)]
    [DataRow("PendingButton", "Profile", false)]
    [DataRow("RetryArchiveScanButton", "profile", false)]
    [DataRow("RetryArchiveScanButton", "Profile", false)]
    [DataRow("RetryArchiveScanButton", "unknown", true)]
    public void FailedVortexRescanReportsOnlyTheVerifiedProfile(string route, string retryId, bool cancel)
    {
        WithWindow((window, root) =>
        {
            string contextPath = Path.Combine(root, "bridge", "context.json");
            string game = Path.Combine(root, "game");
            string staging = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
            string directory = Directory.CreateDirectory(Path.Combine(game, "archive", "pc", "mod")).FullName;
            File.WriteAllText(Path.Combine(directory, "modlist.txt"), "Inactive.archive\n");
            bool sameProfile = retryId == "profile";
            bool reconnect = false;
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(game, "Previous", ModManagerKind.Vortex, contextPath));
            VortexContextBridgeStore bridge = new(Path.GetDirectoryName(contextPath)!);
            HashSet<string> handled = [];
            DispatcherTimer responder = new() { Interval = TimeSpan.FromMilliseconds(20) };
            responder.Tick += (_, _) =>
            {
                var request = bridge.ReadRequest();
                if (request is null || !handled.Add(request.RequestId)) return;
                bool first = handled.Count == 1;
                if (!first && !reconnect && cancel && (retryId == "unknown" || handled.Count > 2))
                {
                    Get<Button>(window, "CancelScanButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                if (!reconnect && handled.Count > 2)
                {
                    bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, false, "Refresh failed", null, DateTimeOffset.UtcNow));
                    return;
                }
                string id = first ? "profile" : retryId;
                VortexManagerContext pending = new(1, "", DateTimeOffset.UtcNow, id, "Current", game, staging, true, [], [], [], null, DeploymentInventoryComplete: true, ArchiveOrderUnavailable: first || reconnect);
                VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
                File.WriteAllText(contextPath, JsonSerializer.Serialize(context));
                bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, true, "", context.ContextId, DateTimeOffset.UtcNow));
            };
            responder.Start();
            try
            {
                ShowWindow(window);
                PumpUntil(() => handled.Count > 0 && !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var receipt = (ProfileScanReceipt)typeof(MainWindow).GetField("_receipt", flags)!.GetValue(window)!;
                var evidence = receipt.EditableArchiveOrderEvidence!;
                StringAssert.Contains(evidence.Message, "check file access");
                Assert.AreEqual(evidence.Message, ArchiveOrderGuidance.Summary(evidence, receipt.ManagerKind));
                Assert.AreEqual(evidence.Message, ArchiveOrderGuidance.Instruction(evidence, receipt.ManagerKind));
                StringAssert.StartsWith(ConflictWorkQueueBuilder.Build(receipt, []).Single(item => item.Target == "Archive load order").NextAction, evidence.Message);
                var legacy = new Mo2ArchiveProfile(receipt.ProfileName, contextPath, [], [], evidence);
                var stale = new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, "Vortex", null, "REDmod order is stale.")
                {
                    ProblemLane = ArchiveOrderProblemLane.Redmod,
                    MissingEntries = ["missing"]
                };
                var combined = PackedArchiveTopology.Compose(legacy, new RedmodArchiveProfile([], [], stale, [])).OrderEvidence!;
                string instruction = ArchiveOrderGuidance.Summary(combined, ModManagerKind.Vortex);
                StringAssert.Contains(instruction, "check file access");
                StringAssert.Contains(instruction, "deploy the active Vortex profile");
                Assert.AreEqual(instruction, ArchiveOrderGuidance.Instruction(combined, ModManagerKind.Vortex));
                Assert.AreEqual(instruction, ConflictWorkQueueBuilder.Build(receipt with { ArchiveOrderEvidence = combined }, []).Single(item => item.Target == "Archive load order").NextAction);
                typeof(MainWindow).GetMethod("ShowArchiveOutcome", flags)!.Invoke(window, ["Scan incomplete", true]);
                var workspace = (ArchiveOrderWorkspaceViewModel)typeof(MainWindow).GetField("_workspace", flags)!.GetValue(window)!;
                typeof(ArchiveOrderWorkspaceViewModel).GetProperty(nameof(workspace.CanUndo))!.SetValue(workspace, true);
                typeof(MainWindow).GetField("_archiveOperationReport", flags)!.SetValue(window, new DiagnosticAction(DateTimeOffset.UtcNow, "archive-apply", "verified", "Verified save"));
                if (route == "F5")
                {
                    var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle());
                    window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F5) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                }
                else Get<Button>(window, route).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => handled.Count > 1 && !Get<Button>(window, "CancelScanButton").IsEnabled);
                Assert.HasCount(sameProfile ? 3 : 2, handled);
                string report = (string)typeof(MainWindow).GetMethod("CurrentSupportReport", flags)!.Invoke(window, null)!;
                StringAssert.Contains(report, cancel ? "Scan cancelled" : "Scan failed");
                Assert.IsTrue(workspace.CanUndo);
                Assert.AreEqual(sameProfile, report.Contains("Verified save", StringComparison.Ordinal));
                if (route == "PendingButton" && sameProfile)
                {
                    reconnect = true;
                    Get<Button>(window, "RetryArchiveScanButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpUntil(() => handled.Count == 4 && !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
                    Assert.IsTrue(workspace.CanUndo);
                    Assert.AreEqual(Visibility.Collapsed, Get<Button>(window, "RetryArchiveScanButton").Visibility);
                    StringAssert.Contains((string)typeof(MainWindow).GetMethod("CurrentSupportReport", flags)!.Invoke(window, null)!, "Verified save");
                }
                if (route == "PendingButton" && retryId == "Profile")
                {
                    reconnect = true;
                    if (!Get<Button>(window, "FindProfilesButton").IsVisible) ClickVisible(window, "ChangeProfileButton");
                    Assert.AreEqual("Connect", Get<Button>(window, "FindProfilesButton").Content);
                    ClickVisible(window, "FindProfilesButton");
                    PumpUntil(() => handled.Count == 3 && !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
                    var other = (ProfileScanReceipt)typeof(MainWindow).GetField("_receipt", flags)!.GetValue(window)!;
                    Assert.AreEqual(receipt.ProfileName, other.ProfileName);
                    Assert.AreNotEqual(receipt.InstallationId, other.InstallationId);
                    Assert.IsFalse(workspace.CanUndo);
                    Assert.IsFalse(((string)typeof(MainWindow).GetMethod("CurrentSupportReport", flags)!.Invoke(window, null)!).Contains("Verified save", StringComparison.Ordinal));
                    VerifyVortexProfileStorage(window, root, game, receipt, other);
                }
            }
            finally { responder.Stop(); }
        }, startup: true);
    }

    private static void VerifyVortexProfileStorage(MainWindow window, string root, string game, ProfileScanReceipt original, ProfileScanReceipt other)
    {
        string id = original.InstallationId!;
        string name = original.ProfileName;
        string legacy = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("VORTEX|" + game.ToUpperInvariant() + "|PROFILE")));
        Assert.AreNotEqual(legacy, id);
        Assert.AreNotEqual(legacy, other.InstallationId);
        Assert.AreEqual(id, ProfileInstallationIdentity.Create("Vortex", game.ToUpperInvariant() + @"\|profile"));
        Assert.AreNotEqual(legacy, ProfileInstallationIdentity.Create("Vortex", game + "|PROFILE"));
        string History(ProfileScanReceipt scan) => (string)typeof(MainWindow).GetMethod("HistoryDirectory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [scan])!;
        var baseline = new ScanBaselineStore(History(original));
        baseline.Pin(original);
        Assert.IsNull(new ScanBaselineStore(History(other)).Load(other).Receipt);
        Assert.AreEqual(id, baseline.Load(original).Receipt?.InstallationId);
        var views = new ProfileViewStateStore(root);
        var notes = new EvidenceNoteStore(root);
        var decisions = new EvidenceDecisionStore(root);
        VirtualFileShadow shadow = new("config.ini", "High", VirtualFileRelation.Different,
            [new("Low", "low.ini", 1, new string('a', 64), 0), new("High", "high.ini", 1, new string('b', 64), 1)]);
        ConflictWorkItem Item(string key) => ConflictWorkQueueBuilder.Build(original with { InstallationId = key, VirtualFileShadows = [shadow] }, decisions.Load(), notes.Load()).Single(item => item.Surface == ConflictSurface.VirtualFile);
        foreach (string key in new[] { legacy, id })
        {
            var item = Item(key);
            Assert.IsNull(item.OpenNote);
            Assert.IsNull(item.ReviewRationale);
            Assert.IsTrue(views.TrySave(new ProfileViewState(ModManagerKind.Vortex, key, name) { CodeSearch = key }));
            notes.SaveMany(key, name, [item], key, DateTimeOffset.UtcNow);
            decisions.Review(key, name, item, key, DateTimeOffset.UtcNow);
        }
        Assert.IsNull(Item(other.InstallationId!).OpenNote);
        Assert.IsNull(Item(other.InstallationId!).ReviewRationale);
        Assert.AreEqual("", views.Load(ModManagerKind.Vortex, other.InstallationId!, name).CodeSearch);
        foreach (string key in new[] { legacy, id })
        {
            Assert.AreEqual(key, views.Load(ModManagerKind.Vortex, key, name).CodeSearch);
            Assert.AreEqual(key, Item(key).OpenNote?.Text);
            Assert.AreEqual(key, Item(key).ReviewRationale);
        }
    }

    [TestMethod]
    [DataRow(0, "Deployment is pending")]
    [DataRow(1, "Redeploying will not change")]
    public void ArchiveGuidanceMatchesTheDeploymentLimitation(int relocated, string expected)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "context.json");
            string game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            string staging = Directory.CreateDirectory(Path.Combine(root, "staging")).FullName;
            VortexManagerContext pending = new(1, "", DateTimeOffset.UtcNow, "profile", "Current", game, staging, false, [], [], [], null,
                DeploymentInventoryComplete: true, DeploymentFileCount: 1, RelevantDeploymentFileCount: 1,
                UnmappedRelevantFileCount: relocated, TargetRelocatedFileCount: relocated);
            var context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
            File.WriteAllText(path, JsonSerializer.Serialize(context));
            var receipt = ProfileScanCoordinator.ScanVortex(path, DateTimeOffset.UtcNow, null, CancellationToken.None);
            string reason = receipt.SourceFailures!.Single(issue => issue.Surface == "Deployment").Message;
            StringAssert.Contains(reason, expected);
            Assert.AreEqual(relocated == 0, reason.Contains("Deploy the active Vortex profile", StringComparison.Ordinal));
            Assert.AreEqual(reason, VortexArchiveWriteTargetResolver.Resolve(path, context).WriteBlockedReason);
            Assert.AreEqual(reason, ArchiveOrderGuidance.Summary(receipt.ArchiveOrderEvidence!, receipt.ManagerKind));
            Assert.AreEqual(reason, ArchiveOrderGuidance.Instruction(receipt.ArchiveOrderEvidence!, receipt.ManagerKind));
            Assert.AreEqual(reason, ConflictWorkQueueBuilder.Build(receipt, []).Single(item => item.Target == "Archive load order").NextAction);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FailedVortexRefreshCanConnectAgain()
    {
        WithWindow((window, root) =>
        {
            string contextPath = Path.Combine(root, "bridge", "context.json");
            string game = Path.Combine(root, "game");
            string staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(staging);
            new WorkspacePreferenceStore(Path.Combine(root, "state")).Save(new WorkspacePreference(game, "Old", ModManagerKind.Vortex, contextPath));
            VortexContextBridgeStore bridge = new(Path.GetDirectoryName(contextPath)!);
            HashSet<string> handled = [];
            DispatcherTimer responder = new() { Interval = TimeSpan.FromMilliseconds(20) };
            responder.Tick += (_, _) =>
            {
                VortexContextRefreshRequest? request = bridge.ReadRequest();
                if (request is null || !handled.Add(request.RequestId)) return;
                if (handled.Count == 1)
                {
                    bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, false, "Vortex could not read its profile.", null, DateTimeOffset.UtcNow));
                    return;
                }
                VortexManagerContext pending = new(1, string.Empty, DateTimeOffset.UtcNow, "profile", "Current", game, staging, true, [], [], [], null, DeploymentInventoryComplete: true);
                VortexManagerContext context = pending with { ContextId = VortexManagerContextStore.ComputeContextId(pending) };
                File.WriteAllText(contextPath, JsonSerializer.Serialize(context));
                bridge.WriteResponse(new VortexContextRefreshResponse(1, request.RequestId, true, string.Empty, context.ContextId, DateTimeOffset.UtcNow));
            };
            responder.Start();
            ShowWindow(window);
            PumpUntil(() => Get<TextBlock>(window, "ErrorTextBlock").Visibility == Visibility.Visible && !Get<Button>(window, "CancelScanButton").IsEnabled);
            StringAssert.Contains(Get<TextBlock>(window, "ErrorTextBlock").Text, "Vortex could not read its profile.");
            Assert.IsNull(Get<ComboBox>(window, "ProfileComboBox").SelectedItem);
            ClickVisible(window, "FindProfilesButton");
            PumpUntil(() => Get<ComboBox>(window, "ProfileComboBox").SelectedItem is VortexProfileOption
                && !Get<Button>(window, "CancelScanButton").IsEnabled && HistoryIdle(window));
            responder.Stop();
            Assert.HasCount(2, handled);
            Assert.AreEqual(Visibility.Collapsed, Get<TextBlock>(window, "ErrorTextBlock").Visibility);
            Assert.IsTrue(Get<TabItem>(window, "ArchiveTab").IsSelected);
        }, startup: true);
    }

    private static void SelectVortex(MainWindow window)
    {
        ComboBox manager = Get<ComboBox>(window, "ManagerModeComboBox");
        manager.SelectedItem = manager.Items.OfType<ComboBoxItem>().Single(item => string.Equals(item.Tag?.ToString(), "Vortex", StringComparison.OrdinalIgnoreCase));
    }
}

internal static class SetupWindow
{
    internal static T Get<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);

    internal static bool HistoryIdle(MainWindow window) => !(bool)typeof(MainWindow).GetField("_historyBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    internal static void ShowWindow(MainWindow window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -5000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Width = 1152;
        window.Height = 670;
        window.Show();
        window.UpdateLayout();
    }

    internal static void ClickVisible(MainWindow window, string name)
    {
        window.UpdateLayout();
        Button button = Get<Button>(window, name);
        Assert.IsTrue(button.IsVisible && button.IsEnabled && button.ActualWidth > 0 && button.ActualHeight > 0, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static void PumpUntil(Func<bool> complete)
    {
        DispatcherFrame frame = new();
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (complete() || DateTimeOffset.UtcNow >= deadline) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.IsTrue(complete(), "The workspace did not reach the expected state.");
    }

    internal static void WithWindow(Action<MainWindow, string> action, bool startup = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-vortex-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                window = new MainWindow(Path.Combine(root, "state"));
                if (!startup) typeof(MainWindow).GetField("_restoringWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
                action(window, root);
            }
            catch (Exception exception) { failure = exception; }
            finally
            {
                if (window is not null)
                {
                    try
                    {
                        bool closed = false;
                        window.Closed += (_, _) => closed = true;
                        window.Close();
                        if (!closed) PumpUntil(() => closed);
                        Assert.IsTrue(window.PendingUserStateWrites.IsCompleted);
                    }
                    catch (Exception exception) { failure ??= exception; }
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool completed = thread.Join(TimeSpan.FromSeconds(25));
        if (completed) Directory.Delete(root, true);
        Assert.IsTrue(completed);
        if (failure is not null) throw new AssertFailedException(failure.ToString(), failure);
    }
}
