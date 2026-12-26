using ConflictStudio.Core;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ConflictStudio.App;

public partial class MainWindow : Window, IDisposable
{
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new() { WriteIndented = true };
    private readonly ArchiveOrderWorkspaceViewModel _workspace = new();
    private readonly DiagnosticLog _diagnostics;
    private readonly WorkspacePreferenceStore _preferences;
    private readonly string _defaultVortexContextPath;
    private readonly string _decisionDirectory;
    private readonly ArchiveConflictTreeViewModel _archiveTree = new();
    private readonly List<DiagnosticAction> _sessionActions = [];
    private ModManagerKind _managerKind = ModManagerKind.Mo2;
    private ProfileScanReceipt? _receipt;
    private ConflictWorkItem[] _workItems = [];
    private SourceFileLocations? _sourceFileLocations;
    private CodeComparisonWindow? _codeComparisonWindow;
    private EvidenceDecision[] _decisions = [];
    private CancellationTokenSource? _scanCancellation;
    private bool _scanLocked;
    private bool _archiveOperationLocked;
    private Point _archiveDragStart;
    private string[] _draggedArchives = [];
    private string? _archivePressedForDrag;
    private string[] _archiveSelectionAtPress = [];
    private bool _archivePressedWasSelected;
    private bool _archiveSelectionModifier;
    private ArchiveConflictNode? _selectedArchiveNode;
    private ArchiveOrderProblemLane _orderProblemLane;
    private bool _syncingArchiveSelection;
    private bool _restoringWorkspace;
    private readonly DispatcherTimer _archiveFilterTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private int _archiveFilterRevision;
    private ResourceProvider[] _archiveRelationshipResources = [];
    private ResourceProvider[] _archivePreviewResources = [];
    private ArchiveRailItem[] _archiveRailItems = [];
    private ArchiveRailItem[] _archiveMatches = [];
    private bool _restoringArchiveFind;
    private string[] _selectedArchiveNames = [];
    private ScrollViewer? _loadOrderScrollViewer;
    private ScrollViewer? _conflictScrollViewer;
    private bool _syncingArchiveScrollbars;
    private bool _syncingManagerMode;
    private readonly DispatcherTimer _archiveDragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private int _archiveDragScrollLines;
    private int _archiveDragWheelRemainder;
    private bool _archiveDragActive;
    private bool _previewingArchiveOrder;
    private bool _archivePreviewUnavailable;
    private bool _allowClose;
    private bool _applyingPendingOrderForClose;
    private string DefaultVortexContextPath => _defaultVortexContextPath;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cyberpunk Conflict Studio")) { }

