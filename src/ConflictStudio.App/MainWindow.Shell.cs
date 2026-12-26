using ConflictStudio.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private readonly List<TabItem> _back = [];
    private TabItem? _lastTab;
    private bool _goingBack;
    private CancellationTokenSource? _discovery;
    private bool _shellReady;
    private bool _detecting;
    private int _navigationRevision;

    private bool NavigateShortcut(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control) return false;
        RadioButton? link = key switch
        {
            Key.D1 => ArchiveLink,
            Key.D2 => InvestigateLink,
            Key.D3 => HistoryLink,
            Key.D4 => SupportLink,
            _ => null
        };
        if (link is null) return false;
        link.SetCurrentValue(RadioButton.IsCheckedProperty, true);
        NavigateTo((TabItem)MainTabControl.SelectedItem);
        link.Focus();
        return true;
    }

    private void NavigateTo(TabItem tab)
    {
        CloseInspector();
        if (SearchPanel.Visibility == Visibility.Visible) CloseSearch();
        if (tab.IsSelected) _navigationRevision++;
        else tab.IsSelected = true;
    }

    private void InitializeShell()
    {
        Rect area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width - 48));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height - 48));
        _lastTab = ArchiveTab;
        _shellReady = true;
        MainTabControl.SelectionChanged += DestinationChanged;
        PreviewKeyDown += ShellKeyDown;
        Loaded += async (_, _) =>
        {
            if (_receipt is null && !_scanLocked) await DetectInstallationsAsync();
        };
        _workspace.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(_workspace.CanApply) or nameof(_workspace.CanReset))
                Dispatcher.InvokeAsync(UpdateShell);
        };
        UpdateShell();
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MainTabControl) || MainTabControl.SelectedItem is not TabItem tab || tab == _lastTab) return;
        if (SearchPanel.Visibility == Visibility.Visible) CloseSearch();
        if (_returnToSearch && tab != _resultTab) _returnToSearch = false;
        if (tab != ArchiveTab) _sharedArchiveOrigin = null;
        if (!_goingBack && !_restoringView && _lastTab is not null)
        {
            if (_back.Count == 12) _back.RemoveAt(0);
            _back.Add(_lastTab);
        }
        _lastTab = tab;
        _navigationRevision++;
        if (tab == SupportTab) UpdateSupportSurface();
        if (tab == HistoryTab) RefreshCurrentHistoryScope();
        UpdateShell();
    }

    private void NavigationClicked(object sender, RoutedEventArgs e)
    {
        if (MainTabControl.SelectedItem is TabItem current) NavigateTo(current);
    }

    private void ShowCoverageClicked(object sender, RoutedEventArgs e)
    {
        NavigateTo(SupportTab);
        ScanCoverageExpander.IsExpanded = true;
        CoverageScroll.ScrollToHome();
        ScanCoverageExpander.Focus();
    }

    private void BackClicked(object sender, RoutedEventArgs e)
    {
        if (ArchiveInspector.IsVisible)
        {
            InspectorBackClicked(sender, e);
            return;
        }
        if (ReturnToSearch()) return;
        if (_back.Count == 0) return;
        TabItem previous = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _goingBack = true;
        try { NavigateTo(previous); }
        finally { _goingBack = false; }
        UpdateShell();
    }

    private async void ShellKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (ArchiveInspector.IsVisible)
        {
            if (key == Key.Escape || key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                InspectorBackClicked(sender, e);
                e.Handled = true;
            }
            else if (NavigateShortcut(key, Keyboard.Modifiers)) e.Handled = true;
            return;
        }
        if (SearchPanel.Visibility == Visibility.Visible && key is Key.Escape or Key.Enter && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not Button)
        {
            e.Handled = true;
            if (key == Key.Escape) DismissSearch();
            else OpenSelectedSearchResult();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Left && BackButton.IsEnabled) BackClicked(sender, e);
        else if (NavigateShortcut(key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.K && _receipt is not null && !_scanLocked && !_archiveOperationLocked) ShowSearch(false);
        else if (Keyboard.Modifiers == ModifierKeys.None && key == Key.F5 && HeaderRefresh.IsEnabled && _receipt is not null)
        {
            e.Handled = true;
            await RefreshCurrentAsync();
            return;
        }
        else return;
        e.Handled = true;
    }

    private void UpdateShell()
    {
        if (!_shellReady || _investigationClosed) return;
        bool busy = _scanLocked || _archiveOperationLocked;
        bool scanned = _receipt is not null;
        SetupScroll.Visibility = !scanned && !_scanLocked ? Visibility.Visible : Visibility.Collapsed;
        InitialScan.Visibility = !scanned && _scanLocked ? Visibility.Visible : Visibility.Collapsed;
        ArchiveWorkspace.Visibility = scanned ? Visibility.Visible : Visibility.Collapsed;
        ResultsPanel.Visibility = ProfileDetails.Visibility = PriorityPanel.Visibility = CoverageLink.Visibility = scanned ? Visibility.Visible : Visibility.Collapsed;
        ResultsPanel.IsEnabled = !busy;
        BackButton.IsEnabled = _back.Count > 0 || SearchPanel.Visibility == Visibility.Visible || _returnToSearch || ArchiveTab.IsSelected && _sharedArchiveOrigin is not null;
        GlobalFindButton.Visibility = scanned ? Visibility.Visible : Visibility.Collapsed;
        GlobalFindButton.IsEnabled = !busy;
        ChangeProfileButton.IsEnabled = !busy;
        DetectedButton.IsEnabled = !busy && !_detecting;
        DetectedButton.Visibility = scanned && SetupPanel.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        ChangeProfileButton.Visibility = scanned || !ArchiveTab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        ChangeProfileButton.Content = SetupPanel.Visibility == Visibility.Visible && scanned ? "Keep current" : scanned ? "Change profile" : "Set up";
        HeaderRefresh.IsEnabled = scanned && !busy;
        HeaderRefresh.Visibility = scanned && !_scanLocked && (SetupPanel.Visibility != Visibility.Visible || HasStagedChanges) ? Visibility.Visible : Visibility.Collapsed;
        HeaderRefresh.Content = HasStagedChanges ? "Rescan current" : "Scan again";
        HeaderCancel.Visibility = _scanLocked && SetupPanel.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        ScanPhaseTextBlock.Visibility = _scanLocked ? Visibility.Visible : Visibility.Collapsed;
        CustomVortexLocation.IsEnabled = !busy;
        ScanProgressBar.Visibility = _scanLocked ? Visibility.Visible : Visibility.Collapsed;
        PendingButton.Visibility = _workspace.HasPendingOrder || _archiveNeedsRefresh ? Visibility.Visible : Visibility.Collapsed;
        PendingButton.IsEnabled = !busy;
        PendingButton.Content = _archiveNeedsRefresh ? "Retry archive scan" : "Order preview";
        SuggestedInstallations.IsEnabled = !busy;
        RetryDetection.IsEnabled = !busy && !_detecting;
        ShellIdentity.Text = _receipt is null ? "Cyberpunk 2077" : $"{ManagerLabel(_receipt.ManagerKind)}   /   {_receipt.ProfileName}";
        ShellIdentity.ToolTip = _committedSelection?.Root ?? _receipt?.ProfileName;
        ShellFreshness.Text = _scanLocked ? "Scanning…" : _receipt is null ? "No scan yet"
            : $"Last scan · {_receipt.ScannedAtUtc.ToLocalTime():g}" + (_scanAttempt is not null ? "   ·   Showing earlier results" : HasStagedChanges ? "   ·   Selection not applied" : "");
        ShellFreshness.Foreground = _scanAttempt is not null && scanned ? System.Windows.Media.Brushes.Khaki : (System.Windows.Media.Brush)FindResource("Muted");
    }

    private static string ManagerLabel(ModManagerKind manager) => manager == ModManagerKind.Mo2 ? "MO2" : manager == ModManagerKind.Manual ? "Deployed game" : "Vortex";

    private void SetSelectorVisible(bool visible)
    {
        if (!_shellReady) return;
        SetupPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateShell();
    }

    private void ChangeProfileClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked) return;
        if (_receipt is not null && SetupPanel.Visibility == Visibility.Visible)
        {
            RestoreCommittedSelection();
            SetSelectorVisible(false);
            return;
        }
        SetSelectorVisible(true);
        if (_receipt is null) NavigateTo(ArchiveTab);
        if (Mo2RootTextBox.Visibility == Visibility.Visible)
        {
            Mo2RootTextBox.Focus();
            Mo2RootTextBox.SelectAll();
        }
        else FindProfilesButton.Focus();
    }

    private async void RefreshHeaderClicked(object sender, RoutedEventArgs e)
    {
        if (!_scanLocked && !_archiveOperationLocked && _receipt is not null) await RefreshCurrentAsync();
    }

    private void DismissErrorClicked(object sender, RoutedEventArgs e) => ErrorTextBlock.Visibility = Visibility.Collapsed;
    private async void GoToArchiveClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked) return;
        if (_archiveNeedsRefresh) await RetryArchiveScanAsync();
        else
        {
            if (SearchPanel.Visibility == Visibility.Visible) CloseSearch();
            NavigateTo(ArchiveTab);
        }
    }
    private void GoToSupportClicked(object sender, RoutedEventArgs e) => NavigateTo(SupportTab);

    private async Task DetectInstallationsAsync()
    {
        if (_detecting || _investigationClosed || _scanLocked || _archiveOperationLocked) return;
        _detecting = true;
        UpdateShell();
        using CancellationTokenSource pending = new();
        _discovery = pending;
        DiscoveryMessage.Text = "Looking for local installations…";
        try
        {
            InstallationCandidate[] choices = await FindInstallationsAsync(pending.Token);
            if (_investigationClosed || pending.IsCancellationRequested) return;
            SuggestedInstallations.ItemsSource = choices;
            DiscoveryMessage.Text = choices.Length == 0 ? "No installation detected. You can still select one manually." : "Detected on this PC";
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DiscoveryMessage.Text = "Automatic detection failed. Choose a location manually.";
            _diagnostics.TryWrite("installation-discovery", ex);
        }
        finally { _detecting = false; _discovery = null; UpdateShell(); }
    }

    private async void DetectAgainClicked(object sender, RoutedEventArgs e) => await DetectInstallationsAsync();

    private async void DetectedClicked(object sender, RoutedEventArgs e)
    {
        if (_detecting || _scanLocked || _archiveOperationLocked) return;
        DetectedButton.IsEnabled = false;
        await DetectInstallationsAsync();
        if (_investigationClosed) return;
        UpdateShell();
        if (!DetectedButton.IsVisible || !DetectedButton.IsEnabled) return;
        ContextMenu menu = new() { PlacementTarget = DetectedButton };
        foreach (InstallationCandidate choice in SuggestedInstallations.Items)
        {
            var item = new MenuItem { Header = $"{ManagerLabel(choice.Manager)} · {choice.Name}   {choice.Root}", ToolTip = choice.Detail };
            item.Click += async (_, _) => await SelectInstallationAsync(choice);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No installations detected. Browse to a folder.", IsEnabled = false });
        menu.IsOpen = true;
    }

    private async void ChooseCandidateClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || sender is not Button { DataContext: InstallationCandidate candidate }) return;
        SetSelectorVisible(true);
        try { await SelectInstallationAsync(candidate); }
        catch (Exception ex) { ShowError("installation-selection", ex); }
    }

    private void RefreshOverview()
    {
        UpdateShell();
        if (!_shellReady || _receipt is not { } scan || _investigationClosed) return;
        ConflictWorkItem[] rows = CodeWorkItems();
        CodeCaseCounts counts = CodeCaseWorkspace.Counts(rows);
        int diagnostics = rows.Count(value => value.Surface == ConflictSurface.Diagnostic);
        bool missingNames = scan.ResourcePathIndexEvidence is { State: ResourcePathIndexState.Unavailable };
        bool maintenance = scan.ArchiveOrderEvidence is { Kind: ArchiveOrderEvidenceKind.ManagedModlist, IgnoredEntries.Length: > 0, PreserveInactiveArchives: false };
        bool limited = !scan.DeploymentFresh || scan.ArchiveFailures.Length > 0 || scan.SourceFailures?.Length > 0 || scan.ArchiveWarnings?.Length > 0
            || scan.ResourcePathIndexEvidence?.State == ResourcePathIndexState.Failed
            || scan.ArchiveXlFailures.Length > 0 || scan.CodeCoverage is not { UnsupportedTweakFiles: 0, UnreadableInputs: 0, DynamicCallbacks: 0 }
            || scan.ArchiveOrderEvidence?.Kind == ArchiveOrderEvidenceKind.Unresolved;
        int loose = rows.Count(item => item.Surface == ConflictSurface.VirtualFile && item.IsCodeCase);
        ConfirmedValue.Text = counts.ProvenConflicts.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        NeedsValue.Text = counts.NeedsDecision.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        ConfirmedValue.Foreground = counts.ProvenConflicts > 0 ? System.Windows.Media.Brushes.Salmon : (System.Windows.Media.Brush)FindResource("Muted");
        NeedsValue.Foreground = counts.NeedsDecision > 0 ? System.Windows.Media.Brushes.Khaki : (System.Windows.Media.Brush)FindResource("Muted");
        FilesValue.Text = loose.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        PackedValue.Text = scan.ResourceConflicts.Length.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        ProblemsValue.Text = diagnostics.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        CoverageLink.Content = limited ? "Incomplete scan · details" : "Scan coverage";
        CoverageLink.Foreground = limited ? System.Windows.Media.Brushes.Khaki : (System.Windows.Media.Brush)FindResource("Muted");
        CoverageLink.ToolTip = CoverageSummaryTextBlock.Text;
        PresentArchiveStart();
        OverviewTitle.Text = limited ? "Some checks were incomplete" : counts.ProvenConflicts > 0 ? "Conflicts to investigate"
            : counts.NeedsDecision > 0 ? "Review these changes" : "No open code or file conflicts detected";
        OverviewSubtitle.Text = limited ? "Check scan coverage before drawing conclusions. The findings below reflect the files Studio could inspect."
            : missingNames && scan.ArchiveOrder.Length > 0 ? "Some packed files are identified by hash because the optional filename index is unavailable. You can still compare their contents."
            : "Start with conflicting changes. An override can be intentional, and a scan can’t establish in-game compatibility.";
        if (maintenance) OverviewSubtitle.Text += " Optional cleanup is available in Archive load order for inactive entries.";
        OverviewIdentity.Text = $"{ManagerLabel(scan.ManagerKind)} · {scan.ProfileName}\n{scan.ActiveProviders.Length:N0} providers · {scan.ArchiveOrder.Length:N0} archives";
        OverviewLocation.Text = _committedSelection?.Root ?? Mo2RootTextBox.Text;
        ConflictWorkItem[] priority = rows.Where(item => item.IsCodeCase && item.IsActionable && item.State != ConflictWorkState.Reviewed)
            .OrderByDescending(item => item.CaseKind == ConflictCaseKind.ProvenConflict).Take(6).ToArray();
        PriorityFindings.ItemsSource = priority;
        OverviewEmpty.Visibility = priority.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        OverviewEmpty.Text = priority.Length > 0 ? "" : limited ? "Open Scan coverage in Support to check the limitations."
            : scan.ResourceConflicts.Length > 0 ? "Check shared resources if you want a different archive to win. No order change is required just because files overlap."
            : "Save a reference in Compare scans before your next mod update.";
        UpdateChangesSummary();
    }

    private void UpdateChangesSummary()
    {
        var comparison = _historyComparison;
        int changes = comparison is null ? 0 : comparison.ChangeCount + comparison.ProviderChanges.Length;
        ChangesValue.Text = comparison is null ? "—" : changes.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        ChangesTile.ToolTip = comparison is null ? _historyBusy ? "Loading scan history…" : "Compare with the previous scan or a saved reference."
            : $"{comparison.ChangeCount:N0} finding changes and {comparison.ProviderChanges.Length:N0} provider changes since the {(SelectedTag(HistoryReferenceComboBox, "previous") == "baseline" ? "saved reference" : "previous scan")}.";
    }

    private void SummaryClicked(object sender, RoutedEventArgs e)
    {
        if (_receipt is null || sender is not Button { Tag: string scope }) return;
        if (scope == "History")
        {
            SelectTag(HistoryFilterComboBox, "Changes");
            NavigateTo(HistoryTab);
        }
        else if (scope == "Packed") OpenArchiveResult(null);
        else if (scope == "Diagnostic" && ProblemsValue.Text == "0") ShowCoverageClicked(sender, e);
        else OpenInvestigation(scope);
    }

    private void OpenPriorityFinding(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConflictWorkItem item }) OpenInvestigation("All", item: item);
    }
}
