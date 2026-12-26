using ConflictStudio.Core;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private ManagerStartupSelection? _committedSelection;
    private object? _committedProfile;
    private Mo2Profile[] _committedChoices = [];
    private ManagerStartupSelection? _scanAttempt;

    private void ConnectionPathChanged(object sender, RoutedEventArgs e) => UpdateConnectionFields();

    private void UpdateConnectionFields()
    {
        bool vortex = _managerKind == ModManagerKind.Vortex;
        bool custom = vortex && CustomVortexLocation.IsChecked == true;
        CustomVortexLocation.Visibility = vortex ? Visibility.Visible : Visibility.Collapsed;
        VortexConnection.Visibility = vortex && !custom ? Visibility.Visible : Visibility.Collapsed;
        ManagerLocationLabel.Visibility = Mo2RootTextBox.Visibility = vortex && !custom ? Visibility.Collapsed : Visibility.Visible;
        ProfileLabel.Visibility = ProfileComboBox.Visibility = _managerKind == ModManagerKind.Mo2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void LocationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.IsRepeat || _scanLocked || _archiveOperationLocked) return;
        e.Handled = true;
        await ScanSelectedProfileAsync();
    }

    private bool HasStagedChanges => _committedSelection is { } committed
        && (_managerKind != committed.ManagerKind
            || !string.Equals(Mo2RootTextBox.Text, committed.ContextPath ?? committed.Root, StringComparison.OrdinalIgnoreCase)
            || !Equals(_committedProfile, ProfileComboBox.SelectedItem));

    private Task<InstallationCandidate[]> FindInstallationsAsync(CancellationToken cancellationToken)
    {
        string working = Environment.CurrentDirectory;
        string executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ConflictStudio.exe");
        string instances = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer");
        return Task.Run(() => InstallationDiscovery.Find(working, executable, instances, DefaultVortexContextPath, _preferences.Load(), InstallationDiscovery.SteamGameDirectory(), cancellationToken), cancellationToken);
    }

    private async Task SelectInstallationAsync(InstallationCandidate candidate)
    {
        if (_scanLocked || _archiveOperationLocked || _investigationClosed) return;
        SetSelectorVisible(true);
        ErrorTextBlock.Visibility = Visibility.Collapsed;
        try
        {
            SelectManagerMode(candidate.Manager);
            ProfileComboBox.ItemsSource = null;
            Mo2RootTextBox.Text = candidate.Root;
            if (candidate.Manager == ModManagerKind.Mo2 && !DiscoverMo2Location(candidate.Root)) return;
            if (candidate.Manager == ModManagerKind.Manual && !TryStageGame())
                throw new DirectoryNotFoundException("This game installation is no longer available. Choose the current location.");
            if (_receipt is null) await ScanSelectedProfileAsync();
            else WorkspaceStatusTextBlock.Text = candidate.Manager == ModManagerKind.Vortex
                ? "Connect to scan the active Vortex profile."
                : "Select Scan to switch installations. Your current results stay open until the scan succeeds.";
        }
        catch (Exception exception) { ShowError("profile-discovery", exception); }
        finally { UpdateSelection(); }
    }

    private void RestoreCommittedSelection()
    {
        if (_committedSelection is not { } current || _committedProfile is null || _scanLocked || _archiveOperationLocked) return;
        SelectManagerMode(current.ManagerKind);
        Mo2RootTextBox.Text = current.ContextPath ?? current.Root;
        if (_committedProfile is Mo2Profile mo2 && _committedChoices.Contains(mo2))
        {
            ProfileComboBox.ItemsSource = _committedChoices;
            ProfileComboBox.SelectedItem = mo2;
        }
        else BindSingleOption(_committedProfile);
        WorkspaceStatusTextBlock.Text = $"Showing {current.ProfileName}.";
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (ScanProfileButton is null || _investigationClosed) return;
        bool empty = string.IsNullOrWhiteSpace(Mo2RootTextBox.Text);
        ScanProfileButton.Visibility = _managerKind == ModManagerKind.Vortex ? Visibility.Collapsed : Visibility.Visible;
        ProfileComboBox.IsEnabled = !_scanLocked && !_archiveOperationLocked && _managerKind == ModManagerKind.Mo2 && ProfileComboBox.HasItems;
        ProfileComboBox.ToolTip = _managerKind switch
        {
            ModManagerKind.Vortex => "Vortex supplies its active profile when you connect.",
            ModManagerKind.Manual => "This checks the files currently deployed to the game folder.",
            _ => ProfileComboBox.HasItems ? "Select a profile, then scan to switch." : "Choose an MO2 instance to load its profiles."
        };
        ScanProfileButton.IsEnabled = !_scanLocked && !_archiveOperationLocked && (!empty || _managerKind == ModManagerKind.Vortex);
        ScanProfileButton.ToolTip = empty && _managerKind != ModManagerKind.Vortex
            ? "Choose a folder or paste a path first."
            : HasStagedChanges ? "Scan this selection before replacing the current results." : "Check the selected installation for conflicts.";
        ScanProfileButton.Content = _receipt is not null && !HasStagedChanges ? "Refresh" : "Scan";
        UpdateShell();
    }

    private bool TryStageGame()
    {
        string path = Mo2RootTextBox.Text.Trim().Trim('"');
        if (path.Length == 0 || !Directory.Exists(path)) return false;
        ManagerStartupSelection? game = ManagerStartupResolver.ResolveManual(new("manual", path, null, null), null);
        if (game is null) return false;
        Mo2RootTextBox.Text = game.Root;
        BindSingleOption(new ManualProfileOption(game.ProfileName, game.Root));
        WorkspaceStatusTextBlock.Text = "Manual scans show deployed files only. Select Scan to continue.";
        return true;
    }

    private void BindSingleOption(object option)
    {
        ProfileComboBox.ItemsSource = new[] { option };
        ProfileComboBox.SelectedItem = option;
    }

    private Task RefreshCurrentAsync() => ScanSelectedProfileAsync(useCommitted: _committedSelection is not null);

    private Task RefreshCommittedArchiveProfileAsync(bool preserveUndo)
        => ScanSelectedProfileAsync(preserveUndo, throwOnFailure: true, useCommitted: true);

    private bool CanReplaceInvestigation()
    {
        if (!_noteSaveTask.IsCompleted || !_baselineWriteTask.IsCompleted)
        {
            WorkspaceStatusTextBlock.Text = "Wait for your note or reference scan to finish saving.";
            return false;
        }
        if (HasPendingReviewDraft && !ConfirmDiscardReviewDrafts()) return false;
        return !_workspace.HasPendingOrder || MessageBox.Show(this,
            "A successful scan will replace the archive preview. Discard the proposed order and continue?",
            "Unsaved archive order", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private bool TryPrepareSelection()
    {
        if (_managerKind == ModManagerKind.Manual)
        {
            if (TryStageGame()) return true;
            WorkspaceStatusTextBlock.Text = "Choose the Cyberpunk installation folder, then select Scan.";
            return false;
        }
        if (_managerKind != ModManagerKind.Mo2 || ProfileComboBox.SelectedItem is Mo2Profile) return true;
        if (ProfileComboBox.Items.Count == 0) return DiscoverMo2Location(Mo2RootTextBox.Text);
        WorkspaceStatusTextBlock.Text = "Select the MO2 profile you want to scan.";
        return false;
    }

    private async Task ScanSelectedProfileAsync(bool preserveArchiveUndo = false, bool throwOnFailure = false, bool useCommitted = false)
    {
        if (_investigationClosed || _scanLocked || _archiveOperationLocked && !throwOnFailure)
        {
            if (throwOnFailure) throw new InvalidOperationException("A scan is already running or the window is closing.");
            return;
        }
        if (useCommitted && _committedSelection is null) throw new InvalidOperationException("Scan a profile before refreshing it.");
        bool keepStaged = useCommitted && HasStagedChanges;
        int navigationAtStart = _navigationRevision;
        ModManagerKind manager = useCommitted ? _committedSelection!.ManagerKind : _managerKind;
        bool started = false;
        using CancellationTokenSource cancellation = new();
        _scanCancellation = cancellation;
        SetScanLocked(true);
        try
        {
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            if (!useCommitted && !TryPrepareSelection())
            {
                SetSelectorVisible(true);
                return;
            }
            if (!throwOnFailure && !CanReplaceInvestigation()) return;
            string submittedLocation = Mo2RootTextBox.Text;
            string root = useCommitted ? _committedSelection!.ContextPath ?? _committedSelection.Root : submittedLocation;
            object? profile = useCommitted ? _committedProfile : ProfileComboBox.SelectedItem;
            string name = manager == ModManagerKind.Vortex ? "Active Vortex profile" : profile?.ToString() ?? "";
            _scanAttempt = new(manager, root, name, manager == ModManagerKind.Vortex ? root : null, null);
            started = true;
            if (!throwOnFailure || manager == ModManagerKind.Vortex) _sessionActions.Clear();
            RecordAction("profile-scan", "started", name);
            ExportButton.IsEnabled = false;
            WorkspaceStatusTextBlock.Text = "Scanning the selected profile…";
            ScanProgressBar.Value = 0;
            ScanPhaseTextBlock.Text = "Starting";
            UpdateShell();
            Progress<ScanProgress> progress = new(value =>
            {
                if (ReferenceEquals(cancellation, _scanCancellation) && !_investigationClosed && !cancellation.IsCancellationRequested) UpdateProgress(value);
            });
            ProfileScanReceipt receipt;
            if (manager == ModManagerKind.Vortex)
            {
                root = Path.GetFullPath(string.IsNullOrWhiteSpace(root) ? DefaultVortexContextPath : root.Trim().Trim('"'));
                WorkspaceStatusTextBlock.Text = "Waiting for Vortex. Open Vortex with Cyberpunk 2077 active and the extension enabled.";
                VortexManagerContext context = await RefreshVortexContextAsync(root, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                bool sameProfile = _receipt?.InstallationId == ProfileInstallationIdentity.Create("Vortex", context.GameRoot + "|" + context.ProfileId);
                if (useCommitted && !sameProfile)
                    throw new InvalidDataException("Vortex switched profiles. Use Connect to scan the new profile, or return to the previous one in Vortex and retry.");
                _scanAttempt = new(manager, context.GameRoot, context.ProfileName, root, null);
                if (sameProfile) IncludeRecoveryAction(throwOnFailure);
                profile = new VortexProfileOption(context.ProfileName, root);
                WorkspaceStatusTextBlock.Text = "Scanning the active Vortex profile…";
                receipt = await Task.Run(() => ProfileScanCoordinator.ScanVortex(root, DateTimeOffset.UtcNow, progress, cancellation.Token));
                RequireVortexIdentity(receipt, context);
                if (receipt.EditableArchiveOrderEvidence?.RequiresVortexRefresh == true)
                {
                    WorkspaceStatusTextBlock.Text = "The archive list changed. Refreshing the same Vortex profile…";
                    var latest = await RefreshVortexContextAsync(root, cancellation.Token);
                    if (latest.ProfileId != context.ProfileId || !string.Equals(latest.GameRoot, context.GameRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Vortex changed profiles during the scan. Connect to the intended profile again.");
                    receipt = await Task.Run(() => ProfileScanCoordinator.ScanVortex(root, DateTimeOffset.UtcNow, progress, cancellation.Token));
                    RequireVortexIdentity(receipt, latest);
                    profile = new VortexProfileOption(latest.ProfileName, root);
                }
            }
            else if (manager == ModManagerKind.Manual && profile is ManualProfileOption manual)
            {
                receipt = await Task.Run(() => ProfileScanCoordinator.ScanManual(manual.GameRoot, DateTimeOffset.UtcNow, progress, cancellation.Token));
            }
            else if (manager == ModManagerKind.Mo2 && profile is Mo2Profile mo2)
            {
                receipt = await Task.Run(() => ProfileScanCoordinator.Scan(root, mo2, DateTimeOffset.UtcNow, progress, cancellation.Token));
            }
            else throw new InvalidOperationException("Choose a profile for this installation.");
            cancellation.Token.ThrowIfCancellationRequested();
            if (_investigationClosed || !ReferenceEquals(cancellation, _scanCancellation)) return;
            if (!useCommitted && (manager != _managerKind || Mo2RootTextBox.Text != submittedLocation
                || manager != ModManagerKind.Vortex && !Equals(profile, ProfileComboBox.SelectedItem)))
                throw new InvalidOperationException("The selected profile changed during the scan. Scan the new selection.");
            if (throwOnFailure && (_receipt is null || _receipt.InstallationId != receipt.InstallationId || _receipt.ProfileName != receipt.ProfileName))
                throw new InvalidDataException("The active profile changed. Return to the original profile and retry.");
            bool switched = !useCommitted && _receipt is { } previous && (previous.ManagerKind != receipt.ManagerKind
                || previous.InstallationId != receipt.InstallationId || previous.ProfileName != receipt.ProfileName);
            await LoadReceipt(receipt, root, profile, preserveArchiveUndo || _workspace.CanUndo);
            if (_investigationClosed) return;
            if (switched && navigationAtStart == _navigationRevision)
            {
                NavigateTo(ArchiveTab);
                _back.Clear();
            }
            _scanAttempt = null;
            if (!keepStaged)
            {
                if (profile is VortexProfileOption vortex)
                {
                    Mo2RootTextBox.Text = vortex.ContextPath;
                    BindSingleOption(vortex);
                }
                SetSelectorVisible(false);
            }
            if (!_preferences.TrySave(new WorkspacePreference(_committedSelection!.Root, receipt.ProfileName, manager, _committedSelection.ContextPath)))
                FooterStatusTextBlock.Text = "Scan complete, but the installation and profile could not be saved for next time.";
            RecordAction("profile-scan", "completed", $"{receipt.ResourceConflicts.Length:N0} archive conflicts, {CodeCaseWorkspace.Counts(CodeWorkItems()).NeedsDecision:N0} code decisions");
            CompleteScanPresentation();
        }
        catch (OperationCanceledException)
        {
            if (throwOnFailure) throw;
            WorkspaceStatusTextBlock.Text = _receipt is null ? "Scan cancelled. No incomplete scan results were saved." : "Scan cancelled. Still showing the previous scan.";
            ScanPhaseTextBlock.Text = FooterStatusTextBlock.Text = "Cancelled";
            RecordAction("profile-scan", "cancelled", "No partial receipt was saved");
        }
        catch (Exception exception)
        {
            if (throwOnFailure) throw;
            if (!started)
            {
                _sessionActions.Clear();
                _scanAttempt = new(manager, Mo2RootTextBox.Text, "", null, null);
            }
            SetSelectorVisible(true);
            InvalidateMixedManagerReceiptAndShowScanError(exception);
            ScanPhaseTextBlock.Text = "Failed";
            if (_receipt is not null) WorkspaceStatusTextBlock.Text = "Scan failed. Still showing the previous scan.";
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation)) _scanCancellation = null;
            SetScanLocked(false);
            ExportButton.IsEnabled = _receipt is not null && !_historyBusy && _noteSaveTask.IsCompleted;
        }
    }

    internal static void RequireVortexIdentity(ProfileScanReceipt receipt, VortexManagerContext context)
    {
        if (receipt.VortexContextId != context.ContextId || receipt.InstallationId != ProfileInstallationIdentity.Create("Vortex", context.GameRoot + "|" + context.ProfileId))
            throw new InvalidDataException("The Vortex profile or deployment changed during the scan. Refresh to scan the current profile.");
    }
}