    internal MainWindow(string applicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationData);
        _defaultVortexContextPath = Path.Combine(applicationData, "vortex", "context.json");
        _preferences = new WorkspacePreferenceStore(applicationData);
        _diagnostics = new DiagnosticLog(applicationData);
        _decisionDirectory = Path.Combine(applicationData, "decisions");
        InitializeComponent();
        DataContext = _workspace;
        InitializeInvestigation(applicationData);
        ArchiveOrderListBox.AllowDrop = true;
        ArchiveOrderListBox.PreviewMouseLeftButtonDown += ArchiveOrderMouseDown;
        ArchiveOrderListBox.MouseMove += ArchiveOrderMouseMove;
        ArchiveOrderListBox.DragOver += ArchiveOrderDragOver;
        ArchiveOrderListBox.DragLeave += ArchiveOrderDragLeave;
        ArchiveOrderListBox.Drop += ArchiveOrderDrop;
        ArchiveOrderListBox.PreviewMouseWheel += ArchiveOrderMouseWheel;
        ArchiveConflictTreeView.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(ConflictTreeExtentChanged));
        ArchiveConflictTreeView.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler(ConflictTreeExtentChanged));
        Loaded += ConnectArchiveScrollbars;
        Loaded += (_, _) => Dispatcher.BeginInvoke(ConnectStyledScrollbars, DispatcherPriority.Loaded);
        MainTabControl.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(ConnectStyledScrollbars, DispatcherPriority.Loaded);
        TechnicalEvidenceExpander.Expanded += (_, _) => Dispatcher.BeginInvoke(ConnectStyledScrollbars, DispatcherPriority.Loaded);
        _archiveFilterTimer.Tick += (_, _) =>
        {
            _archiveFilterTimer.Stop();
            ApplyArchiveTreeFilter();
        };
        _archiveDragScrollTimer.Tick += (_, _) => ScrollArchiveOrderDuringDrag();
        OpenSelectedArchiveButton.IsEnabled = false;
        HistoricalDiagnosticsTextBox.Text = _diagnostics.ReadRecent();
        Loaded += RestoreWorkspacePreference;
        InitializeShell();
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e) => await RunArchiveChangeAsync(false);

    private async void DiscoverProfilesClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked) return;
        try
        {
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            if (_managerKind == ModManagerKind.Vortex)
            {
                await ScanSelectedProfileAsync();
                return;
            }
            if (_managerKind == ModManagerKind.Manual)
            {
                RecordAction("profile-discovery", "started", "Opening the Cyberpunk installation folder picker");
                OpenFolderDialog gamePicker = new() { Title = "Choose the Cyberpunk 2077 installation folder", Multiselect = false };
                if (Directory.Exists(Mo2RootTextBox.Text)) gamePicker.InitialDirectory = Mo2RootTextBox.Text;
                if (gamePicker.ShowDialog(this) != true)
                {
                    RecordAction("profile-discovery", "cancelled", "Folder selection cancelled");
                    return;
                }
                Mo2RootTextBox.Text = gamePicker.FolderName;
                if (!TryStageGame()) throw new DirectoryNotFoundException("Choose the Cyberpunk 2077 installation folder.");
                RecordAction("profile-discovery", "completed", gamePicker.FolderName);
                if (_receipt is null) await ScanSelectedProfileAsync();
                return;
            }
            RecordAction("profile-discovery", "started", "Opening the MO2 folder picker");
            OpenFolderDialog picker = new() { Title = "Choose the MO2 instance folder containing ModOrganizer.ini", Multiselect = false };
            if (Directory.Exists(Mo2RootTextBox.Text)) picker.InitialDirectory = Mo2RootTextBox.Text;
            if (picker.ShowDialog(this) != true)
            {
                RecordAction("profile-discovery", "cancelled", "Folder selection cancelled");
                return;
            }
            Mo2RootTextBox.Text = picker.FolderName;
            if (DiscoverMo2Location(picker.FolderName) && _receipt is null) await ScanSelectedProfileAsync();
        }
        catch (Exception exception) { ShowError("profile-discovery", exception); }
    }

    private string? _pendingMo2Profile;

    private bool DiscoverMo2Location(string location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            WorkspaceStatusTextBlock.Text = "Browse to the MO2 instance folder or paste the path to ModOrganizer.ini and select Scan.";
            return false;
        }
        Mo2ProfileWorkspaceViewModel workspace = new();
        workspace.Discover(Mo2InstancePathResolver.Resolve(location), Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ConflictStudio.exe"), _pendingMo2Profile, _preferences.Load());
        return BindMo2Profiles(workspace);
    }

    private bool BindMo2Profiles(Mo2ProfileWorkspaceViewModel workspace)
    {
        bool wasRestoring = _restoringWorkspace;
        _restoringWorkspace = true;
        try
        {
            SelectManagerMode(ModManagerKind.Mo2);
            Mo2RootTextBox.Text = workspace.Root!;
            ProfileComboBox.ItemsSource = workspace.Profiles;
            ProfileComboBox.SelectedItem = workspace.SelectedProfile;
            RecordAction("profile-discovery", "completed", $"Found {workspace.Profiles.Count} profiles");
            if (workspace.SelectedProfile is not null)
            {
                WorkspaceStatusTextBlock.Text = "Select Scan to check this profile.";
                return true;
            }
            SetSelectorVisible(true);
            WorkspaceStatusTextBlock.Text = workspace.Profiles.Count == 0
                ? "No profiles with modlist.txt were found. Check MO2 Settings > Paths or choose a different instance."
                : workspace.RequestedProfile is not null
                    ? $"Profile '{workspace.RequestedProfile}' was not found. Select a profile from this instance."
                    : "Select the MO2 profile you want to scan.";
            return false;
        }
        finally
        {
            _restoringWorkspace = wasRestoring;
            UpdateSelection();
        }
    }

    private void ProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileComboBox.SelectedItem is Mo2Profile) _pendingMo2Profile = null;
        if (_restoringWorkspace || _scanLocked || _archiveOperationLocked) return;
        if (ProfileComboBox.SelectedItem is not null)
            WorkspaceStatusTextBlock.Text = HasStagedChanges ? "Select Scan to switch profiles. Your current results stay open until the scan succeeds." : "Ready to scan.";
        UpdateSelection();
    }

    private void Mo2RootChanged(object sender, TextChangedEventArgs e)
    {
        if (ProfileComboBox is null) return;
        ProfileComboBox.ItemsSource = null;
        UpdateSelection();
    }

    private async void ManagerModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingManagerMode || _scanLocked || _archiveOperationLocked) return;
        if (ManagerModeComboBox?.SelectedItem is not ComboBoxItem item || item.Tag is not string value || !Enum.TryParse(value, true, out ModManagerKind kind)) return;
        if (ManagerLocationLabel is null || ProfileComboBox is null) return;
        SelectManagerMode(kind);
        ProfileComboBox.ItemsSource = null;
        WorkspacePreference? saved = _preferences.Load();
        if (kind == ModManagerKind.Vortex)
        {
            Mo2RootTextBox.Text = saved?.ManagerKind == kind ? saved.ContextPath ?? DefaultVortexContextPath : DefaultVortexContextPath;
            WorkspaceStatusTextBlock.Text = "Open Vortex with Cyberpunk 2077 active, then connect.";
            if (_receipt is null) await ScanSelectedProfileAsync();
        }
        else
        {
            if (saved?.ManagerKind == kind && string.IsNullOrWhiteSpace(Mo2RootTextBox.Text)) Mo2RootTextBox.Text = saved.Mo2Root;
            if (kind == ModManagerKind.Manual && TryStageGame()) return;
            if (!Directory.Exists(Mo2RootTextBox.Text) && !string.Equals(Path.GetFileName(Mo2RootTextBox.Text), "ModOrganizer.ini", StringComparison.OrdinalIgnoreCase))
                Mo2RootTextBox.Clear();
            WorkspaceStatusTextBlock.Text = kind == ModManagerKind.Manual ? "Choose the Cyberpunk installation folder." : "Choose the MO2 instance folder or paste its ModOrganizer.ini path.";
        }
        UpdateSelection();
    }

    private async void RestoreWorkspacePreference(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreWorkspacePreference;
        if (_scanLocked || _receipt is not null || !string.IsNullOrWhiteSpace(Mo2RootTextBox.Text)) return;
        await RestoreWorkspaceAsync();
    }

    private async Task RestoreWorkspaceAsync(ApplicationLaunchOptions? launchOptions = null)
    {
        try
        {
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            WorkspacePreference? preference = _preferences.Load();
            ApplicationLaunchOptions options = launchOptions ?? ApplicationLaunchOptions.Parse(Environment.GetCommandLineArgs());
            if (string.Equals(options.Manager, "vortex", StringComparison.OrdinalIgnoreCase)
                || options.Manager is null && options.VortexContext is not null
                || options.Manager is null && options.Root is null && options.Profile is null && preference?.ManagerKind == ModManagerKind.Vortex)
            {
                _restoringWorkspace = true;
                SelectManagerMode(ModManagerKind.Vortex);
                Mo2RootTextBox.Text = options.VortexContext ?? preference?.ContextPath ?? DefaultVortexContextPath;
                FindProfilesButton.Content = "Connect";
                _restoringWorkspace = false;
                await ScanSelectedProfileAsync();
                return;
            }
            Mo2ProfileWorkspaceViewModel startup = new();
            _pendingMo2Profile = options.Manager is null || string.Equals(options.Manager, "mo2", StringComparison.OrdinalIgnoreCase) ? options.Profile : null;
            ManagerStartupResolver.ResolveMo2(options, Environment.CurrentDirectory, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ConflictStudio.exe"), preference, startup);
            if (startup.Root is not null)
            {
                if (BindMo2Profiles(startup)) await ScanSelectedProfileAsync();
                return;
            }
            if (options.Manager is null && options.Profile is not null || string.Equals(options.Manager, "mo2", StringComparison.OrdinalIgnoreCase)
                || options.Manager is null && options.Root is null && preference?.ManagerKind == ModManagerKind.Mo2)
            {
                SelectManagerMode(ModManagerKind.Mo2);
                Mo2RootTextBox.Text = options.Root ?? (preference?.ManagerKind == ModManagerKind.Mo2 ? preference.Mo2Root : string.Empty);
                WorkspaceStatusTextBlock.Text = "Choose your MO2 instance folder or paste the path to ModOrganizer.ini and select Scan.";
                SetSelectorVisible(true);
                return;
            }
            ManagerStartupSelection? selection = ManagerStartupResolver.ResolveManual(options, preference);
            if (selection is null)
            {
                if (options.Root is not null || options.Manager is not null || preference is not null)
                {
                    if (preference?.ManagerKind == ModManagerKind.Manual || string.Equals(options.Manager, "manual", StringComparison.OrdinalIgnoreCase))
                        SelectManagerMode(ModManagerKind.Manual);
                    Mo2RootTextBox.Text = options.Root ?? preference?.Mo2Root ?? "";
                    WorkspaceStatusTextBlock.Text = "That installation wasn't found. Choose the current location.";
                    SetSelectorVisible(true);
                }
                return;
            }
            SelectManagerMode(ModManagerKind.Manual);
            Mo2RootTextBox.Text = selection.Root;
            if (TryStageGame()) await ScanSelectedProfileAsync();
        }
        catch (Exception exception)
        {
            SetSelectorVisible(true);
            ShowError("workspace-restore", exception);
        }
        finally { _restoringWorkspace = false; }
    }

    private async void UnifiedScanClicked(object sender, RoutedEventArgs e) => await ScanSelectedProfileAsync();


    private void CancelScanClicked(object sender, RoutedEventArgs e)
    {
        if (_scanCancellation is null)
        {
            RecordAction("profile-scan-cancel", "blocked", "No scan is running");
            return;
        }
        RecordAction("profile-scan-cancel", "requested", "Cancellation requested");
        _scanCancellation.Cancel();
    }

    private void OpenInvestigation(string status, string? provider = null, ConflictWorkItem? item = null)
    {
        if (_receipt is null) return;
        NavigateTo(InvestigateTab);
        bool restoring = _restoringView;
        _restoringView = true;
        try
        {
            QueueSearchTextBox.Clear();
            string area = item?.Surface == ConflictSurface.Diagnostic ? "Diagnostic" : status is "Diagnostic" or "VirtualFile" ? status : "All";
            SelectTag(QueueViewComboBox, item is not null || area != "All" ? "All" : status);
            SelectTag(QueueSurfaceComboBox, area);
            QueueProviderComboBox.SelectedItem = QueueProviderComboBox.Items.Cast<string>().FirstOrDefault(value => string.Equals(value, provider, StringComparison.OrdinalIgnoreCase)) ?? "All mods";
            QueueOtherProviderComboBox.SelectedIndex = 0;
        }
        finally { _restoringView = restoring; }
        ApplyQueueFilter();
        if (item is not null)
        {
            WorkQueueDataGrid.SelectedItem = WorkQueueDataGrid.Items.Cast<ConflictWorkItem>().FirstOrDefault(row =>
                row.Surface == item.Surface && row.Target == item.Target && row.EvidenceSha256 == item.EvidenceSha256);
        }
        if (WorkQueueDataGrid.SelectedItem is ConflictWorkItem selected) WorkQueueDataGrid.ScrollIntoView(selected);
        ScheduleViewSave();
    }

    private void FindingScopeClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string status }) OpenInvestigation(status);
    }

    private void InspectModClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedProviderComboBox.SelectedItem is string provider) ShowMod(provider);
    }

    private void ClearFindingFiltersClicked(object sender, RoutedEventArgs e) => OpenInvestigation("Actionable");

    private void ClearFindingFieldClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string field }) return;
        if (FindName(field) is TextBox search) search.Clear();
        else if (FindName(field) is ComboBox filter) filter.SelectedIndex = 0;
    }

    private void TechnicalDetailsExpanded(object sender, RoutedEventArgs e)
    {
        ConflictWorkItem[] items = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
        ExpertEvidenceTextBox.Text = items.Length == 1 ? ExactEvidence(items[0]) : string.Join(Environment.NewLine + Environment.NewLine, items.Select(item => item.Target + Environment.NewLine + ExactEvidence(item)));
    }

    private void QueueFilterChanged(object sender, EventArgs e)
    {
        if (_restoringView) return;
        ApplyQueueFilter();
        ScheduleViewSave();
    }

    private void QueueSelectionChanged(object sender, SelectionChangedEventArgs e) => PresentSelection();

    private void PresentSelection()
    {
        _draftKey = null;
        UpdateFindingNavigation();
        Dispatcher.BeginInvoke(ConnectStyledScrollbars, DispatcherPriority.Loaded);
        ConflictWorkItem[] selected = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
        CodeCaseDetailScrollViewer.ScrollToTop();
        ExpertEvidenceTextBox.Clear();
        CopyNextStepButton.IsEnabled = ShowTechnicalEvidenceButton.IsEnabled = selected.Length > 0;
        InspectModButton.IsEnabled = OpenContributingModButton.IsEnabled = selected.Any(row => row.Providers.Length > 0);
        ReviewPanel.Visibility = selected.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReviewHeadingTextBlock.Text = selected.Length > 1 ? $"Review {selected.Length:N0} selected findings together" : "Review outcome and optional note";
        FindingCountTextBlock.Text = $"{WorkQueueDataGrid.Items.Count:N0} shown · {selected.Length:N0} selected";
        ViewCodeButton.IsEnabled = selected.Length == 1 && selected[0].Comparisons.Length > 0;
        ViewCodeButton.ToolTip = selected.Length != 1 ? "Select one finding to view its supporting code." : ViewCodeButton.IsEnabled
            ? "Compare the exact operations supporting this finding."
            : "No exact supporting comparison was recorded for this finding. Its files remain available below.";
        SelectedFileComboBox.ItemsSource = _sourceFileLocations?.ForItems(selected) ?? [];
        SelectedFileComboBox.SelectedIndex = SelectedFileComboBox.Items.Count > 0 ? 0 : -1;
        SelectedFilesPanel.Visibility = SelectedFileComboBox.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Length == 0)
        {
            PresentReviewContext(selected);
            UpdateReviewActions();
            SelectedClassificationTextBlock.Text = "Select a case";
            SelectedTargetTextBlock.Text = "Select a row to see details";
            SelectedMeaningTextBlock.Text = string.Empty;
            SelectedSummaryTextBlock.Text = string.Empty;
            SelectedProofTextBlock.Text = string.Empty;
            SelectedBoundaryTextBlock.Text = string.Empty;
            SelectedProvidersTextBlock.Text = string.Empty;
            SelectedActionTextBlock.Text = string.Empty;
            SelectedHashTextBlock.Text = string.Empty;
            ExpertEvidenceTextBox.Text = string.Empty;
            TechnicalEvidenceExpander.IsExpanded = false;
            CopyEvidenceButton.IsEnabled = false;
            SelectedProviderComboBox.ItemsSource = null;
            ReviewOutcomeComboBox.SelectedIndex = -1;
            ReviewRationaleTextBox.Text = string.Empty;
            SaveReviewButton.Content = "Save review";
            ReopenButton.Content = "Reopen";
            SaveReviewButton.IsEnabled = false;
            ReopenButton.IsEnabled = false;
            return;
        }
        int reopenableCount = selected.Count(IsReviewed);
        ReopenButton.IsEnabled = reopenableCount > 0;
        if (selected.Length > 1)
        {
            PresentReviewContext(selected);
            string[] providers = selected.SelectMany(value => value.Providers).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
            SelectedClassificationTextBlock.Text = "Multiple findings";
            SelectedTargetTextBlock.Text = $"{selected.Length:N0} cases selected";
            SelectedMeaningTextBlock.Text = "The selected items may describe different kinds of overlap and need different decisions.";
            SelectedSummaryTextBlock.Text = string.Join(" · ", selected.GroupBy(value => value.ClassificationLabel).OrderBy(value => value.Key, StringComparer.OrdinalIgnoreCase).Select(value => $"{value.Count():N0} {value.Key}"));
            SelectedProofTextBlock.Text = "Saving applies the same review choice to every selected item.";
            SelectedBoundaryTextBlock.Text = "Do not give different problems the same answer. Check each item separately if you are unsure.";
            SelectedProvidersTextBlock.Text = string.Join("  ↔  ", providers);
            SelectedActionTextBlock.Text = "Save one review choice only if it fits every selected item. Otherwise, select fewer items first.";
            SelectedHashTextBlock.Text = $"{selected.Length:N0} case IDs selected";
            ReviewRationaleTextBox.Text = string.Empty;
            ReviewOutcomeComboBox.SelectedIndex = -1;
            SelectedProviderComboBox.ItemsSource = providers;
            SelectedProviderComboBox.SelectedIndex = providers.Length > 0 ? 0 : -1;
            TechnicalEvidenceExpander.IsExpanded = false;
            CopyEvidenceButton.IsEnabled = true;
            SaveReviewButton.Content = $"Save review ({selected.Length:N0})";
            ReopenButton.Content = reopenableCount == 0 ? "Reopen" : $"Reopen ({reopenableCount:N0})";
            LoadReviewDraft(selected);
            return;
        }
        ConflictWorkItem item = selected[0];
        SelectedClassificationTextBlock.Text = string.IsNullOrWhiteSpace(item.AnalysisLabel) ? item.ClassificationLabel : item.AnalysisLabel;
        SelectedTargetTextBlock.Text = item.Target;
        SelectedMeaningTextBlock.Text = item.MeaningLabel;
        SelectedSummaryTextBlock.Text = item.Summary;
        SelectedProofTextBlock.Text = item.ProofLabel;
        SelectedBoundaryTextBlock.Text = item.BoundaryLabel;
        SelectedProvidersTextBlock.Text = string.Join("  ↔  ", item.Providers);
        SelectedActionTextBlock.Text = item.NextAction;
        SelectedHashTextBlock.Text = "Case ID: " + item.EvidenceSha256;
        ReviewRationaleTextBox.Text = string.Empty;
        ReviewOutcomeComboBox.SelectedIndex = -1;
        if (item.ReviewRationale is not null)
        {
            ComboBoxItem? outcome = ReviewOutcomeComboBox.Items.Cast<ComboBoxItem>().FirstOrDefault(value => item.ReviewRationale.StartsWith(value.Tag?.ToString() ?? string.Empty, StringComparison.Ordinal));
            ReviewOutcomeComboBox.SelectedItem = outcome;
            if (outcome?.Tag?.ToString() is string outcomeName) ReviewRationaleTextBox.Text = CodeCaseWorkspace.ReviewNotes(item.ReviewRationale, outcomeName);
        }
        SelectedProviderComboBox.ItemsSource = item.Providers;
        SelectedProviderComboBox.SelectedIndex = item.Providers.Length > 0 ? 0 : -1;
        if (TechnicalEvidenceExpander.IsExpanded) ExpertEvidenceTextBox.Text = ExactEvidence(item);
        CopyEvidenceButton.IsEnabled = true;
        SaveReviewButton.Content = "Save review";
        ReopenButton.Content = "Reopen";
        PresentReviewContext(selected);
        LoadReviewDraft(selected);
    }

    private void ReviewClicked(object sender, RoutedEventArgs e)
    {
        if (_historyBusy || !_noteSaveTask.IsCompleted || _scanLocked || _archiveOperationLocked || !SaveReviewButton.IsEnabled) return;
        string? outcome = (ReviewOutcomeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(outcome))
        {
            ErrorTextBlock.Text = "Choose a review outcome first.";
            ErrorTextBlock.Visibility = Visibility.Visible;
            RecordAction("review-finding", "blocked", "No review outcome was selected");
            ReviewOutcomeComboBox.Focus();
            return;
        }
        string? key = _draftKey;
        if (!ConfirmBatch($"Record “{outcome}”", WorkQueueDataGrid.SelectedItems.Count) || key != _draftKey || _scanLocked || _archiveOperationLocked) return;
        Execute("review-finding", () =>
        {
            SaveSelectedReviewsAndReload(outcome, ReviewRationaleTextBox.Text);
        });
    }

    private void ReopenClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _historyBusy || !_noteSaveTask.IsCompleted || !ReopenButton.IsEnabled) return;
        string? key = _draftKey;
        if (key is null || _reviewDrafts.ContainsKey(key)) return;
        int reviewed = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().Count(IsReviewed);
        if (reviewed == 0 || !ConfirmBatch("Reopen saved reviews", reviewed) || key != _draftKey || _scanLocked || _archiveOperationLocked) return;
        Execute("reopen-finding", () =>
        {
            ReopenSelectedReviewsAndReload();
        });
    }

    private int SaveSelectedReviewsAndReload(string outcome, string notes)
    {
        ConflictWorkItem[] selected = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
        EvidenceDecisionBatchResult result = SaveSelectedReviews(outcome, notes);
        if (_draftKey is not null) _reviewDrafts.Remove(_draftKey);
        ReloadQueue(selected[0]);
        RefreshOverview();
        WorkspaceStatusTextBlock.Text = result.ChangedCount == 1 ? $"Saved review for {selected[0].Target}" : $"Saved review for {result.ChangedCount:N0} cases";
        return result.ChangedCount;
    }

    private int ReopenSelectedReviewsAndReload()
    {
        ConflictWorkItem[] reopenable = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().Where(IsReviewed).ToArray();
        if (reopenable.Length == 0) throw new InvalidOperationException("None of the selected cases has a saved review.");
        EvidenceDecisionBatchResult result = ReopenSelectedReviews(reopenable);
        if (_draftKey is not null) _reviewDrafts.Remove(_draftKey);
        ReloadQueue(reopenable[0]);
        RefreshOverview();
        WorkspaceStatusTextBlock.Text = result.ChangedCount == 1 ? $"Reopened {reopenable[0].Target}" : $"Reopened {result.ChangedCount:N0} cases";
        return result.ChangedCount;
    }

    private EvidenceDecisionBatchResult SaveSelectedReviews(string outcome, string notes)
    {
        ConflictWorkItem[] selected = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
        if (_receipt is null || selected.Length == 0) throw new InvalidOperationException("Select at least one finding first.");
        if (_receipt.InstallationId is null) throw new InvalidOperationException("The scan has no installation identity.");
        string rationale = CodeCaseWorkspace.ReviewRationale(outcome, notes);
        EvidenceDecisionBatchResult result = new EvidenceDecisionStore(_decisionDirectory).ReviewMany(_receipt.InstallationId, _receipt.ProfileName, selected, rationale, DateTimeOffset.UtcNow);
        _decisions = result.Decisions;
        return result;
    }

    private EvidenceDecisionBatchResult ReopenSelectedReviews(ConflictWorkItem[] selected)
    {
        if (_receipt is null || selected.Length == 0) throw new InvalidOperationException("Select at least one reviewed finding first.");
        if (_receipt.InstallationId is null) throw new InvalidOperationException("The scan has no installation identity.");
        EvidenceDecisionBatchResult result = new EvidenceDecisionStore(_decisionDirectory).ReopenMany(_receipt.InstallationId, _receipt.ProfileName, selected);
        _decisions = result.Decisions;
        return result;
    }

    private static bool IsReviewed(ConflictWorkItem item) => item.ReviewRationale is not null || item.Classification == EvidenceClassification.Intentional;

    private async void UndoArchiveOrderClicked(object sender, RoutedEventArgs e) => await RunArchiveChangeAsync(true);

    private void PreviewMo2PriorityClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh || _receipt?.EditableArchiveOrderEvidence?.Mo2Priority is null) return;
        if (_workspace.CanReset && MessageBox.Show(this, "Replace the current preview with MO2 priority? No files will be written.", "Replace preview", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Execute("preview-mo2-priority", () =>
        {
            string[] selected = _selectedArchiveNames;
            string[] before = _workspace.ProposedOrder.ToArray();
            try
            {
                _workspace.SetMo2PriorityOrder();
                _workspace.PreviewOrder();
            }
            catch
            {
                _workspace.SetProposedOrder(before);
                throw;
            }
            if (_workspace.CanReset || _workspace.CanApply) RefreshArchiveConflictPreview();
            else RestoreScannedArchiveConflictPresentation();
            RefreshArchiveRail();
            ApplyArchiveTreeFilter();
            SelectArchivesInLoadOrder(selected);
            SetOverviewSelection(selected);
            ShowProposalStatus();
        });
    }

    private void ResetArchiveOrderClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh) return;
        Execute("archive-order-reset", () =>
        {
            string[] selected = _selectedArchiveNames;
            _workspace.ResetProposedOrder();
            _previewingArchiveOrder = false;
            _archivePreviewUnavailable = false;
            if (_receipt is not null)
            {
                if (_workspace.CanApply) RefreshArchiveConflictPreview();
                else
                {
                    _archiveTree.Load(_receipt.ArchiveSummaries ?? []);
                    PresentArchiveOrderEvidence(_receipt.ArchiveOrderEvidence ?? new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, null, null, "Archive order evidence is unavailable."));
                }
            }
            RefreshArchiveRail();
            ApplyArchiveTreeFilter();
            SelectArchivesInLoadOrder(selected);
            SetOverviewSelection(selected);
            WorkspaceStatusTextBlock.Text = "Restored the scanned archive order in the preview.";
            WinnerChangesPanel.Visibility = Visibility.Collapsed;
            UpdateShell();
        });
    }

    private void FocusArchiveLoadOrderClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh) return;
        Execute("archive-order-guidance", () =>
        {
            ProfileScanReceipt? receipt = _receipt;
            if (receipt?.ArchiveOrderEvidence is not { } evidence) return;
            if (ArchiveOrderGuidance.OpensPreparedOrder(evidence))
            {
                _workspace.PreviewOrder();
                if (_workspace.HasPendingOrder)
                {
                    RefreshArchiveConflictPreview();
                    RefreshArchiveRail();
                }
                ShowProposalStatus();
                if (_workspace.CanApply)
                {
                    ApplyArchiveOrderButton.BringIntoView();
                    ApplyArchiveOrderButton.Focus();
                }
                return;
            }
            if (evidence.IncompleteArchiveLane != ArchiveOrderProblemLane.None)
            {
                NavigateTo(SupportTab);
                UpdateSupportSurface();
                Dispatcher.BeginInvoke(DiagnosticsTextBox.Focus, DispatcherPriority.Input);
                return;
            }
            string instruction = ArchiveOrderGuidance.Instruction(evidence, receipt.ManagerKind);
            ArchiveOrderEvidenceTextBlock.Text = instruction;
            ArchiveOrderEvidenceTextBlock.Visibility = Visibility.Visible;
            WorkspaceStatusTextBlock.Text = instruction;
            if (_orderProblemLane == ArchiveOrderProblemLane.Legacy)
            {
                ArchiveOrderListBox.Focus();
                if (ArchiveOrderListBox.Items.Count > 0 && ArchiveOrderListBox.SelectedIndex < 0) ArchiveOrderListBox.SelectedIndex = 0;
            }
        });
    }

    private void FindUnlistedArchivesClicked(object sender, RoutedEventArgs e)
    {
        if (RejectArchiveMutationWhileBusy("find-new-archives")) return;
        string[] names = _receipt?.ArchiveOrderEvidence?.UnlistedArchives ?? [];
        if (names.Length == 0) return;
        SelectArchivesInLoadOrder(names);
        SetOverviewSelection(names);
        ArchiveOrderListBox.Focus();
        WorkspaceStatusTextBlock.Text = $"Selected {names.Length} archive{(names.Length == 1 ? string.Empty : "s")} not in the saved order. Drag to choose positions, then review before applying. Nothing has been saved.";
    }

    private void ArchiveSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateArchiveMatches();
        if (_restoringArchiveFind || ArchiveFindControls.Visibility != Visibility.Visible) return;
        if (_archiveMatches.Length == 0)
        {
            ArchiveOrderListBox.UnselectAll();
            return;
        }
        string query = ArchiveSearchTextBox.Text.Trim();
        SelectArchiveMatch(_archiveMatches.FirstOrDefault(row => row.ArchiveName.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? _archiveMatches.FirstOrDefault(row => row.Provider.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? _archiveMatches[0]);
    }

    private void ResetArchiveFind()
    {
        ArchiveSearchTextBox.Clear();
        ArchiveDestination.Clear();
        _selectedArchiveNames = [];
        _selectedArchiveNode = null;
    }

    private void RestoreArchiveFind(string text)
    {
        _restoringArchiveFind = true;
        try { ArchiveSearchTextBox.Text = text; }
        finally { _restoringArchiveFind = false; }
    }

    private void UpdateArchiveMatches()
    {
        string query = ArchiveSearchTextBox.Text.Trim();
        _archiveMatches = query.Length == 0 ? [] : _archiveRailItems.Where(row => row.Matches(query)).ToArray();
        ArchiveFindControls.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateArchiveMatchCount();
    }

    private int SelectedMatchIndex() => ArchiveOrderListBox.SelectedItems.Count == 1 && ArchiveOrderListBox.SelectedItem is ArchiveRailItem selected
        ? Array.IndexOf(_archiveMatches, selected) : -1;

    private void UpdateArchiveMatchCount()
    {
        if (ArchiveFindControls.Visibility != Visibility.Visible) return;
        int index = SelectedMatchIndex();
        int count = _archiveMatches.Length;
        ArchiveMatchCount.Text = count == 0 ? "No match" : index >= 0 ? $"{index + 1}/{count}" : $"{count} found";
        NextArchiveMatch.IsEnabled = PreviousArchiveMatch.IsEnabled = count > 1 || count == 1 && index < 0;
    }

    private void SelectArchiveMatch(ArchiveRailItem match)
    {
        if (ArchiveOrderListBox.SelectedItems.Count > 1) ArchiveOrderListBox.UnselectAll();
        ArchiveOrderListBox.SelectedItem = match;
        ArchiveOrderListBox.ScrollIntoView(match);
    }

    private void StepArchiveMatch(object sender, RoutedEventArgs e) => StepArchiveMatch(sender == PreviousArchiveMatch);

    private void StepArchiveMatch(bool backwards)
    {
        int count = _archiveMatches.Length;
        if (count == 0) return;
        int index = SelectedMatchIndex();
        if (index < 0 && backwards) index = 0;
        SelectArchiveMatch(_archiveMatches[(index + (backwards ? -1 : 1) + count) % count]);
    }

    private void ArchiveFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) StepArchiveMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else if (e.Key == Key.Escape) ArchiveSearchTextBox.Clear();
        else return;
        e.Handled = true;
    }

    private void ClearArchiveFindClicked(object sender, RoutedEventArgs e)
    {
        ArchiveSearchTextBox.Clear();
        ArchiveSearchTextBox.Focus();
    }

    private void ArchiveTreeFilterChanged(object sender, EventArgs e)
    {
        if (_restoringView) return;
        _archiveFilterTimer.Stop();
        _archiveFilterTimer.Start();
        ScheduleViewSave();
    }

    private void ClearArchiveFiltersClicked(object sender, RoutedEventArgs e)
    {
        ArchiveModFilterTextBox.Text = string.Empty;
        ArchiveFileFilterTextBox.Text = string.Empty;
        ShowNonConflictingFilesCheckBox.IsChecked = false;
        OnlyConflictingArchivesCheckBox.IsChecked = false;
        _archiveFilterTimer.Stop();
        ApplyArchiveTreeFilter();
    }

    private void ArchiveConflictTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_selectedArchiveNames.Length > 1 && (_syncingArchiveSelection || e.NewValue is not ArchiveConflictNode))
        {
            PresentMultipleArchives(_selectedArchiveNames);
            return;
        }
        SetSelectionAction(null);
        switch (e.NewValue)
        {
            case ArchiveConflictNode archive:
                if (!_syncingArchiveSelection)
                {
                    SelectArchiveInLoadOrder(archive.ArchiveName);
                    SetOverviewSelection(archive.ArchiveName);
                }
                PresentArchiveSelection(archive);
                break;
            case ArchiveConflictGroupNode group:
                ArchiveSelectedTitleTextBlock.Text = group.Header;
                ArchiveSelectedMeaningTextBlock.Text = group.Tone switch
                {
                    ArchiveTreeTone.Winning when group.Children.Any(file => file.Outcome.Disposition == ArchiveResourceDisposition.WinningAndLosing) => "These copies override lower archives. A higher archive still wins some of these files. Select a file to see all suppliers.",
                    ArchiveTreeTone.Winning => "This archive supplies these files in the order shown.",
                    ArchiveTreeTone.Losing => "A higher archive supplies these files instead.",
                    ArchiveTreeTone.Same => "These files have exactly the same content as the winning copies.",
                    ArchiveTreeTone.Unknown => "Check the archive warning before deciding which copy should take priority.",
                    _ => "Only this archive contains these files."
                };
                ArchiveSelectedTechnicalTextBlock.Text = string.Empty;
                break;
            case ArchiveResourceNode resource:
                if (IsRecordedFile(resource.Outcome)) SetSelectionAction("All suppliers", hash: resource.Outcome.ResourceHash);
                ArchiveSelectedTitleTextBlock.Text = resource.Path;
                ArchiveSelectedMeaningTextBlock.Text = _previewingArchiveOrder
                    ? $"Preview only · {resource.ProviderContext}"
                    : resource.PlainMeaning + " " + resource.ProviderContext;
                ArchiveSelectedTechnicalTextBlock.Text = resource.TechnicalEvidence;
                break;
        }
    }

    private void ArchiveOrderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingArchiveSelection) return;
        UpdateArchiveSelectionControls();
        string[] selected = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().Select(value => value.ArchiveName).ToArray();
        SetOverviewSelection(selected);
        if (selected.Length == 1) SelectArchiveInConflictTree(selected[0]);
        else if (selected.Length == 0) ShowArchiveWithoutResults(null);
    }

    private void SelectArchiveInLoadOrder(string archiveName)
        => SelectArchivesInLoadOrder([archiveName]);

    private void SelectArchivesInLoadOrder(string[] archiveNames)
    {
        bool previous = _syncingArchiveSelection;
        _syncingArchiveSelection = true;
        try
        {
            var selection = ArchiveOrderListBox.SelectedItems;
            if (selection.Count != archiveNames.Length || !selection.Cast<ArchiveRailItem>().Select(item => item.ArchiveName).SequenceEqual(archiveNames, StringComparer.OrdinalIgnoreCase))
            {
                selection.Clear();
                if (archiveNames.Length == 1)
                {
                    ArchiveRailItem? item = _archiveRailItems.FirstOrDefault(row => row.ArchiveName.Equals(archiveNames[0], StringComparison.OrdinalIgnoreCase));
                    if (item is not null) selection.Add(item);
                }
                else if (archiveNames.Length > 1)
                {
                    var byName = _archiveRailItems.ToDictionary(row => row.ArchiveName, StringComparer.OrdinalIgnoreCase);
                    foreach (string name in archiveNames)
                        if (byName.TryGetValue(name, out var row)) selection.Add(row);
                }
            }
            if (selection.Count > 0) ArchiveOrderListBox.ScrollIntoView(selection[0]);
        }
        finally
        {
            _syncingArchiveSelection = previous;
            UpdateArchiveSelectionControls();
        }
    }

    private void SelectArchiveInConflictTree(string archiveName)
    {
        bool previous = _syncingArchiveSelection;
        _syncingArchiveSelection = true;
        try
        {
            ArchiveConflictNode? archive = _archiveTree.Find(archiveName);
            if (archive is null)
            {
                ShowArchiveWithoutResults(archiveName);
                return;
            }
            SelectVisibleArchive(archive, false);
        }
        finally { _syncingArchiveSelection = previous; }
    }

    private void ShowArchiveWithoutResults(string? name)
    {
        if (_selectedArchiveNode is not null && ArchiveConflictTreeView.ItemContainerGenerator.ContainerFromItem(_selectedArchiveNode) is TreeViewItem item)
            item.IsSelected = false;
        _selectedArchiveNode = null;
        OpenSelectedArchiveButton.IsEnabled = false;
        SetSelectionAction(null);
        ArchiveSelectedTechnicalTextBlock.Text = string.Empty;
        if (_selectedArchiveNames.Length > 1) PresentMultipleArchives(_selectedArchiveNames);
        else if (name is null) PresentArchiveStart();
        else
        {
            ArchiveSelectedTitleTextBlock.Text = name;
            ArchiveSelectedMeaningTextBlock.Text = Competition.HasFiles(name)
                ? "Your filters hide shared files. Compare mods to see all overlaps without clearing your filters."
                : _receipt?.ArchiveFailures.Length > 0 || _receipt?.ArchiveOrderEvidence?.Kind == ArchiveOrderEvidenceKind.Unresolved
                    ? "No overlap shown. Check scan coverage before deciding whether to move this archive."
                    : "No shared files were found for this archive. Turn on Show non-conflicting files to see its other files.";
        }
    }

    private void SetOverviewSelection(string? archiveName) => SetOverviewSelection(archiveName is null ? [] : [archiveName]);

    private void SetOverviewSelection(IReadOnlyList<string> archiveNames)
    {
        string[] selected = archiveNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _selectedArchiveNames = selected;
        CompareArchives.Visibility = selected.Length > 0 && selected.Any(Competition.HasFiles) ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Length > 1) PresentMultipleArchives(selected);
        LoadOrderOverviewBar.SelectedArchives = selected;
        ConflictOverviewBar.SelectedArchives = selected;
        RefreshRelationshipOverviews(selected);
    }

    private void SelectVisibleArchive(ArchiveConflictNode archive, bool focus)
    {
        ArchiveConflictTreeView.UpdateLayout();
        int index = ArchiveConflictTreeView.Items.IndexOf(archive);
        if (index < 0) return;
        ItemContainerGenerator generator = ArchiveConflictTreeView.ItemContainerGenerator;
        if (generator.ContainerFromIndex(index) is null && FindDescendant<VirtualizingStackPanel>(ArchiveConflictTreeView) is { } panel)
        {
            panel.BringIndexIntoViewPublic(index);
            ArchiveConflictTreeView.UpdateLayout();
        }
        if (generator.ContainerFromIndex(index) is not TreeViewItem item || !ReferenceEquals(item.DataContext, archive)) return;
        if (item.IsSelected && _selectedArchiveNames.Length == 1) PresentArchiveSelection(archive);
        else item.IsSelected = true;
        item.BringIntoView();
        if (focus) item.Focus();
    }

    private void ArchiveConflictTreeDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (ArchiveConflictTreeView.SelectedItem is ArchiveResourceNode resource)
        {
            Execute("copy-resource-path", () =>
            {
                Clipboard.SetText(resource.Path);
                FooterStatusTextBlock.Text = "Copied resource path";
            });
        }
    }

    private void OpenSelectedArchiveClicked(object sender, RoutedEventArgs e)
    {
        Execute("open-archive", () =>
        {
            if (_selectedArchiveNode?.PhysicalPath is not string path || !File.Exists(path)) throw new FileNotFoundException("The selected archive is not available in the current deployment view.");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        });
    }

    private void CopyActionClicked(object sender, RoutedEventArgs e)
    {
        Execute("copy-next-step", () =>
        {
            ConflictWorkItem[] selected = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
            if (selected.Length == 0) throw new InvalidOperationException("Select at least one code case first.");
            Clipboard.SetText(SelectedActionTextBlock.Text);
            FooterStatusTextBlock.Text = selected.Length == 1 ? "Copied the next step" : $"Copied the review instructions for {selected.Length:N0} items";
        });
    }

    private void SelectedFileChanged(object sender, SelectionChangedEventArgs e)
    {
        SourceFileLocation? file = SelectedFileComboBox.SelectedItem as SourceFileLocation;
        SelectedFilePathTextBox.Text = file?.PhysicalPath ?? "Scan the profile again to locate this file.";
        OpenSourceFileButton.IsEnabled = file?.PhysicalPath is not null;
        ShowSourceFileButton.IsEnabled = file?.PhysicalPath is not null;
        CopySourcePathButton.IsEnabled = file?.PhysicalPath is not null;
    }

    private void OpenSourceFileClicked(object sender, RoutedEventArgs e)
    {
        Execute("open-source-file", () =>
        {
            SourceFileLocation file = SelectedFileComboBox.SelectedItem as SourceFileLocation ?? throw new InvalidOperationException("Select a file first.");
            SourceFileActions.OpenEditor(file);
        });
    }

    private void ShowSourceFileClicked(object sender, RoutedEventArgs e)
    {
        Execute("show-source-file", () =>
        {
            SourceFileLocation file = SelectedFileComboBox.SelectedItem as SourceFileLocation ?? throw new InvalidOperationException("Select a file first.");
            SourceFileActions.ShowInFolder(file);
        });
    }

    private void CopySourcePathClicked(object sender, RoutedEventArgs e)
    {
        Execute("copy-source-path", () =>
        {
            if (SelectedFileComboBox.SelectedItem is not SourceFileLocation { PhysicalPath: string path }) throw new InvalidOperationException("Select a file with a recorded location first.");
            Clipboard.SetText(path);
            FooterStatusTextBlock.Text = "Copied file location";
        });
    }

    private void ViewCodeClicked(object sender, RoutedEventArgs e)
    {
        Execute("view-code", () =>
        {
            if (WorkQueueDataGrid.SelectedItems.Count != 1 || WorkQueueDataGrid.SelectedItem is not ConflictWorkItem item) throw new InvalidOperationException("Select one finding to compare its source code.");
            CodeFindingWitness[] comparisons = item.Comparisons;
            if (comparisons.Length == 0) throw new InvalidOperationException("The exact supporting operations are unavailable for this finding. Run a fresh scan or open its files.");
            _codeComparisonWindow?.Close();
            CodeComparisonWindow window = new(this, item, comparisons, _receipt?.CodeEvidence, _receipt?.TweakReferences, new SourceEditorPreferenceStore(_applicationDataDirectory));
            _codeComparisonWindow = window;
            window.Closed += (_, _) => { if (ReferenceEquals(_codeComparisonWindow, window)) _codeComparisonWindow = null; };
            window.Show();
        });
    }

    private void OpenCodeProviderClicked(object sender, RoutedEventArgs e)
    {
        Execute("open-code-provider", () =>
        {
            if (SelectedProviderComboBox.SelectedItem is not string provider) throw new InvalidOperationException("Select a mod first.");
            string directory = _receipt?.SourceProviders.FirstOrDefault(value => string.Equals(value.Name, provider, StringComparison.OrdinalIgnoreCase))?.RootPath
                ?? throw new DirectoryNotFoundException($"The scanned provider folder could not be found: {provider}");
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"The active provider folder could not be found: {provider}");
            Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
        });
    }

    private void ShowTechnicalEvidenceClicked(object sender, RoutedEventArgs e)
    {
        Execute("show-technical-evidence", () =>
        {
            if (WorkQueueDataGrid.SelectedItem is not ConflictWorkItem) throw new InvalidOperationException("Select a code case first.");
            ShowTechnicalEvidence();
        });
    }

    private void ShowTechnicalEvidence()
    {
        TechnicalEvidenceExpander.IsExpanded = true;
        TechnicalEvidenceExpander.UpdateLayout();
        TechnicalEvidenceExpander.BringIntoView();
    }

    private void CopyEvidenceClicked(object sender, RoutedEventArgs e)
    {
        Execute("copy-technical-evidence", () =>
        {
            if (string.IsNullOrWhiteSpace(ExpertEvidenceTextBox.Text)) throw new InvalidOperationException("Select a code case first.");
            Clipboard.SetText(ExpertEvidenceTextBox.Text);
            FooterStatusTextBlock.Text = "Copied technical details";
        });
    }

    private void CopyDiagnosticReportClicked(object sender, RoutedEventArgs e)
    {
        string report = CurrentSupportReport();
        Execute("copy-diagnostic-report", () =>
        {
            Clipboard.SetText(report);
            FooterStatusTextBlock.Text = "Copied support report";
        });
    }

    private void SaveDiagnosticReportClicked(object sender, RoutedEventArgs e)
    {
        SaveFileDialog picker = new() { Title = "Save support report", FileName = $"support-report-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt", Filter = "Text report|*.txt" };
        if (picker.ShowDialog(this) != true) return;
        WriteSupportReport(picker.FileName);
    }

    private void WriteSupportReport(string path)
    {
        string report = CurrentSupportReport();
        Execute("save-diagnostic-report", () =>
        {
            File.WriteAllText(path, report);
            WorkspaceStatusTextBlock.Text = $"Support report saved to {path}";
            FooterStatusTextBlock.Text = "Support report saved";
        });
    }

    private void OpenDiagnosticsFolderClicked(object sender, RoutedEventArgs e)
    {
        Execute("open-diagnostics-folder", () =>
        {
            Directory.CreateDirectory(_diagnostics.DirectoryPath);
            using var explorer = Process.Start(new ProcessStartInfo(Path.GetFullPath(_diagnostics.DirectoryPath)) { UseShellExecute = true });
        });
    }

    private Task _exportTask = Task.CompletedTask;

    private void ExportClicked(object sender, RoutedEventArgs e)
    {
        if (_historyBusy || !_noteSaveTask.IsCompleted || _scanLocked || _archiveOperationLocked || !_exportTask.IsCompleted || _receipt is not { } scan) return;
        OpenFolderDialog picker = new() { Title = "Choose where to create the support bundle" };
        if (picker.ShowDialog(this) != true || !ReferenceEquals(scan, _receipt)) return;
        string directory = Path.Combine(picker.FolderName, $"Conflict Studio {DateTime.Now:yyyy-MM-dd HHmmss-fff}");
        _exportTask = SaveBundleAsync(scan, directory, IncludeReviewText.IsChecked == true);
    }

    internal static SupportCapsule BuildShareableBundle(ProfileScanReceipt scan, EvidenceDecision[] decisions, EvidenceNote[] notes, bool includeText)
        => SupportCapsuleBuilder.Build(scan, includeText ? decisions : decisions.Select(decision => decision with { Rationale = "Review text withheld" }).ToArray(), includeText ? notes : []);

    private async Task SaveBundleAsync(ProfileScanReceipt scan, string directory, bool includeText)
    {
        EvidenceDecision[] decisions = _decisions;
        EvidenceNote[] notes = _notes;
        ExportButton.IsEnabled = false;
        IncludeReviewText.IsChecked = false;
        WorkspaceStatusTextBlock.Text = "Writing the support bundle…";
        try
        {
            await Task.Run(() =>
            {
                if (Directory.Exists(directory)) throw new IOException("The export folder already exists. Choose another location.");
                SupportCapsuleWriter.Write(directory, BuildShareableBundle(scan, decisions, notes, includeText));
            });
            if (ReferenceEquals(scan, _receipt))
            {
                WorkspaceStatusTextBlock.Text = $"Support bundle exported to {directory}";
                FooterStatusTextBlock.Text = "Support bundle exported";
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(scan, _receipt)) ShowError("support-export", ex);
            else _diagnostics.TryWrite("support-export", ex);
        }
        finally { ExportButton.IsEnabled = !_historyBusy && _receipt is not null && !_scanLocked && _noteSaveTask.IsCompleted; }
    }

    private async Task LoadReceipt(ProfileScanReceipt receipt, string managerRoot, object profile, bool preserveArchiveUndo = false)
    {
        bool restoreView = _receipt is null || _receipt.InstallationId != receipt.InstallationId || _receipt.ProfileName != receipt.ProfileName || _receipt.ManagerKind != receipt.ManagerKind;
        ProfileViewState? view = null;
        if (restoreView && receipt.InstallationId is { } installation)
        {
            CancellationToken token = _scanCancellation?.Token ?? CancellationToken.None;
            await _viewSaveTask.WaitAsync(token);
            view = await Task.Run(() => _viewStateStore.Load(receipt.ManagerKind, installation, receipt.ProfileName), token);
            token.ThrowIfCancellationRequested();
            if (_investigationClosed) return;
        }
        if (!restoreView) IncludeRecoveryAction();
        ArchiveView? archives = restoreView ? null : CaptureArchiveView();
        SaveCurrentView();
        _restoringView = true;
        try { LoadReceiptContents(receipt, managerRoot, profile, preserveArchiveUndo, restoreView); }
        finally { _restoringView = false; }
        IncludeReviewText.IsChecked = false;
        if (view is not null) ApplyProfileView(view);
        BeginInvestigation(receipt);
        ResetSearch();
        if (restoreView) _back.Clear();
        else if (archives is not null) RestoreArchiveView(archives);
        RefreshOverview();
        UpdateShell();
    }

    private void LoadReceiptContents(ProfileScanReceipt receipt, string managerRoot, object profile, bool preserveArchiveUndo, bool profileChanged)
    {
        _codeComparisonWindow?.Close();
        EvidenceDecisionStore decisionStore = new(_decisionDirectory);
        EvidenceDecision[] decisions = decisionStore.Load();
        if (decisionStore.LastRecoveryPath is not null) RecordAction("evidence-decisions", "recovered", $"Preserved unreadable review data as {Path.GetFileName(decisionStore.LastRecoveryPath)} and started with an empty review set");
        ConflictWorkItem[] workItems = ConflictWorkQueueBuilder.Build(receipt, decisions, _notes);
        if (receipt.EditableArchiveInventory is null || receipt.EditableArchiveOrder is null) throw new InvalidDataException("The scan receipt has no editable legacy archive snapshot.");
        Mo2ArchiveWriteTarget target;
        Func<Mo2ArchiveProfile> refresh;
        string profileSource;
        string workspaceRoot;
        string installationRoot = managerRoot;
        if (profile is VortexProfileOption vortex)
        {
            VortexManagerContext context = VortexManagerContextStore.Read(vortex.ContextPath);
            RequireVortexIdentity(receipt, context);
            installationRoot = context.GameRoot;
            target = VortexArchiveWriteTargetResolver.Resolve(vortex.ContextPath, context);
            if (!receipt.DeploymentFresh) target = target with { WriteBlockedReason = receipt.EditableArchiveOrderEvidence?.Message ?? "Refresh the Vortex profile before applying an archive order." };
            refresh = () =>
            {
                VortexManagerContext current = VortexManagerContextStore.Read(vortex.ContextPath);
                bool reliable = current.DeploymentFresh;
                return VortexArchiveProfileScanner.Scan(reliable ? current : current with { DeploymentFresh = false, Providers = [], DeployedWinners = [] });
            };
            profileSource = vortex.ContextPath;
            workspaceRoot = context.StagingRoot;
        }
        else if (profile is Mo2Profile mo2)
        {
            target = Mo2ArchiveWriteTargetResolver.Resolve(managerRoot, receipt.EditableArchiveOrderEvidence);
            refresh = () => Mo2ArchiveProfileScanner.ScanInstance(managerRoot, mo2.ModlistPath, null, true);
            profileSource = mo2.ModlistPath;
            workspaceRoot = managerRoot;
        }
        else if (profile is ManualProfileOption manual)
        {
            string orderPath = Path.Combine(manual.GameRoot, "archive", "pc", "mod", "modlist.txt");
            target = new Mo2ArchiveWriteTarget(orderPath, "Game directory", ModManagerKind.Manual, GameRoot: manual.GameRoot, CrossManagerContextPath: DefaultVortexContextPath);
            refresh = () => ManualArchiveProfileScanner.Scan(manual.GameRoot);
            profileSource = orderPath;
            workspaceRoot = manual.GameRoot;
        }
        else throw new InvalidOperationException("The selected manager profile is unsupported.");
        if (receipt.EditableArchiveOrderEvidence is { Kind: ArchiveOrderEvidenceKind.Unresolved } unresolvedOrder && !unresolvedOrder.IsRepairableLegacyOrder)
        {
            target = target with { WriteBlockedReason = unresolvedOrder.Message };
        }
        Mo2ArchiveProfile editableArchives = new(receipt.ProfileName, profileSource, receipt.EditableArchiveInventory, receipt.EditableArchiveOrder, receipt.EditableArchiveOrderEvidence);
        _workspace.LoadProfile(editableArchives, target, workspaceRoot, refresh, receipt.InstallationId, preserveArchiveUndo);
        if (profileChanged) ResetArchiveFind();
        _workspace.SetResourceProviders(receipt.InstallationId, receipt.ProfileName, receipt.ResourceConflicts.SelectMany(value => value.Providers).ToArray());
        _workspace.SetUnreadableArchives(receipt.ArchiveFailures.Select(value => value.ArchiveName).ToArray());
        CloseInspector();
        _receipt = receipt;
        _indexedConflicts = null;
        _competition = null;
        if (profile is Mo2Profile selected && !Equals(_committedProfile, selected))
            _committedChoices = ProfileComboBox.Items.OfType<Mo2Profile>().ToArray();
        else if (profile is not Mo2Profile) _committedChoices = [];
        _committedProfile = profile;
        _committedSelection = new(receipt.ManagerKind, installationRoot, receipt.ProfileName, receipt.ManagerContextPath, null);
        DiscardReviewDrafts();
        ClearMo2Priority();
        if (profile is Mo2Profile && receipt.EditableArchiveOrderEvidence is { Mo2Priority: { } priority } order)
        {
            Mo2PriorityPanel.Visibility = Visibility.Visible;
            string source = order.SourcePath ?? (order.Kind == ArchiveOrderEvidenceKind.FilenameFallback ? "filename order" : "unresolved");
            string scope = target.Provider == "Profile archive order" ? "this profile" : "may affect other profiles";
            string destination = target.WriteBlockedReason ?? $"Apply writes to {target.ModlistPath} ({scope}).";
            string launch = priority.LaunchOrder is null ? "" : " MO2 prepares the list at launch. Check the expected groups below.";
            Mo2OrderSource.Text = $"Legacy archive order on disk · {source}.{launch} {destination}";
            Mo2ProviderList.ItemsSource = priority.LaunchOrder is null ? priority.Providers : priority.Providers.Concat(priority.LaunchOrder.Split('\n')).ToArray();
            Mo2PriorityExpander.Header = $"MO2 priority · highest first · {receipt.ActiveProviders.Length:N0} active mods";
            if (_workspace.SaveRestriction is null && priority.ProposedOrder.Length > 1 && priority.ProposedOrder.Length == receipt.EditableArchiveOrder.Length)
                Mo2PriorityButton.Visibility = Visibility.Visible;
        }
        _sourceFileLocations = new SourceFileLocations(receipt);
        _decisions = decisions;
        _workItems = workItems;
        _archiveRelationshipResources = receipt.ResourceConflicts.SelectMany(value => value.Providers).ToArray();
        _archivePreviewResources = ArchiveConflictPreview.RehydrateResources(receipt.ArchiveSummaries ?? []);
        _previewingArchiveOrder = false;
        _archivePreviewUnavailable = false;
        RefreshArchiveRail();
        _archiveTree.Load(receipt.ArchiveSummaries ?? []);
        ApplyArchiveTreeFilter();
        SetArchiveOverviewEntries(receipt);
        ArchiveOrderEvidence evidence = receipt.ArchiveOrderEvidence ?? new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, null, null, "Archive order evidence is unavailable.");
        PresentArchiveOrderEvidence(evidence);
        if (evidence.IsRepairableLegacyOrder && receipt.ArchiveFailures.Length == 0)
        {
            _workspace.PreviewOrder();
            RefreshArchiveConflictPreview();
        }
        ArchiveConflictCountTextBlock.Text = _archiveTree.ResultSummary + " Non-conflicting files are hidden by default.";
        ConflictWorkItem[] codeItems = CodeWorkItems();
        UpdateCodeCaseCounts(codeItems);
        string? previousProvider = QueueProviderComboBox.SelectedItem as string;
        string? previousOtherProvider = QueueOtherProviderComboBox.SelectedItem as string;
        string[] providers = CodeCaseWorkspace.Providers(codeItems);
        QueueProviderComboBox.ItemsSource = providers;
        QueueProviderComboBox.SelectedItem = providers.Contains(previousProvider, StringComparer.Ordinal) ? previousProvider : "All mods";
        QueueOtherProviderComboBox.ItemsSource = QueueProviderComboBox.ItemsSource;
        QueueOtherProviderComboBox.SelectedItem = providers.Contains(previousOtherProvider, StringComparer.Ordinal) ? previousOtherProvider : "All mods";
        ApplyQueueFilter();
        ExportButton.IsEnabled = true;
        ScanProfileButton.Content = "Refresh";
        WorkspaceStatusTextBlock.Text = string.Empty;
        FooterStatusTextBlock.Text = receipt.Metrics is null ? "Scan complete" : $"Scan complete in {receipt.Metrics.TotalElapsedMilliseconds:N0} ms";
        if (receipt.Metrics?.RefreshedArchiveFingerprints > 0) FooterStatusTextBlock.Text += " · archive fingerprint cache refreshed";
        if (receipt.Metrics is { PackedCacheHits: > 0, CodeCacheHits: > 0 }) FooterStatusTextBlock.Text += " · unchanged analysis reused";
        UpdateSupportSurface();
        HistoricalDiagnosticsTextBox.Text = _diagnostics.ReadRecent();
    }

    private void PresentArchiveOrderEvidence(ArchiveOrderEvidence evidence)
    {
        ArchiveOrderEvidenceTextBlock.Text = ArchiveOrderGuidance.Summary(evidence, _receipt?.ManagerKind ?? _managerKind);
        ArchiveOrderDetailsTextBlock.Text = evidence.Message;
        ArchiveOrderDetailsExpander.IsExpanded = false;
        ArchiveOrderDetailsExpander.Visibility = string.IsNullOrWhiteSpace(evidence.Message) ? Visibility.Collapsed : Visibility.Visible;
        bool repairDraft = evidence.IsRepairableLegacyOrder;
        bool orderBlocked = evidence.Kind == ArchiveOrderEvidenceKind.Unresolved && !repairDraft;
        bool maintenance = evidence.IgnoredEntries.Length > 0 && !evidence.PreserveInactiveArchives || evidence.UnlistedArchives.Length > 0;
        _orderProblemLane = orderBlocked || repairDraft ? evidence.ProblemLane : ArchiveOrderProblemLane.None;
        ArchiveOrderEvidenceTitleTextBlock.Text = repairDraft ? "Archive-order repair draft ready" : orderBlocked ? ArchiveOrderGuidance.BlockedTitle(evidence) : maintenance ? ArchiveOrderGuidance.MaintenanceTitle(evidence) : $"Order verified · {evidence.Provider ?? "filename order"}";
        if (_receipt?.EditableArchiveOrderEvidence is { } legacy)
            PresentLegacySource(legacy, !orderBlocked && !repairDraft, maintenance);
        ArchiveOrderActionButton.Content = ArchiveOrderGuidance.ActionLabel(evidence);
        ArchiveOrderEvidenceTextBlock.Visibility = orderBlocked || repairDraft || maintenance || _receipt?.EditableArchiveOrderEvidence is not null ? Visibility.Visible : Visibility.Collapsed;
        ArchiveOrderActionButton.Visibility = orderBlocked || repairDraft || maintenance ? Visibility.Visible : Visibility.Collapsed;
        FindUnlistedArchivesButton.Visibility = evidence.UnlistedArchives.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FindUnlistedArchivesButton.IsEnabled = !_scanLocked && !_archiveOperationLocked && evidence.UnlistedArchives.Length > 0;
        ArchiveOrderEvidenceTitleTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(orderBlocked || repairDraft ? "#FCEE0A" : maintenance ? "#8CDDE5" : "#7EF0B2"));
        ArchiveOrderEvidenceBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(orderBlocked || repairDraft ? "#292600" : maintenance ? "#10242C" : "#08251B"));
        ArchiveOrderEvidenceBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(orderBlocked || repairDraft ? "#8C8500" : maintenance ? "#2E6974" : "#1F6E4C"));
    }

    private void ApplyQueueFilter()
    {
        if (WorkQueueDataGrid is null) return;
        string query = QueueSearchTextBox?.Text?.Trim() ?? string.Empty;
        string view = (QueueViewComboBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Actionable";
        string surface = (QueueSurfaceComboBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        string provider = QueueProviderComboBox?.SelectedItem as string ?? "All mods";
        string otherProvider = QueueOtherProviderComboBox?.SelectedItem as string ?? "All mods";
        ConflictWorkItem[] rows = CodeCaseWorkspace.Filter(CodeWorkItems(), query, view, surface, provider, otherProvider);
        ClearQueueSearchTextBox.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        ClearQueueViewComboBox.Visibility = view == "Actionable" ? Visibility.Hidden : Visibility.Visible;
        ClearQueueSurfaceComboBox.Visibility = surface == "All" ? Visibility.Hidden : Visibility.Visible;
        ClearQueueProviderComboBox.Visibility = provider == "All mods" ? Visibility.Hidden : Visibility.Visible;
        ClearQueueOtherProviderComboBox.Visibility = otherProvider == "All mods" ? Visibility.Hidden : Visibility.Visible;
        ClearFindingFiltersButton.IsEnabled = query.Length > 0 || view != "Actionable" || surface != "All" || provider != "All mods" || otherProvider != "All mods";
        EmptyFindingsTextBlock.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyFindingsTextBlock.Text = _receipt is null ? "Scan a profile to see findings."
            : ClearFindingFiltersButton.IsEnabled ? "No matches. Clear a filter or choose a different view."
            : "No open conflicts or review items in this view. Check scan coverage for any gaps.";
        FindingCountTextBlock.Text = $"{rows.Length:N0} shown";
        ConflictWorkItem? selected = WorkQueueDataGrid.SelectedItem as ConflictWorkItem;
        SortDescription[] sort = CurrentCodeSort();
        WorkQueueDataGrid.ItemsSource = rows;
        RestoreCodeSort(sort);
        WorkQueueDataGrid.SelectedItem = selected is null ? rows.FirstOrDefault() : rows.FirstOrDefault(value => value.Target == selected.Target && value.Surface == selected.Surface) ?? rows.FirstOrDefault();
    }

    private void ApplyArchiveTreeFilter()
    {
        if (ArchiveConflictTreeView is null) return;
        string? selectedName = _selectedArchiveNode?.ArchiveName;
        string[] selectedNames = _selectedArchiveNames;
        int revision = ++_archiveFilterRevision;
        _archiveTree.Filter(ArchiveModFilterTextBox?.Text ?? string.Empty, ArchiveFileFilterTextBox?.Text ?? string.Empty, ShowNonConflictingFilesCheckBox?.IsChecked == true, OnlyConflictingArchivesCheckBox?.IsChecked == true);
        ArchiveConflictTreeView.ItemsSource = _archiveTree.VisibleArchives;
        string previewState = _archiveNeedsRefresh ? "Earlier scan · " : _archivePreviewUnavailable ? "Preview unavailable · applied results shown · " : _previewingArchiveOrder ? "Preview · not applied · " : string.Empty;
        ArchiveConflictCountTextBlock.Text = previewState + _archiveTree.ResultSummary + (ShowNonConflictingFilesCheckBox?.IsChecked == true ? string.Empty : " Non-conflicting files are hidden.");
        ArchiveConflictNode? selected = selectedName is not null && (selectedNames.Length == 0 || selectedNames.Contains(selectedName, StringComparer.OrdinalIgnoreCase)) ? _archiveTree.Find(selectedName) : null;
        if (selected is null && selectedNames.Length > 0) selected = _archiveTree.VisibleArchives.FirstOrDefault(value => selectedNames.Contains(value.ArchiveName, StringComparer.OrdinalIgnoreCase));
        if (selected is null)
        {
            if (selectedNames.Length == 0) SelectArchivesInLoadOrder([]);
            SetOverviewSelection(selectedNames);
            ShowArchiveWithoutResults(selectedNames.Length == 1 ? selectedNames[0] : null);
            return;
        }
        _selectedArchiveNode = selected;
        OpenSelectedArchiveButton.IsEnabled = true;
        if (selectedNames.Length <= 1)
        {
            SelectArchiveInLoadOrder(selected.ArchiveName);
            SetOverviewSelection(selected.ArchiveName);
        }
        else SetOverviewSelection(selectedNames);
        string[] overviewSelection = selectedNames.Length > 1 ? selectedNames : [selected.ArchiveName];
        Dispatcher.BeginInvoke(() =>
        {
            if (revision != _archiveFilterRevision || !_selectedArchiveNames.SequenceEqual(overviewSelection, StringComparer.OrdinalIgnoreCase)) return;
            bool previous = _syncingArchiveSelection;
            _syncingArchiveSelection = true;
            try { SelectVisibleArchive(selected, false); }
            finally { _syncingArchiveSelection = previous; }
        }, DispatcherPriority.Loaded);
    }

    private void SetArchiveOverviewEntries(ProfileScanReceipt receipt)
    {
        SetOverviewSelection([]);
    }

    private void ReloadQueue(ConflictWorkItem? selected)
    {
        if (_receipt is null) return;
        _workItems = ConflictWorkQueueBuilder.Build(_receipt, _decisions, _notes);
        RefreshSearchFindings();
        ConflictWorkItem[] codeItems = CodeWorkItems();
        UpdateCodeCaseCounts(codeItems);
        ApplyQueueFilter();
        if (selected is not null && WorkQueueDataGrid.ItemsSource is IEnumerable<ConflictWorkItem> rows
            && rows.FirstOrDefault(value => value.Target == selected.Target && value.Surface == selected.Surface) is { } match)
            WorkQueueDataGrid.SelectedItem = match;
    }

    private ConflictWorkItem[] CodeWorkItems() => _workItems.Where(value => value.Surface != ConflictSurface.PackedResource).ToArray();

    private void UpdateCodeCaseCounts(IReadOnlyList<ConflictWorkItem> items)
    {
        CodeCaseCounts counts = CodeCaseWorkspace.Counts(items);
        AttentionCountTextBlock.Text = counts.ProvenConflicts.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ReviewCountTextBlock.Text = counts.NeedsDecision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ReviewedCountTextBlock.Text = counts.Reviewed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NoActionCountTextBlock.Text = counts.CompatibleEvidence.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private string ExactEvidence(ConflictWorkItem item)
    {
        if (_receipt is null) return string.Empty;
        object evidence = new
        {
            item,
            resources = _receipt.ResourceConflicts.Where(value => value.DisplayName == item.Target),
            virtualFiles = _receipt.VirtualFileShadows.Where(value => item.RelatedTargets.Contains(value.RelativePath, StringComparer.OrdinalIgnoreCase)).Select(value => value with { Providers = value.Providers.Select(provider => provider with { PhysicalPath = string.Empty }).ToArray() }),
            interactions = _receipt.InteractionFindings.Where(value => value.Target == item.Target),
            redScript = _receipt.RedScriptFlows.Where(value => value.Target == item.Target),
            sharedState = _receipt.SharedStateWrites.Where(value => value.Target == item.Target),
            lua = _receipt.LuaCallbacks.Where(value => value.Target == item.Target),
            tweak = _receipt.TweakOverlaps.Where(value => value.Target == item.Target),
            archiveXl = _receipt.ArchiveXlChains.Where(value => value.Target == item.Target)
        };
        return JsonSerializer.Serialize(evidence, EvidenceJsonOptions);
    }

    private static string Diagnostics(ProfileScanReceipt receipt)
    {
        List<string> lines = [];
        if (receipt.ArchiveOrderEvidence is not null) lines.Add("archive order: " + receipt.ArchiveOrderEvidence.Message);
        if (receipt.Metrics is not null) lines.AddRange(receipt.Metrics.Phases.Select(value => $"{value.Name}: {value.ElapsedMilliseconds:N0} ms, {value.ItemCount:N0} items"));
        if (receipt.Metrics?.RefreshedArchiveFingerprints > 0) lines.Add($"archive fingerprint cache: {receipt.Metrics.RefreshedArchiveFingerprints:N0} mismatch detected; archive fingerprints were rebuilt once before the completed scan");
        if (receipt.Metrics is { } metrics) lines.Add($"analysis cache: packed {metrics.PackedCacheHits:N0}, code {metrics.CodeCacheHits:N0}");
        if (receipt.Metrics?.Scale is { } scale) lines.Add($"scan scale: {scale.Providers:N0} providers, {scale.Archives:N0} archives, {FormatBytes(scale.ArchiveBytes)}, {scale.EvidenceFiles:N0} validated files, {scale.PackedResources:N0} packed resources, {scale.SourceFiles:N0} source files, widest conflict chain {scale.MaxConflictProviders:N0}, {scale.CompetitorReferences:N0} competitor references");
        if (receipt.Metrics?.VortexBridge is { } bridge) lines.Add($"Vortex bridge: {bridge.RefreshMilliseconds:N0} ms export, {bridge.DeploymentFiles:N0} deployed files, {bridge.RelevantDeploymentFiles:N0} relevant files, {bridge.Winners:N0} mapped winners, {bridge.UnmappedRelevantFiles:N0} unmapped relevant files, {bridge.TargetRelocatedFiles:N0} target-relocated files, inventory complete: {bridge.InventoryComplete}");
        lines.AddRange(receipt.ArchiveFailures.Select(value => $"ARCHIVE · {value.Provider} · {value.ArchiveName} · {value.Message}"));
        lines.AddRange((receipt.ArchiveWarnings ?? []).Select(value => $"ARCHIVE PATHS · {value.Provider} · {value.ArchiveName} · {value.Message}"));
        if (receipt.ResourcePathIndexEvidence is { State: not ResourcePathIndexState.Resolved } pathEvidence) lines.Add($"RESOURCE PATH INDEX · {pathEvidence.State} · {pathEvidence.Message}");
        lines.AddRange((receipt.SourceFailures ?? []).Select(value => $"{value.Surface} · {value.Provider} · {value.FilePath} · {value.Message}"));
        lines.AddRange(receipt.ArchiveXlFailures.Select(value => $"ArchiveXL · {value.Provider} · {value.FilePath} · {value.Message}"));
        return lines.Count == 0 ? "No diagnostics." : string.Join(Environment.NewLine, lines);
    }

    private void UpdateProgress(ScanProgress progress)
    {
        ScanProgressBar.Maximum = Math.Max(1, progress.Total);
        ScanProgressBar.Value = progress.Completed;
        string item = progress.CurrentItem is null ? string.Empty : $" · {progress.CurrentItem}";
        string bytes = progress.BytesTotal <= 0 ? string.Empty : $" · {FormatBytes(progress.BytesCompleted)}/{FormatBytes(progress.BytesTotal)}";
        double bytesPerSecond = progress.ElapsedMilliseconds <= 0 ? 0 : progress.BytesRead * 1000d / progress.ElapsedMilliseconds;
        string throughput = bytesPerSecond <= 0 ? string.Empty : $" · {FormatBytes((long)bytesPerSecond)}/s";
        ScanPhaseTextBlock.Text = $"{progress.Phase} · {progress.Completed:N0}/{progress.Total:N0}{item}{bytes}{throughput}";
        FooterStatusTextBlock.Text = "Scanning " + progress.Phase;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:N0} {units[unit]}" : $"{value:N1} {units[unit]}";
    }

    private void CompleteScanPresentation()
    {
        ScanProgressBar.Value = ScanProgressBar.Maximum;
        ScanPhaseTextBlock.Text = "Complete";
    }

    private void SetScanLocked(bool locked)
    {
        _scanLocked = locked;
        SetWorkspaceInputLocked(locked || _archiveOperationLocked);
        CancelScanButton.IsEnabled = locked;
        UpdateShell();
    }

    private void SetArchiveOperationLocked(bool locked)
    {
        _archiveOperationLocked = locked;
        SetWorkspaceInputLocked(locked || _scanLocked);
        CancelScanButton.IsEnabled = _scanLocked;
        UpdateShell();
    }

    private void SetWorkspaceInputLocked(bool locked)
    {
        if (locked) Keyboard.ClearFocus();
        ManagerModeComboBox.IsEnabled = !locked;
        Mo2RootTextBox.IsEnabled = !locked;
        FindProfilesButton.IsEnabled = !locked;
        ProfileComboBox.IsEnabled = !locked;
        ReviewPanel.IsEnabled = !locked;
        ArchiveOrderTabContent.IsEnabled = !locked;
        ArchiveOrderTabContent.IsHitTestVisible = !locked;
        Mo2PriorityButton.IsEnabled = !locked;
        FindUnlistedArchivesButton.IsEnabled = !locked && _receipt?.ArchiveOrderEvidence?.UnlistedArchives.Length > 0;
        ScanProfileButton.IsEnabled = !locked;
        UpdateSelection();
    }

    private void ClearMo2Priority()
    {
        ClearArchiveOutcome();
        Mo2PriorityPanel.Visibility = Visibility.Collapsed;
        Mo2PriorityButton.Visibility = Visibility.Collapsed;
        Mo2PriorityExpander.IsExpanded = false;
        Mo2ProviderList.ItemsSource = null;
        Mo2OrderSource.Text = "";
    }

    private void InvalidateReceipt()
    {
        DiscardReviewDrafts();
        SaveCurrentView();
        ClearInvestigation();
        _codeComparisonWindow?.Close();
        _workspace.ClearProfileState();
        if (WorkQueueDataGrid is null) return;
        _receipt = null;
        CloseInspector();
        _indexedConflicts = null;
        _competition = null;
        ResetSearch();
        _back.Clear();
        UpdateShell();
        _committedSelection = null;
        _committedProfile = null;
        _committedChoices = [];
        ClearMo2Priority();
        _sourceFileLocations = null;
        SelectedFileComboBox.ItemsSource = null;
        SelectedFilesPanel.Visibility = Visibility.Collapsed;
        _selectedArchiveNode = null;
        _orderProblemLane = ArchiveOrderProblemLane.None;
        _previewingArchiveOrder = false;
        _archivePreviewUnavailable = false;
        _workItems = [];
        _decisions = [];
        WorkQueueDataGrid.ItemsSource = null;
        QueueProviderComboBox.ItemsSource = null;
        QueueOtherProviderComboBox.ItemsSource = null;
        _archiveTree.Load([]);
        _archiveRelationshipResources = [];
        _archivePreviewResources = [];
        _archiveRailItems = [];
        ResetArchiveFind();
        ArchiveConflictTreeView.ItemsSource = null;
        ArchiveOrderListBox.ItemsSource = null;
        ArchiveOrderEvidenceTextBlock.Text = "Run a profile scan to check the files inside your archives.";
        ArchiveOrderEvidenceTitleTextBlock.Text = "Archive order not loaded";
        ArchiveOrderDetailsTextBlock.Text = string.Empty;
        ArchiveOrderDetailsExpander.IsExpanded = false;
        ArchiveOrderDetailsExpander.Visibility = Visibility.Collapsed;
        FindUnlistedArchivesButton.Visibility = Visibility.Collapsed;
        FindUnlistedArchivesButton.IsEnabled = false;
        ArchiveOrderActionButton.Visibility = Visibility.Collapsed;
        ArchiveConflictCountTextBlock.Text = "Run a scan to inspect conflicts.";
        ArchiveSelectedTitleTextBlock.Text = "Select an archive or file";
        ArchiveSelectedMeaningTextBlock.Text = "Expand an archive to inspect Winning, Losing, Same content, and No conflicts inline.";
        ArchiveSelectedTechnicalTextBlock.Text = string.Empty;
        LoadOrderOverviewBar.Entries = [];
        ConflictOverviewBar.Entries = [];
        SetOverviewSelection((string?)null);
        AttentionCountTextBlock.Text = "0";
        ReviewCountTextBlock.Text = "0";
        ReviewedCountTextBlock.Text = "0";
        NoActionCountTextBlock.Text = "0";
        ExportButton.IsEnabled = false;
        ScanProfileButton.Content = "Scan profile";
        ExpertEvidenceTextBox.Text = string.Empty;
        TechnicalEvidenceExpander.IsExpanded = false;
        CopyEvidenceButton.IsEnabled = false;
        DiagnosticsTextBox.Text = string.Empty;
        DiagnosticsSummaryTextBlock.Text = "Run a scan for this profile.";
        UpdateSupportSurface();
    }


    private static async Task<VortexManagerContext> RefreshVortexContextAsync(string path, CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("The Vortex bridge context path is invalid.");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        VortexContextRefreshRequest request = new(1, Guid.NewGuid().ToString("N"), now, now.AddMinutes(2));
        VortexContextRefreshResponse response = await Task.Run(() => new VortexContextBridgeStore(root).Exchange(request, TimeSpan.FromMinutes(2), cancellationToken), cancellationToken);
        if (response.SchemaVersion != 1 || !string.Equals(response.RequestId, request.RequestId, StringComparison.Ordinal)) throw new InvalidDataException("Vortex returned an invalid profile refresh response.");
        if (!response.Refreshed || string.IsNullOrWhiteSpace(response.ContextId)) throw new InvalidOperationException(string.IsNullOrWhiteSpace(response.Message) ? "Vortex could not export the active profile." : response.Message);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Vortex reported a refreshed profile but did not write context.json.", fullPath);
        VortexManagerContext context = VortexManagerContextStore.Read(fullPath);
        if (!string.Equals(context.ContextId, response.ContextId, StringComparison.Ordinal)) throw new InvalidDataException("The Vortex profile refresh response does not match context.json.");
        return context;
    }

    private void SelectManagerMode(ModManagerKind kind)
    {
        _syncingManagerMode = true;
        try
        {
            ManagerModeComboBox.SelectedItem = ManagerModeComboBox.Items.Cast<ComboBoxItem>().First(value => string.Equals(value.Tag?.ToString(), kind.ToString(), StringComparison.OrdinalIgnoreCase));
            _managerKind = kind;
            FindProfilesButton.Content = kind == ModManagerKind.Vortex ? "Connect" : "Browse";
            ManagerLocationLabel.Text = kind switch { ModManagerKind.Vortex => "Vortex profile information", ModManagerKind.Manual => "Cyberpunk installation", _ => "MO2 installation" };
            UpdateConnectionFields();
        }
        finally { _syncingManagerMode = false; }
    }

    private void Execute(string operation, Action action)
    {
        if (_scanLocked || _archiveOperationLocked)
        {
            RecordAction(operation, "blocked", "Another workspace operation is running");
            WorkspaceStatusTextBlock.Text = "Wait for the current operation to finish.";
            return;
        }
        try
        {
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            RecordAction(operation, "started", string.Empty);
            action();
            RecordAction(operation, "completed", string.Empty);
        }
        catch (Exception exception)
        {
            ShowError(operation, exception);
        }
    }

    private bool RejectArchiveMutationWhileBusy(string operation)
    {
        if (!_scanLocked && !_archiveOperationLocked) return false;
        RecordAction(operation, "blocked", "Another workspace operation is running");
        WorkspaceStatusTextBlock.Text = "Wait for the current operation to finish.";
        return true;
    }

    private void ShowError(string operation, Exception exception)
    {
        bool logged = _diagnostics.TryWrite(operation, exception);
        RecordAction(operation, "failed", $"{exception.GetType().Name}: {exception.Message}");
        if (HistoricalDiagnosticsTextBox is not null) HistoricalDiagnosticsTextBox.Text = _diagnostics.ReadRecent();
        ErrorTextBlock.Text = logged ? $"{exception.Message} Open Support to copy the recorded details." : $"{exception.Message} The diagnostics log is unavailable.";
        ErrorTextBlock.Visibility = Visibility.Visible;
        WorkspaceStatusTextBlock.Text = operation is "archive-apply" or "archive-undo"
            ? "The archive-order operation could not be confirmed. Scan again before making another change."
            : "The action did not complete. Nothing was changed.";
    }

    private void InvalidateMixedManagerReceiptAndShowScanError(Exception exception)
    {
        if (exception is CrossManagerDeploymentException && !HasStagedChanges) InvalidateReceipt();
        ShowError("profile-scan", exception);
    }

    private void RecordAction(string operation, string outcome, string detail)
    {
        if (operation == "profile-scan" && outcome == "started" && _scanAttempt is { } attempt && _committedSelection is { } current
            && attempt.ManagerKind == current.ManagerKind && attempt.ManagerKind != ModManagerKind.Vortex
            && string.Equals(current.Root, attempt.Root, StringComparison.OrdinalIgnoreCase) && current.ProfileName == attempt.ProfileName)
            IncludeRecoveryAction();
        string safeDetail = PrivatePathRedactor.Redact(detail);
        _sessionActions.Add(new DiagnosticAction(DateTimeOffset.UtcNow, operation, outcome, safeDetail));
        if (_sessionActions.Count > 100) _sessionActions.RemoveRange(0, _sessionActions.Count - 100);
        _diagnostics.TryWriteAction(operation, outcome, safeDetail);
        UpdateSupportSurface();
    }

    private string CurrentSupportReport()
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "developer build";
        if (_scanAttempt is { } attempt)
        {
            DiagnosticAction[] actions = _sessionActions.Where(action => action.Operation.StartsWith("profile-scan", StringComparison.Ordinal)
                || action.Operation == "archive-refresh" || ReferenceEquals(action, _archiveOperationReport)).ToArray();
            string state = actions.LastOrDefault()?.Outcome switch
            {
                "failed" => "Scan failed",
                "cancelled" => "Scan cancelled",
                _ => _scanLocked ? "Scan in progress" : "Scan incomplete"
            };
            return DiagnosticReportBuilder.Build(version, attempt.ProfileName, state, "This attempt has no completed results.", actions,
                string.Join(Environment.NewLine, actions.Where(action => action.Outcome == "failed").Select(action => action.Detail)), ManagerLabel(attempt.ManagerKind));
        }
        ManagerStartupSelection? selection = _committedSelection;
        string profile = selection?.ProfileName ?? _receipt?.ProfileName ?? string.Empty;
        string status = WorkspaceStatusTextBlock?.Text ?? "Ready";
        string scan = _receipt is null ? "No scan has run." : Diagnostics(_receipt);
        string errors = string.Join(Environment.NewLine, _sessionActions.Where(action => action.Outcome == "failed").Select(action => action.Detail));
        return DiagnosticReportBuilder.Build(version, profile, status, scan, _sessionActions, errors, ManagerLabel(selection?.ManagerKind ?? _managerKind));
    }

    private void UpdateSupportSurface()
    {
        if (DiagnosticsTextBox is null) return;
        if (SupportTab.IsSelected)
        {
            DiagnosticsTextBox.Text = CurrentSupportReport();
            if (_scanAttempt is { } attempt)
                DiagnosticsSummaryTextBlock.Text = $"Latest attempt · {ManagerLabel(attempt.ManagerKind)} · {attempt.ProfileName}. Earlier scan results are excluded.";
            else if (_receipt is { } scan)
            {
                int failures = scan.ArchiveFailures.Length + (scan.SourceFailures?.Length ?? 0) + scan.ArchiveXlFailures.Length;
                DiagnosticsSummaryTextBlock.Text = $"Completed scan · {ManagerLabel(scan.ManagerKind)} · {scan.ProfileName} · Recorded scan issues {failures:N0}";
            }
            else DiagnosticsSummaryTextBlock.Text = "No scan has run. Reproduce a problem once, then copy the report below.";
        }
        if (BundleDescription is not null)
            BundleDescription.Text = _receipt is null ? "Scan a profile to export its mod list and findings."
                : $"Export HTML and JSON for the last completed scan of {_receipt.ProfileName} · {_receipt.ScannedAtUtc.ToLocalTime():g}. Includes mod names and findings. No source files.";
    }

    private void ArchiveOrderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggedArchives = [];
        _archivePressedForDrag = null;
        _archiveSelectionAtPress = [];
        _archivePressedWasSelected = false;
        _archiveSelectionModifier = false;
        if (_archiveNeedsRefresh || RejectArchiveMutationWhileBusy("archive-drag"))
        {
            return;
        }
        _archiveDragStart = e.GetPosition(ArchiveOrderListBox);
        ListBoxItem? item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not ArchiveRailItem row)
        {
            return;
        }
        string archive = row.ArchiveName;
        HashSet<string> editable = _workspace.ProposedOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!editable.Contains(archive))
        {
            return;
        }
        _archivePressedForDrag = archive;
        _archivePressedWasSelected = item.IsSelected;
        _archiveSelectionAtPress = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().Select(value => value.ArchiveName).ToArray();
        _archiveSelectionModifier = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None;
        _draggedArchives = ArchiveDragSelection.Resolve(archive, item.IsSelected, _archiveSelectionAtPress, _archiveSelectionAtPress, false).Where(editable.Contains).ToArray();
    }

    private void ArchiveOrderMouseMove(object sender, MouseEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked) return;
        if (e.LeftButton != MouseButtonState.Pressed || _archivePressedForDrag is null) return;
        string[] selectedAfterPress = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().Select(value => value.ArchiveName).ToArray();
        HashSet<string> editable = _workspace.ProposedOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _draggedArchives = ArchiveDragSelection.Resolve(_archivePressedForDrag, _archivePressedWasSelected, _archiveSelectionAtPress, selectedAfterPress, _archiveSelectionModifier).Where(editable.Contains).ToArray();
        if (_draggedArchives.Length == 0) return;
        Point current = e.GetPosition(ArchiveOrderListBox);
        if (Math.Abs(current.X - _archiveDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - _archiveDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _archiveDragActive = true;
        _archiveDragWheelRemainder = 0;
        try { DragDrop.DoDragDrop(ArchiveOrderListBox, _draggedArchives, DragDropEffects.Move); }
        finally
        {
            _archiveDragActive = false;
            _archiveDragWheelRemainder = 0;
            StopArchiveDragScroll();
            ClearArchiveDropCues();
            _draggedArchives = [];
        }
    }

    private void ArchiveOrderDragOver(object sender, DragEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        SetArchiveDragScroll(ArchiveDragAutoScroll.LinesAt(e.GetPosition(ArchiveOrderListBox).Y, ArchiveOrderListBox.ActualHeight));
        ClearArchiveDropCues();
        ListBoxItem? item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (_draggedArchives.Length == 0 || item?.DataContext is not ArchiveRailItem row)
        {
            e.Effects = _archiveDragScrollLines == 0 ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
            return;
        }
        row.DropCue = ArchiveDropCueProjection.For(_workspace.ProposedOrder, _draggedArchives, row.ArchiveName);
        e.Effects = row.DropCue == ArchiveDropCue.None ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void ArchiveOrderDragLeave(object sender, DragEventArgs e)
    {
        StopArchiveDragScroll();
        ClearArchiveDropCues();
    }

    private void ArchiveOrderDrop(object sender, DragEventArgs e)
    {
        StopArchiveDragScroll();
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh) return;
        if (_draggedArchives.Length == 0) return;
        try
        {
            ClearArchiveDropCues();
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            RecordAction("archive-order-drag", "started", string.Empty);
            ListBoxItem? item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            string? target = (item?.DataContext as ArchiveRailItem)?.ArchiveName;
            if (target is null || !_workspace.ProposedOrder.Contains(target, StringComparer.OrdinalIgnoreCase))
            {
                _draggedArchives = [];
                WorkspaceStatusTextBlock.Text = "REDmods cannot be moved here. Change their order through REDmod deployment.";
                RecordAction("archive-order-drag", "blocked", "REDmod positions are fixed by the active REDmod lane");
                return;
            }
            string[] moved = _draggedArchives;
            _draggedArchives = [];
            if (!MoveArchiveOrder(moved, target))
            {
                WorkspaceStatusTextBlock.Text = "Archive order did not change.";
                RecordAction("archive-order-drag", "completed", "The drop kept the current order");
                return;
            }
            RefreshArchiveRail();
            ShowProposalStatus();
            RecordAction("archive-order-drag", "completed", $"Moved {moved.Length} archive{(moved.Length == 1 ? string.Empty : "s")}");
            ProfileScanReceipt? owner = _receipt;
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(owner, _receipt)) return;
                SelectArchivesInLoadOrder(moved);
                SetOverviewSelection(moved);
            });
        }
        catch (Exception exception)
        {
            _draggedArchives = [];
            ShowError("archive-order-drag", exception);
        }
    }

    private void ClearArchiveDropCues()
    {
        foreach (ArchiveRailItem row in _archiveRailItems) row.DropCue = ArchiveDropCue.None;
    }

    private void SetArchiveDragScroll(int lines)
    {
        _archiveDragScrollLines = lines;
        if (lines == 0) _archiveDragScrollTimer.Stop();
        else if (!_archiveDragScrollTimer.IsEnabled) _archiveDragScrollTimer.Start();
    }

    private void StopArchiveDragScroll()
    {
        _archiveDragScrollLines = 0;
        _archiveDragScrollTimer.Stop();
    }

    private void ScrollArchiveOrderDuringDrag()
    {
        if (_archiveDragScrollLines == 0 || _draggedArchives.Length == 0) return;
        if (_loadOrderScrollViewer is null) EnsureArchiveScrollbars();
        if (_loadOrderScrollViewer is null) return;
        ArchiveDragAutoScroll.Scroll(_loadOrderScrollViewer, _archiveDragScrollLines);
        RefreshArchiveDropCueAtPointer();
    }

    private void ArchiveOrderMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_archiveDragActive || _draggedArchives.Length == 0) return;
        if (_loadOrderScrollViewer is null) EnsureArchiveScrollbars();
        if (_loadOrderScrollViewer is null) return;
        int lines = ArchiveDragAutoScroll.ConsumeWheelDelta(ref _archiveDragWheelRemainder, e.Delta);
        if (lines != 0)
        {
            ArchiveDragAutoScroll.Scroll(_loadOrderScrollViewer, lines);
            RefreshArchiveDropCueAtPointer();
        }
        e.Handled = true;
    }

    private void RefreshArchiveDropCueAtPointer()
    {
        Point pointer = Mouse.GetPosition(ArchiveOrderListBox);
        DependencyObject? source = ArchiveOrderListBox.InputHitTest(pointer) as DependencyObject;
        ClearArchiveDropCues();
        ListBoxItem? item = FindAncestor<ListBoxItem>(source);
        if (item?.DataContext is ArchiveRailItem row) row.DropCue = ArchiveDropCueProjection.For(_workspace.ProposedOrder, _draggedArchives, row.ArchiveName);
    }

    private bool MoveArchiveOrder(IReadOnlyList<string> archives, string target, ArchivePlacement? placement = null)
    {
        string[] before = _workspace.ProposedOrder.ToArray();
        if (placement is not null) _workspace.Place(archives, placement.Value, target);
        else _workspace.MoveMany(archives, target);
        if (before.SequenceEqual(_workspace.ProposedOrder, StringComparer.OrdinalIgnoreCase)) return false;
        try
        {
            _workspace.PreviewOrder();
            if (_workspace.CanApply || _receipt?.ArchiveFailures.Length > 0) RefreshArchiveConflictPreview();
            else RestoreScannedArchiveConflictPresentation();
            return true;
        }
        catch
        {
            _workspace.SetProposedOrder(before);
            throw;
        }
    }

    private void RefreshArchiveConflictPreview()
    {
        if (_receipt?.ArchiveInventory is null) return;
        ArchiveOrderEvidence? evidence = _receipt.ArchiveOrderEvidence;
        if (evidence?.Kind == ArchiveOrderEvidenceKind.Unresolved && !evidence.IsRepairableLegacyOrder || _receipt.ArchiveFailures.Length > 0)
        {
            string reason = _receipt.ArchiveFailures.Length > 0 ? "Conflict preview is unavailable because an archive could not be read. Fix that archive or reset the proposed order." : evidence?.Message ?? "The preview is unavailable because the archive load order could not be determined.";
            if (!_workspace.CanApply) _workspace.BlockPreview(reason);
            _previewingArchiveOrder = false;
            _archivePreviewUnavailable = true;
            ApplyArchiveTreeFilter();
            ArchiveOrderEvidenceTitleTextBlock.Text = "Preview unavailable · order not applied";
            ArchiveOrderEvidenceTextBlock.Text = "The files below still show the last scan. " + reason;
            ArchiveOrderEvidenceTextBlock.Visibility = Visibility.Visible;
            ArchiveOrderEvidenceTitleTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCEE0A"));
            ArchiveOrderEvidenceBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#292600"));
            ArchiveOrderEvidenceBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8C8500"));
            return;
        }
        string[] effectiveOrder = ArchiveOverviewProjection.ComposeCombinedOrder(_workspace.ProposedOrder, _receipt.ArchiveOrder);
        ArchiveConflictSummary[] summaries = ArchiveResourceIndexBuilder.Build(_archivePreviewResources, _receipt.ArchiveInventory, effectiveOrder, _receipt.ArchiveFailures, unlistedArchives: _workspace.ProposedUnlisted);
        _previewingArchiveOrder = true;
        _archivePreviewUnavailable = false;
        _archiveTree.Load(summaries);
        ApplyArchiveTreeFilter();
        bool repairDraft = evidence?.IsRepairableLegacyOrder == true;
        ArchiveOrderEvidenceTitleTextBlock.Text = repairDraft ? "Previewing archive-order repair draft" : "Previewing unapplied order";
        ArchiveOrderEvidenceTextBlock.Text = repairDraft ? "The conflict pane is showing the complete repair draft. Review it, then apply to save and verify the repaired order." : "The conflict pane is showing the proposed order. Apply it to save the change.";
        if (_workspace.ReturningToInherited)
        {
            ArchiveOrderEvidenceTitleTextBlock.Text = "Previewing removal · order still on disk";
            ArchiveOrderEvidenceTextBlock.Text = "Check the resulting order and the file that will be removed. Reset preview to keep the current list.";
        }
        ArchiveOrderEvidenceTextBlock.Visibility = Visibility.Visible;
        ArchiveOrderEvidenceTitleTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCEE0A"));
        ArchiveOrderEvidenceBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#292600"));
        ArchiveOrderEvidenceBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8C8500"));
    }

    private void RestoreScannedArchiveConflictPresentation()
    {
        if (_receipt is null) return;
        _previewingArchiveOrder = false;
        _archivePreviewUnavailable = false;
        _archiveTree.Load(_receipt.ArchiveSummaries ?? []);
        PresentArchiveOrderEvidence(_receipt.ArchiveOrderEvidence ?? new ArchiveOrderEvidence(ArchiveOrderEvidenceKind.Unresolved, null, null, "Archive order evidence is unavailable."));
        ApplyArchiveTreeFilter();
    }

    private void RefreshRelationshipOverviews(string[] selected)
    {
        if (_receipt is null || selected.Length == 0)
        {
            LoadOrderOverviewBar.Entries = [];
            ConflictOverviewBar.Entries = [];
            ArchiveRelationshipPresentation.Apply(_archiveRailItems, _archiveTree.VisibleArchives, []);
            return;
        }
        string[] effectiveOrder = _archiveNeedsRefresh ? _receipt.ArchiveOrder : ArchiveOverviewProjection.ComposeCombinedOrder(_workspace.ProposedOrder, _receipt.ArchiveOrder);
        string[] visibleOrder = _archiveTree.VisibleArchives.Select(value => value.ArchiveName).ToArray();
        ArchiveOrderEvidence? evidence = _receipt.ArchiveOrderEvidence;
        ArchiveOrderProblemLane unresolvedLane = evidence?.Kind == ArchiveOrderEvidenceKind.Unresolved && !(_previewingArchiveOrder && evidence.IsRepairableLegacyOrder) ? evidence.ProblemLane : ArchiveOrderProblemLane.None;
        string[]? unlisted = _previewingArchiveOrder ? _workspace.ProposedUnlisted : evidence?.UnlistedArchives;
        ArchiveOverviewEntry[] loadOrderEntries = ArchiveOverviewProjection.BuildRelationships(effectiveOrder, effectiveOrder, _archiveRelationshipResources, selected, unresolvedLane, unlisted);
        ArchiveOverviewEntry[] conflictEntries = effectiveOrder.SequenceEqual(visibleOrder, StringComparer.OrdinalIgnoreCase)
            ? loadOrderEntries
            : ArchiveOverviewProjection.BuildRelationships(effectiveOrder, visibleOrder, _archiveRelationshipResources, selected, unresolvedLane, unlisted);
        LoadOrderOverviewBar.Entries = loadOrderEntries;
        ConflictOverviewBar.Entries = conflictEntries;
        ArchiveRelationshipPresentation.Apply(_archiveRailItems, [], loadOrderEntries);
        ArchiveRelationshipPresentation.Apply([], _archiveTree.VisibleArchives, conflictEntries);
        Dispatcher.BeginInvoke(RefreshConflictMarkerPositions, DispatcherPriority.Loaded);
    }

    private void RefreshArchiveRail()
    {
        if (_receipt is null) return;
        string[] order = _archiveNeedsRefresh ? _receipt.ArchiveOrder : ArchiveOverviewProjection.ComposeCombinedOrder(_workspace.ProposedOrder, _receipt.ArchiveOrder);
        HashSet<string> unlisted = (!_archiveNeedsRefresh && _workspace.ReturningToInherited ? _workspace.ProposedUnlisted : _receipt.ArchiveOrderEvidence?.UnlistedArchives ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> providers = new(StringComparer.OrdinalIgnoreCase);
        foreach (ArchiveConflictSummary summary in _receipt.ArchiveSummaries ?? []) providers[summary.ArchiveName] = summary.Provider;
        foreach (Mo2Archive archive in _receipt.ArchiveInventory ?? []) providers[archive.ArchiveName] = archive.Provider;
        _archiveRailItems = order.Select((value, index) => new ArchiveRailItem(value, unlisted.Contains(value), index + 1, providers.GetValueOrDefault(value))).ToArray();
        ArchiveListTitle.Text = _archiveNeedsRefresh ? "Earlier scan" : _workspace.HasPendingOrder ? $"Preview · {order.Length:N0} archives" : $"Load order · {order.Length:N0}";
        ArchiveListEmpty.Visibility = order.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ArchiveSearchTextBox.IsEnabled = order.Length > 0;
        string[] retained = _selectedArchiveNames.Intersect(order, StringComparer.OrdinalIgnoreCase).ToArray();
        bool previous = _syncingArchiveSelection;
        _syncingArchiveSelection = true;
        try { ArchiveOrderListBox.ItemsSource = _archiveRailItems; }
        finally { _syncingArchiveSelection = previous; }
        _selectedArchiveNames = retained;
        if (retained.Length > 0) SelectArchivesInLoadOrder(retained);
        UpdateArchiveMatches();
        UpdateArchiveSelectionControls();
    }

    private void ArchiveContentVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && (_loadOrderScrollViewer is null || _conflictScrollViewer is null))
            Dispatcher.BeginInvoke(EnsureArchiveScrollbars, DispatcherPriority.Loaded);
    }

    private void ConnectArchiveScrollbars(object sender, RoutedEventArgs e) => EnsureArchiveScrollbars();

    private void EnsureArchiveScrollbars()
    {
        if (_loadOrderScrollViewer is null)
        {
            _loadOrderScrollViewer = FindDescendant<ScrollViewer>(ArchiveOrderListBox);
            if (_loadOrderScrollViewer is not null) ConnectArchiveScrollbar(_loadOrderScrollViewer, LoadOrderScrollBar);
        }
        if (_conflictScrollViewer is null)
        {
            _conflictScrollViewer = FindDescendant<ScrollViewer>(ArchiveConflictTreeView);
            if (_conflictScrollViewer is not null) ConnectArchiveScrollbar(_conflictScrollViewer, ConflictScrollBar);
        }
    }

    private void ConnectArchiveScrollbar(ScrollViewer viewer, ScrollBar scrollBar)
    {
        viewer.ScrollChanged += (_, args) =>
        {
            UpdateArchiveScrollbar(viewer, scrollBar);
            if (ReferenceEquals(viewer, _conflictScrollViewer) && (args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0)) RefreshConflictMarkerPositions();
        };
        scrollBar.ValueChanged += (_, args) =>
        {
            if (!_syncingArchiveScrollbars) viewer.ScrollToVerticalOffset(args.NewValue);
        };
        scrollBar.PreviewMouseLeftButtonDown -= ScrollbarPreviewMouseLeftButtonDown;
        scrollBar.PreviewMouseLeftButtonDown += ScrollbarPreviewMouseLeftButtonDown;
        UpdateArchiveScrollbar(viewer, scrollBar);
    }

    private void ConnectStyledScrollbars()
    {
        foreach (ScrollBar scrollBar in FindDescendants<ScrollBar>(this))
        {
            scrollBar.PreviewMouseLeftButtonDown -= ScrollbarPreviewMouseLeftButtonDown;
            scrollBar.PreviewMouseLeftButtonDown += ScrollbarPreviewMouseLeftButtonDown;
        }
    }

    private void ScrollbarPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        if (sender is not ScrollBar scrollBar) return;
        if (ApplyScrollbarPointer(scrollBar, args.OriginalSource as DependencyObject, args.GetPosition(scrollBar), new Size(scrollBar.ActualWidth, scrollBar.ActualHeight))) args.Handled = true;
    }

    internal static bool ApplyScrollbarPointer(ScrollBar scrollBar, DependencyObject? originalSource, Point position, Size size)
    {
        double coordinate = scrollBar.Orientation == Orientation.Vertical ? position.Y : position.X;
        double trackLength = scrollBar.Orientation == Orientation.Vertical ? size.Height : size.Width;
        return ApplyScrollbarPointer(scrollBar, originalSource, coordinate, trackLength);
    }

    internal static bool ApplyScrollbarPointer(ScrollBar scrollBar, DependencyObject? originalSource, double pointerCoordinate, double trackLength)
    {
        if (originalSource is null || FindAncestor<Thumb>(originalSource) is not null) return false;
        scrollBar.Value = ArchiveScrollbarNavigation.OffsetAtPointer(pointerCoordinate, trackLength, scrollBar.Maximum);
        return true;
    }

    private void UpdateArchiveScrollbar(ScrollViewer viewer, ScrollBar scrollBar)
    {
        _syncingArchiveScrollbars = true;
        try
        {
            scrollBar.Maximum = Math.Max(0, viewer.ScrollableHeight);
            scrollBar.ViewportSize = Math.Max(0, viewer.ViewportHeight);
            scrollBar.LargeChange = Math.Max(1, viewer.ViewportHeight);
            scrollBar.Value = Math.Clamp(viewer.VerticalOffset, scrollBar.Minimum, scrollBar.Maximum);
            scrollBar.IsEnabled = scrollBar.Maximum > 0;
        }
        finally { _syncingArchiveScrollbars = false; }
    }

    private void ArchiveRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is TreeViewItem { DataContext: ArchiveConflictNode node } row && e.HeightChanged)
            node.ExpandedContentHeight = row.IsExpanded ? ((IHierarchicalVirtualizationAndScrollInfo)row).ItemDesiredSizes.PixelSize.Height : 0;
    }

    private void ConflictTreeExtentChanged(object sender, RoutedEventArgs e) => Dispatcher.BeginInvoke(RefreshConflictMarkerPositions, DispatcherPriority.Loaded);

    private void RefreshConflictMarkerPositions()
    {
        IReadOnlyList<ArchiveConflictNode> visible = _archiveTree.VisibleArchives;
        if (_conflictScrollViewer is null || ConflictOverviewBar.Entries.Count == 0 || visible.Count == 0) return;
        ArchiveConflictTreeView.UpdateLayout();
        double denominator = Math.Max(1, _conflictScrollViewer.ExtentHeight);
        double rowHeight = Math.Max(1, (denominator - visible.Sum(node => node.ExpandedContentHeight)) / visible.Count);
        double expanded = 0;
        int next = 0;
        IReadOnlyList<ArchiveOverviewEntry> entries = ConflictOverviewBar.Entries;
        ArchiveOverviewEntry[] markers = new ArchiveOverviewEntry[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            ArchiveOverviewEntry entry = entries[i];
            if ((uint)entry.Position >= (uint)visible.Count || !visible[entry.Position].ArchiveName.Equals(entry.ArchiveName, StringComparison.OrdinalIgnoreCase)) return;
            while (next < entry.Position) expanded += visible[next++].ExpandedContentHeight;
            double contentY = rowHeight * entry.Position + expanded;
            double headerHeight = rowHeight;
            if (ArchiveConflictTreeView.ItemContainerGenerator.ContainerFromIndex(entry.Position) is TreeViewItem item)
            {
                contentY = item.TranslatePoint(new Point(), _conflictScrollViewer).Y + _conflictScrollViewer.VerticalOffset;
                headerHeight = Math.Max(1, ((IHierarchicalVirtualizationAndScrollInfo)item).HeaderDesiredSizes.PixelSize.Height);
            }
            markers[i] = entry with { TrackRatio = Math.Clamp(contentY / denominator, 0, 1), TrackSizeRatio = Math.Clamp(headerHeight / denominator, 0, 1) };
        }
        ConflictOverviewBar.Entries = markers;
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match) return match;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject source) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(source); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(source, index);
            if (child is T match) yield return match;
            foreach (T descendant in FindDescendants<T>(child)) yield return descendant;
        }
    }

    private static T? FindDescendant<T>(DependencyObject source) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(source); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(source, index);
            if (child is T match) return match;
            T? descendant = FindDescendant<T>(child);
            if (descendant is not null) return descendant;
        }
        return null;
    }

    public void Dispose()
    {
        _discovery?.Cancel();
        _searchCancellation?.Cancel();
        DisposeInvestigation();
        _codeComparisonWindow?.Close();
        _archiveDragActive = false;
        _archiveDragWheelRemainder = 0;
        _archiveDragScrollTimer.Stop();
        _scanCancellation?.Cancel();
        GC.SuppressFinalize(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exportTask.IsCompleted)
        {
            e.Cancel = true;
            WorkspaceStatusTextBlock.Text = "The support bundle is still being saved. Close Studio after it finishes.";
            return;
        }
        if (_archiveOperationLocked || _applyingPendingOrderForClose)
        {
            e.Cancel = true;
            WorkspaceStatusTextBlock.Text = "Wait for the archive operation to finish before closing.";
            return;
        }
        if (FlushInvestigationBeforeClose(e)) return;
        if (!_allowClose && HasPendingReviewDraft && !ConfirmDiscardReviewDrafts())
        {
            e.Cancel = true;
            return;
        }
        if (_allowClose || _archiveNeedsRefresh || !_workspace.HasPendingOrder)
        {
            base.OnClosing(e);
            return;
        }
        if (_scanLocked)
        {
            e.Cancel = true;
            return;
        }
        ArchiveOrderCloseDialog dialog = new(_workspace.CanApply) { Owner = this };
        dialog.ShowDialog();
        ArchivePendingCloseDisposition disposition = ArchivePendingClosePolicy.Resolve(dialog.Action);
        if (disposition == ArchivePendingCloseDisposition.KeepOpen)
        {
            e.Cancel = true;
            return;
        }
        if (disposition == ArchivePendingCloseDisposition.CloseNow)
        {
            RecordAction("archive-order-close", "discarded", "Unapplied archive order discarded on exit");
            _allowClose = true;
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        _ = ApplyPendingArchiveOrderAndCloseAsync();
    }

    private async Task ApplyPendingArchiveOrderAndCloseAsync()
    {
        if (_applyingPendingOrderForClose) return;
        _applyingPendingOrderForClose = true;
        try
        {
            if (!await RunArchiveChangeAsync(false, true)) return;
            _allowClose = true;
        }
        finally { _applyingPendingOrderForClose = false; }
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        Dispose();
        base.OnClosed(e);
    }
}
