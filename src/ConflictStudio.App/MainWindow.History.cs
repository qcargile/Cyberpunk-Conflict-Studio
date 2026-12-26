using ConflictStudio.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private string _applicationDataDirectory = string.Empty;
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private readonly SemaphoreSlim _comparisonGate = new(1, 1);
    private CancellationTokenSource? _historyCancellation;
    private ProfileScanReceipt? _previousScan;
    private ScanBaselineLoadResult? _baseline;
    private ScanHistoryComparison? _historyComparison;
    private int _historyRevision;
    private int _comparisonRevision;
    private bool _historyBusy;
    private bool _investigationClosed;
    private Task _historyTask = Task.CompletedTask;
    private Task _baselineWriteTask = Task.CompletedTask;

    internal Task InvestigationReady => _historyTask;

    private void InitializeInvestigation(string applicationData)
    {
        _applicationDataDirectory = applicationData;
        _noteStore = new EvidenceNoteStore(_decisionDirectory);
        InitializeViewPersistence(applicationData);
    }

    private string HistoryDirectory(ProfileScanReceipt receipt)
    {
        string profile = string.Concat(receipt.ProfileName.Select(value => Path.GetInvalidFileNameChars().Contains(value) ? '_' : value));
        return Path.Combine(_applicationDataDirectory, "receipts", receipt.InstallationId!, profile);
    }

    private void OpenScanHistoryClicked(object sender, RoutedEventArgs e)
    {
        Execute("open-scan-history", () =>
        {
            string directory = _receipt?.InstallationId is null ? Path.Combine(_applicationDataDirectory, "receipts") : HistoryDirectory(_receipt);
            Directory.CreateDirectory(directory);
            using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
        });
    }

    private void BeginInvestigation(ProfileScanReceipt receipt)
    {
        ScanCoveragePresentation coverage = ScanCoveragePresentation.Create(receipt);
        CoverageSummaryTextBlock.Text = coverage.Summary;
        CoverageDetailsTextBlock.Text = coverage.Details;
        if (receipt.InstallationId is null)
        {
            HistorySummaryTextBlock.Text = "This scan has no installation identity. Run a fresh scan before retaining a baseline.";
            return;
        }
        _historyBusy = true;
        ExportButton.IsEnabled = false;
        SaveOpenNoteButton.IsEnabled = SaveReviewButton.IsEnabled = false;
        ReviewRationaleTextBox.IsEnabled = false;
        _previousScan = null;
        _baseline = null;
        _historyComparison = null;
        HistoryDataGrid.ItemsSource = null;
        UpdateChangesSummary();
        HistorySummaryTextBlock.Text = "Reading scan history…";
        PinBaselineButton.IsEnabled = ClearBaselineButton.IsEnabled = false;
        HistoryReferenceComboBox.IsEnabled = HistoryFilterComboBox.IsEnabled = false;
        _historyCancellation?.Cancel();
        CancellationTokenSource cancellation = new();
        _historyCancellation = cancellation;
        _historyTask = LoadInvestigationAsync(receipt, ++_historyRevision, cancellation);
    }

    private async Task LoadInvestigationAsync(ProfileScanReceipt receipt, int revision, CancellationTokenSource cancellation)
    {
        try
        {
            await PendingUserStateWrites.WaitAsync(cancellation.Token);
            await _historyGate.WaitAsync(cancellation.Token);
            ProfileScanReceiptPersistenceResult result;
            ScanBaselineLoadResult baseline;
            string storage;
            (EvidenceNote[] Notes, string? Error) notes;
            try
            {
                (result, baseline, notes, storage) = await Task.Run(() =>
                {
                    string directory = HistoryDirectory(receipt);
                    return (ProfileScanReceiptPersistence.Save(directory, receipt, cancellationToken: cancellation.Token), new ScanBaselineStore(directory).Load(receipt), ReadOpenNotes(), StorageSummary(directory));
                }, cancellation.Token);
            }
            finally { _historyGate.Release(); }
            if (_investigationClosed || revision != _historyRevision || !ReferenceEquals(_receipt, receipt)) return;
            _previousScan = result.PreviousReceipt;
            HistoryStorage.Text = storage;
            _baseline = baseline;
            _historyBusy = false;
            _notes = notes.Notes;
            _noteReadError = notes.Error;
            ExportButton.IsEnabled = true;
            ReviewRationaleTextBox.IsEnabled = true;
            ReloadQueue(WorkQueueDataGrid.SelectedItem as ConflictWorkItem);
            HistoryReferenceComboBox.IsEnabled = HistoryFilterComboBox.IsEnabled = true;
            RefreshOverview();
            PinBaselineButton.IsEnabled = true;
            PinBaselineButton.Content = baseline.State == ScanBaselineState.Missing ? "Save reference scan" : "Replace reference scan";
            ClearBaselineButton.IsEnabled = baseline.State != ScanBaselineState.Missing;
            BaselineStatusTextBlock.Text = baseline.Message;
            if (result.CleanupWarning is not null)
            {
                BaselineStatusTextBlock.Text += " " + result.CleanupWarning + " Open the scan history folder for details.";
                RecordAction("receipt-history", "warning", result.CleanupWarning);
            }
            if (result.InvalidHistory)
            {
                string recovery = result.PreservedInvalidPath is null ? "Previous history could not be preserved and was not replaced." : "Incompatible or unreadable history was preserved as " + Path.GetFileName(result.PreservedInvalidPath) + ".";
                BaselineStatusTextBlock.Text += " " + recovery;
                RecordAction("receipt-history", result.PreservedInvalidPath is null ? "blocked" : "recovered", recovery);
            }
            await RefreshHistoryComparisonAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _diagnostics.TryWrite("receipt-history", exception);
            if (_investigationClosed || revision != _historyRevision || !ReferenceEquals(_receipt, receipt)) return;
            var recovery = await Task.Run(() => (Notes: ReadOpenNotes(), Baseline: new ScanBaselineStore(HistoryDirectory(receipt)).Load(receipt)));
            if (_investigationClosed || revision != _historyRevision || !ReferenceEquals(_receipt, receipt)) return;
            _notes = recovery.Notes.Notes;
            _noteReadError = recovery.Notes.Error;
            _baseline = recovery.Baseline;
            _historyBusy = false;
            ExportButton.IsEnabled = true;
            ReviewRationaleTextBox.IsEnabled = true;
            ReloadQueue(WorkQueueDataGrid.SelectedItem as ConflictWorkItem);
            HistoryReferenceComboBox.IsEnabled = HistoryFilterComboBox.IsEnabled = true;
            BaselineStatusTextBlock.Text = recovery.Baseline.Message + " Rolling scan history could not be saved: " + exception.Message;
            PinBaselineButton.IsEnabled = true;
            ClearBaselineButton.IsEnabled = recovery.Baseline.State != ScanBaselineState.Missing;
            await RefreshHistoryComparisonAsync();
        }
        finally
        {
            if (ReferenceEquals(_historyCancellation, cancellation)) _historyCancellation = null;
            cancellation.Dispose();
        }
    }

    private static string StorageSummary(string directory)
    {
        try
        {
            long bytes = new DirectoryInfo(directory).EnumerateFiles().Sum(file => file.Length);
            return $"History folder · {FormatBytes(bytes)} including references and recovery files";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "History size unavailable"; }
    }

    private void HistoryReferenceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringView || _historyBusy || _receipt is null || _investigationClosed) return;
        ScheduleViewSave();
        _historyTask = RefreshHistoryComparisonAsync();
    }

    private async Task RefreshHistoryComparisonAsync()
    {
        ProfileScanReceipt? current = _receipt;
        ProfileScanReceipt? previous = SelectedTag(HistoryReferenceComboBox, "previous") == "baseline" ? _baseline?.Receipt : _previousScan;
        int revision = ++_comparisonRevision;
        _historyComparison = null;
        UpdateChangesSummary();
        HistoryDataGrid.ItemsSource = null;
        HistoryAnalysisNoticeTextBlock.Text = string.Empty;
        OpenHistoryFindingButton.IsEnabled = false;
        if (previous is null || current is null)
        {
            HistoryNoticeTextBlock.Text = _baseline?.State is ScanBaselineState.Foreign or ScanBaselineState.Unreadable ? _baseline.Message : string.Empty;
            FilterHistoryRows();
            return;
        }
        HistorySummaryTextBlock.Text = "Comparing recorded findings…";
        try
        {
            await _comparisonGate.WaitAsync();
            ScanHistoryComparison comparison;
            try
            {
                if (_investigationClosed || revision != _comparisonRevision || !ReferenceEquals(current, _receipt)) return;
                comparison = await Task.Run(() => ScanHistoryComparison.Create(previous, current));
            }
            finally { _comparisonGate.Release(); }
            if (_investigationClosed || revision != _comparisonRevision || !ReferenceEquals(current, _receipt)) return;
            _historyComparison = comparison;
            UpdateChangesSummary();
            HistoryAnalysisNoticeTextBlock.Text = comparison.AnalysisMayHaveChanged ? comparison.AnalysisNotice : string.Empty;
            HistoryNoticeTextBlock.Text = string.Join(Environment.NewLine, comparison.ToolVersionNotice, comparison.AnalysisNotice, comparison.CoverageNotice);
            FilterHistoryRows();
        }
        catch (Exception exception)
        {
            _diagnostics.TryWrite("history-comparison", exception);
            if (_investigationClosed || revision != _comparisonRevision) return;
            HistorySummaryTextBlock.Text = "These saved scans could not be compared. Current results are still available.";
            HistoryNoticeTextBlock.Text = exception.Message;
        }
    }

    private void HistoryFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringView || HistoryDataGrid is null) return;
        FilterHistoryRows();
        ScheduleViewSave();
    }

    private void RefreshCurrentHistoryScope()
    {
        if (!_historyBusy && _receipt is not null && SelectedTag(HistoryFilterComboBox, "Changes") == "Expired") FilterHistoryRows();
    }

    private void FilterHistoryRows()
    {
        string filter = SelectedTag(HistoryFilterComboBox, "Changes");
        var comparison = _historyComparison;
        if (filter == "Expired" && _receipt is not null)
        {
            ShowHistoryInspections(HistoryInspection.Expired(_workItems).ToArray(), "expired reviews in the current scan. Check the updated evidence before reviewing again.");
            return;
        }
        if (filter == "Unlisted" && _receipt is { } current)
        {
            ShowHistoryInspections(HistoryInspection.Unlisted(current, comparison?.Previous).ToArray(), current.ArchiveOrderEvidence?.Kind switch
            {
                ArchiveOrderEvidenceKind.FilenameFallback => "unlisted archives. No explicit archive list is active.",
                ArchiveOrderEvidenceKind.ManagedModlist => "archives omitted from the current list. Check their placement in Archive load order.",
                _ => "recorded omissions. Check archive order and coverage before drawing conclusions."
            });
            return;
        }
        if (comparison is null)
        {
            HistoryDataGrid.ItemsSource = null;
            HistorySummaryTextBlock.Text = SelectedTag(HistoryReferenceComboBox, "previous") == "baseline" ? "No usable reference scan is saved. Save this scan as a reference, make your changes, then scan again." : "This profile needs two scans to compare. Keep this scan, make your changes, then scan again.";
            return;
        }
        if (filter == "Winners")
        {
            ShowHistoryInspections(comparison.WinnerChanges, "known winner changes for shared files or overrides. A different supplier can have identical content.");
            return;
        }
        if (filter == "Providers")
        {
            ShowHistoryInspections(comparison.ProviderChanges, "changes to detected providers. Coverage changes can also affect this list.");
            return;
        }
        ScanHistoryEntry[] rows = comparison.Entries.Where(entry => filter == "All" || filter == "Changes" && entry.ChangeKind != ScanHistoryChangeKind.Unchanged || entry.ChangeKind.ToString() == filter).ToArray();
        bool includeProviders = filter == "Changes" && comparison.ProviderChanges.Length > 0;
        HistoryDataGrid.ItemsSource = includeProviders ? comparison.ProviderChanges.Concat<object>(rows).ToArray() : rows;
        HistoryDataGrid.SelectedIndex = HistoryDataGrid.Items.Count > 0 ? 0 : -1;
        HistorySummaryTextBlock.Text = (includeProviders ? $"{comparison.ProviderChanges.Length:N0} provider changes. " : "") + ScanHistoryPresentation.Describe(comparison, rows.Length);
    }

    private void ShowHistoryInspections(HistoryInspection[] rows, string description)
    {
        var selected = HistoryDataGrid.SelectedItem as HistoryInspection;
        HistoryDataGrid.ItemsSource = rows;
        HistoryDataGrid.SelectedItem = selected is null ? rows.FirstOrDefault() : rows.FirstOrDefault(row => row == selected) ?? rows.FirstOrDefault();
        HistorySummaryTextBlock.Text = $"{rows.Length:N0} {description}";
    }

    private void HistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryBeforeTextBox is null) return;
        if (HistoryDataGrid.SelectedItem is HistoryInspection inspection)
        {
            HistoryBeforeTextBox.Text = inspection.BeforeText;
            HistoryAfterTextBox.Text = inspection.AfterText;
            OpenHistoryFindingButton.Content = inspection switch
            {
                { ResourceHash: not null } => "Inspect current file",
                { Archive: not null } => "Show in load order",
                { Provider: not null } => "Explore mod",
                _ => "Open current finding"
            };
            OpenHistoryFindingButton.IsEnabled = inspection.ResourceHash is not null || inspection.Finding is not null || inspection.Archive is not null || inspection.Provider is not null;
            return;
        }
        ScanHistoryEntry? row = HistoryDataGrid.SelectedItem as ScanHistoryEntry;
        OpenHistoryFindingButton.Content = row?.After?.ResourceHash is null ? "Open current finding" : "Inspect current file";
        if (row is null)
        {
            HistoryBeforeTextBox.Text = HistoryAfterTextBox.Text = string.Empty;
            OpenHistoryFindingButton.IsEnabled = false;
            return;
        }
        HistoryBeforeTextBox.Text = DescribeHistoricalFinding(row?.Before, "Not detected in the earlier scan.");
        HistoryAfterTextBox.Text = DescribeHistoricalFinding(row?.After, "Not detected in the current scan. This does not prove it was fixed. Removed mods or incomplete coverage can also change the result.");
        OpenHistoryFindingButton.IsEnabled = row?.CanOpenCurrent == true;
    }

    private static string DescribeHistoricalFinding(ConflictWorkItem? item, string missing)
    {
        if (item is null) return missing;
        string label = string.IsNullOrWhiteSpace(item.AnalysisLabel) ? item.ClassificationLabel : item.AnalysisLabel;
        if (item.ResourceHash is { } hash) label = $"File ID {hash}  ·  Winner {ScanHistoryEntry.Supplier(item)}";
        return string.Join(Environment.NewLine, label, item.ProviderSummary, item.Summary, item.BoundaryLabel);
    }

    private void OpenHistoryFindingClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _historyBusy || _receipt is null) return;
        var inspection = HistoryDataGrid.SelectedItem as HistoryInspection;
        if (inspection is { ResourceHash: { } hash })
        {
            OpenResourceDetails(hash, inspection.Archive ?? inspection.Finding?.Winner, inspection.Provider ?? inspection.Finding?.WinnerProvider);
            return;
        }
        if (inspection?.Archive is { } archive)
        {
            OpenArchiveResult(archive, rememberOrigin: true);
            return;
        }
        if (inspection?.Provider is { } provider)
        {
            ShowMod(provider);
            return;
        }
        var after = inspection?.Finding ?? (HistoryDataGrid.SelectedItem as ScanHistoryEntry)?.After;
        if (after is null) return;
        ConflictWorkItem? current = _workItems.FirstOrDefault(item => item.Surface == after.Surface && item.ResourceHash == after.ResourceHash && item.Target == after.Target && item.EvidenceSha256 == after.EvidenceSha256);
        if (current is null) { HistoryNoticeTextBlock.Text = "This finding is no longer part of the current scan. Scan again before opening it."; return; }
        if (current.ResourceHash is { } resource)
        {
            OpenResourceDetails(resource, current.Winner, current.WinnerProvider);
            return;
        }
        OpenInvestigation("All", item: current);
    }

    private void PinBaselineClicked(object sender, RoutedEventArgs e) => _baselineWriteTask = ChangeBaselineAsync(false);
    private void ClearBaselineClicked(object sender, RoutedEventArgs e) => _baselineWriteTask = ChangeBaselineAsync(true);

    private async Task ChangeBaselineAsync(bool clear)
    {
        ProfileScanReceipt? receipt = _receipt;
        if (receipt?.InstallationId is null || _historyBusy || !_baselineWriteTask.IsCompleted) return;
        _userStateWriteFailed = false;
        PinBaselineButton.IsEnabled = ClearBaselineButton.IsEnabled = false;
        try
        {
            ScanBaselineLoadResult result = await Task.Run(() =>
            {
                ScanBaselineStore store = new(HistoryDirectory(receipt));
                if (clear) store.Clear(); else store.Pin(receipt);
                return store.Load(receipt);
            });
            if (_investigationClosed || !ReferenceEquals(receipt, _receipt)) return;
            _baseline = result;
            string storage = await Task.Run(() => StorageSummary(HistoryDirectory(receipt)));
            if (_investigationClosed || !ReferenceEquals(receipt, _receipt)) return;
            HistoryStorage.Text = storage;
            HistoryReferenceComboBox.IsEnabled = HistoryFilterComboBox.IsEnabled = true;
            BaselineStatusTextBlock.Text = result.Message;
            bool restoring = _restoringView;
            _restoringView = true;
            try { SelectTag(HistoryReferenceComboBox, clear ? "previous" : "baseline"); }
            finally { _restoringView = restoring; }
            ScheduleViewSave();
            await RefreshHistoryComparisonAsync();
        }
        catch (Exception exception) { _userStateWriteFailed = true; if (!_investigationClosed) ShowError("scan-baseline", exception); }
        finally
        {
            if (!_investigationClosed && ReferenceEquals(receipt, _receipt))
            {
                PinBaselineButton.IsEnabled = true;
                PinBaselineButton.Content = _baseline?.State == ScanBaselineState.Missing ? "Save reference scan" : "Replace reference scan";
                ClearBaselineButton.IsEnabled = _baseline?.State is not null and not ScanBaselineState.Missing;
            }
        }
    }

    private void ClearInvestigation()
    {
        _historyRevision++;
        _historyCancellation?.Cancel();
        _comparisonRevision++;
        _previousScan = null;
        _baseline = null;
        _historyComparison = null;
        _historyBusy = false;
        if (HistoryDataGrid is null) return;
        HistoryDataGrid.ItemsSource = null;
        HistoryStorage.Text = string.Empty;
        PinBaselineButton.IsEnabled = ClearBaselineButton.IsEnabled = OpenHistoryFindingButton.IsEnabled = false;
        HistoryReferenceComboBox.IsEnabled = HistoryFilterComboBox.IsEnabled = false;
        HistorySummaryTextBlock.Text = "Scan before changing mods, then scan again to compare the findings.";
        HistoryNoticeTextBlock.Text = BaselineStatusTextBlock.Text = string.Empty;
        HistoryAnalysisNoticeTextBlock.Text = string.Empty;
        CoverageSummaryTextBlock.Text = "Run a scan to see its coverage.";
        CoverageDetailsTextBlock.Text = string.Empty;
    }
}
