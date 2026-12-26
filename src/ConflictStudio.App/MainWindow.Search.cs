using ConflictStudio.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ConflictStudio.App;

internal sealed record ScanMatch(string Kind, string Title, string Detail, ConflictWorkItem? Finding = null, string? Archive = null, string? Resource = null, string? Mod = null, SourceFileLocation? File = null, ulong? ResourceHash = null, string? Provider = null)
{
    internal static ScanMatch FromFinding(ConflictWorkItem item, string title)
        => new(item.SurfaceLabel, title, $"{item.ProviderSummary}  ·  {item.AnalysisLabel}  ·  {item.StateLabel}", item);

    public override string ToString() => $"{Kind} · {Title} · {Detail}";
}

internal static class ScanSearch
{
    public static IEnumerable<ScanMatch> Find(ProfileScanReceipt scan, ConflictWorkItem[] queue, string query, string? mod, string scope, CancellationToken token)
    {
        bool Matches(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool Includes(string value) => mod is null || string.Equals(value, mod, StringComparison.OrdinalIgnoreCase);
        ArchiveConflictSummary[] archives = scan.ArchiveSummaries ?? [];
        if (mod is null && scope is "Mods" or "All")
        {
            var providers = scan.ActiveProviders.Concat(archives.Select(item => item.Provider)).Concat(queue.SelectMany(item => item.Providers))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
            foreach (string name in providers)
            {
                token.ThrowIfCancellationRequested();
                if (Matches(name)) yield return new("Mod or provider", name, "See recorded files, archive outcomes and findings", Mod: name);
            }
        }
        if (scope == "Mods") yield break;
        foreach (ConflictWorkItem item in scope is "Findings" or "All" ? queue : Array.Empty<ConflictWorkItem>())
        {
            token.ThrowIfCancellationRequested();
            if (item.Surface == ConflictSurface.PackedResource || !item.Providers.Any(Includes) && mod is not null) continue;
            string? path = query.Length == 0 ? null : item.RelatedTargets.FirstOrDefault(Matches) ?? item.SourceFiles.Select(file => file.FilePath).FirstOrDefault(Matches);
            if (path is null && !Matches(item.Target) && !Matches(item.Summary) && !Matches(item.AnalysisLabel) && !item.Providers.Any(Matches)) continue;
            yield return ScanMatch.FromFinding(item, path ?? item.Target);
        }
        if (scope == "Findings") yield break;
        foreach (ArchiveConflictSummary archive in scope is "Resources" or "Files" ? Array.Empty<ArchiveConflictSummary>() : archives)
        {
            token.ThrowIfCancellationRequested();
            if (!Includes(archive.Provider)) continue;
            if (Matches(archive.ArchiveName) || Matches(archive.Provider))
            {
                int wins = archive.Winning.Count(file => file.Disposition == ArchiveResourceDisposition.Winning);
                int losses = archive.Losing.Count(file => file.PayloadRelation != ArchivePayloadRelation.Identical);
                yield return new("Archive", archive.ArchiveName, $"{archive.Provider}  ·  Wins {wins:N0}  ·  Loses {losses:N0}  ·  Identical {archive.Redundant.Length:N0}  ·  Unresolved {archive.Unresolved.Length:N0}  ·  Unique {archive.Unique.Length:N0}", Archive: archive.ArchiveName, Provider: archive.Provider);
            }
        }
        if (scope == "Archives" || query.Length == 0 && mod is null && scope == "All") yield break;
        if (scope is "All" or "Files")
        {
            foreach (var file in scan.DiscoveredFiles)
            {
                token.ThrowIfCancellationRequested();
                if (!Includes(file.Provider.Name) || !Matches(file.RelativePath) && !Matches(file.Provider.Name)) continue;
                yield return new("Provider file", file.RelativePath, $"{file.Provider.Name}  ·  Found on disk. This alone doesn’t establish which copy is active.",
                    File: new(file.Provider.Name, file.RelativePath, file.PhysicalPath));
            }
        }
        if (scope == "Files") yield break;
        bool byHash = ulong.TryParse(query, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong hash);
        foreach (ArchiveConflictSummary archive in archives)
        {
            token.ThrowIfCancellationRequested();
            if (!Includes(archive.Provider)) continue;
            bool matchesSource = scope == "Resources" && (Matches(archive.Provider) || Matches(archive.ArchiveName));
            HashSet<ulong>? returned = null;
            foreach (var resource in archive.Winning.Concat(archive.Losing.Where(file => file.Disposition != ArchiveResourceDisposition.WinningAndLosing)).Concat(archive.Redundant).Concat(archive.Unresolved).Concat(archive.Unique))
            {
                token.ThrowIfCancellationRequested();
                if (resource.ResourceHash == 0 && resource.Disposition == ArchiveResourceDisposition.Unresolved && scan.ArchiveFailures.Any(failure => failure.ArchiveName == archive.ArchiveName)) continue;
                if (!matchesSource && !(byHash && hash == resource.ResourceHash) && !Matches(resource.DisplayName)) continue;
                if (!(returned ??= []).Add(resource.ResourceHash)) continue;
                string outcome = resource.Disposition switch
                {
                    _ when resource.PayloadRelation == ArchivePayloadRelation.Identical => "Same content as the winner",
                    ArchiveResourceDisposition.WinningAndLosing or ArchiveResourceDisposition.Losing => resource.WinnerArchive is null ? "Winner unknown" : $"Overridden by {resource.WinnerArchive}",
                    ArchiveResourceDisposition.Redundant => "Identical content",
                    _ => resource.Disposition.ToString()
                };
                yield return new("Packed file", resource.DisplayName, $"{archive.Provider}  ·  {archive.ArchiveName}  ·  Last scan · {outcome}  ·  ID {resource.ResourceHash}", Archive: archive.ArchiveName, Resource: resource.DisplayName, ResourceHash: resource.ResourceHash, Provider: archive.Provider);
            }
        }
    }
}

public partial class MainWindow
{
    private CancellationTokenSource? _searchCancellation;
    private bool _returnToSearch;
    private (string Query, string Scope, int Index)? _providerOrigin;
    private string? _focusMod;
    private int _searchLimit;
    private bool _settingSearch;
    private TabItem? _resultTab;
    private sealed record InvestigationOrigin(string Query, string View, string Area, string? First, string? Second, string[] Selection, double Top, double Left);
    private sealed record ArchiveView(string Find, string Mod, string File, bool ShowUnique, bool OnlyConflicts, Dictionary<string, string?> Selection, double ListTop, double TreeTop, bool Winners);
    private sealed record SearchOrigin(TabItem Tab, TabItem[] Back, InvestigationOrigin? Investigation, ArchiveView? Archives);
    private SearchOrigin? _searchOrigin;
    private SearchOrigin? _sharedArchiveOrigin;

    private ArchiveView CaptureArchiveView()
    {
        string query = ArchiveSearchTextBox.Text.Trim();
        Dictionary<string, string?> selected = new(StringComparer.OrdinalIgnoreCase);
        foreach (ArchiveRailItem item in ArchiveOrderListBox.SelectedItems)
        {
            bool providerMatch = !item.ArchiveName.Contains(query, StringComparison.OrdinalIgnoreCase) && item.Matches(query);
            selected[item.ArchiveName] = providerMatch ? item.Provider : null;
        }
        return new(ArchiveSearchTextBox.Text, ArchiveModFilterTextBox.Text, ArchiveFileFilterTextBox.Text,
            ShowNonConflictingFilesCheckBox.IsChecked == true, OnlyConflictingArchivesCheckBox.IsChecked == true,
            selected,
            _loadOrderScrollViewer?.VerticalOffset ?? 0, _conflictScrollViewer?.VerticalOffset ?? 0,
            WinnerChangesPanel.Visibility == Visibility.Visible);
    }

    private void RestoreArchiveView(ArchiveView view)
    {
        bool restoring = _restoringView;
        _restoringView = true;
        try
        {
            _archiveFilterTimer.Stop();
            ArchiveModFilterTextBox.Text = view.Mod;
            ArchiveFileFilterTextBox.Text = view.File;
            ShowNonConflictingFilesCheckBox.IsChecked = view.ShowUnique;
            OnlyConflictingArchivesCheckBox.IsChecked = view.OnlyConflicts;
            WinnerChangesPanel.Visibility = view.Winners && _workspace.HasPendingOrder && !_archiveNeedsRefresh ? Visibility.Visible : Visibility.Collapsed;
            string[] selected = view.Selection.Count == 0 ? [] : _archiveRailItems
                .Where(item => view.Selection.TryGetValue(item.ArchiveName, out string? provider)
                    && (provider is null || item.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)))
                .Select(item => item.ArchiveName).ToArray();
            SelectArchivesInLoadOrder(selected);
            RestoreArchiveFind(view.Find);
            _selectedArchiveNode = null;
            _selectedArchiveNames = selected;
            ApplyArchiveTreeFilter();
            int revision = _archiveFilterRevision;
            Dispatcher.BeginInvoke(() =>
            {
                if (_investigationClosed || revision != _archiveFilterRevision || !_selectedArchiveNames.SequenceEqual(selected, StringComparer.OrdinalIgnoreCase)) return;
                _loadOrderScrollViewer?.ScrollToVerticalOffset(view.ListTop);
                _conflictScrollViewer?.ScrollToVerticalOffset(view.TreeTop);
            }, DispatcherPriority.ContextIdle);
        }
        finally { _restoringView = restoring; }
    }

    private void RestoreSearchOrigin(SearchOrigin state)
    {
        _goingBack = true;
        try
        {
            _back.Clear();
            _back.AddRange(state.Back);
            NavigateTo(state.Tab);
        }
        finally { _goingBack = false; }
        if (state.Archives is not null)
        {
            RestoreArchiveView(state.Archives);
            ScheduleViewSave();
        }
        if (state.Investigation is not { } origin) return;
        _restoringView = true;
        try
        {
            QueueSearchTextBox.Text = origin.Query;
            SelectTag(QueueViewComboBox, origin.View);
            SelectTag(QueueSurfaceComboBox, origin.Area);
            QueueProviderComboBox.SelectedItem = origin.First;
            QueueOtherProviderComboBox.SelectedItem = origin.Second;
        }
        finally { _restoringView = false; }
        ApplyQueueFilter();
        HashSet<string> selected = origin.Selection.ToHashSet(StringComparer.Ordinal);
        WorkQueueDataGrid.SelectionChanged -= QueueSelectionChanged;
        try
        {
            WorkQueueDataGrid.SelectedItems.Clear();
            foreach (ConflictWorkItem item in WorkQueueDataGrid.Items)
                if (selected.Contains(item.EvidenceSha256)) WorkQueueDataGrid.SelectedItems.Add(item);
        }
        finally { WorkQueueDataGrid.SelectionChanged += QueueSelectionChanged; }
        PresentSelection();
        WorkQueueDataGrid.UpdateLayout();
        if (FindDescendant<ScrollViewer>(WorkQueueDataGrid) is { } scroll)
        {
            scroll.ScrollToVerticalOffset(origin.Top);
            scroll.ScrollToHorizontalOffset(origin.Left);
        }
        ScheduleViewSave();
    }

    private void OpenSearchClicked(object sender, RoutedEventArgs e) => ShowSearch(false);
    private void ExploreModsClicked(object sender, RoutedEventArgs e) => ShowSearch(true);
    private void ShowMod(string provider) => ShowSearch(false, provider);
    private void SearchAllClicked(object sender, RoutedEventArgs e) => ShowSearch(false);
    private void CloseSearchClicked(object sender, RoutedEventArgs e) => DismissSearch();

    private void SearchScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingSearch || GlobalSearch is null || SearchPanel.Visibility != Visibility.Visible) return;
        if (SelectedTag(SearchScope, "All") == "Mods")
        {
            _focusMod = null;
            _providerOrigin = null;
            SearchHeading.Text = "Explore a mod";
            SearchHint.Text = "Choose a provider to see recorded files and findings.";
        }
        else if (_focusMod is null)
        {
            SearchHeading.Text = "Search this scan";
            SearchHint.Text = "Filter results by type or search for a name, path, method or record.";
        }
        RunSearch();
        GlobalSearch.Focus();
    }

    private void ShowSearch(bool modsOnly, string? provider = null)
    {
        if (_receipt is null || _scanLocked || _archiveOperationLocked) return;
        if (SearchPanel.Visibility != Visibility.Visible)
        {
            InvestigationOrigin? investigation = null;
            _providerOrigin = null;
            _resultTab = null;
            if (InvestigateTab.IsSelected)
            {
                var scroll = FindDescendant<ScrollViewer>(WorkQueueDataGrid);
                investigation = new(QueueSearchTextBox.Text, SelectedTag(QueueViewComboBox, "Actionable"),
                    SelectedTag(QueueSurfaceComboBox, "All"), QueueProviderComboBox.SelectedItem as string, QueueOtherProviderComboBox.SelectedItem as string,
                    WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().Select(item => item.EvidenceSha256).ToArray(),
                    scroll?.VerticalOffset ?? 0, scroll?.HorizontalOffset ?? 0);
            }
            _searchOrigin = new((TabItem)MainTabControl.SelectedItem, [.. _back], investigation, ArchiveTab.IsSelected ? CaptureArchiveView() : null);
        }
        _returnToSearch = false;
        _focusMod = provider;
        if (provider is null) _providerOrigin = null;
        _settingSearch = true;
        SelectTag(SearchScope, modsOnly ? "Mods" : "All");
        GlobalSearch.Clear();
        _settingSearch = false;
        SearchPanel.Visibility = Visibility.Visible;
        MainTabControl.Visibility = Visibility.Hidden;
        SearchHeading.Text = provider ?? (modsOnly ? "Explore a mod" : "Search this scan");
        SearchHint.Text = provider is not null ? "Recorded evidence only. Choose a finding or archive to inspect the contributors."
            : modsOnly ? "Find an active provider by name to see its recorded effects."
            : "Search for a mod, filename, resource path, method, record or diagnostic. Use Investigate to filter by a pair of mods.";
        UpdateShell();
        GlobalSearch.Focus();
        RunSearch();
    }

    private void CloseSearch()
    {
        _searchCancellation?.Cancel();
        SearchPanel.Visibility = Visibility.Collapsed;
        MainTabControl.Visibility = Visibility.Visible;
        UpdateShell();
    }

    private void DismissSearch()
    {
        CloseSearch();
        if (_resultTab is not null && _searchOrigin is not null) RestoreSearchOrigin(_searchOrigin);
        _searchOrigin = null;
        _resultTab = null;
        _returnToSearch = false;
        UpdateShell();
    }

    private bool ReturnToSearch()
    {
        if (SearchPanel.Visibility == Visibility.Visible)
        {
            if (_providerOrigin is { } origin)
            {
                _providerOrigin = null;
                _focusMod = null;
                _settingSearch = true;
                GlobalSearch.Text = origin.Query;
                SelectTag(SearchScope, origin.Scope);
                _settingSearch = false;
                SearchHeading.Text = "Search this scan";
                SearchHint.Text = "Choose a mod or open an individual result.";
                RunSearch(restoreIndex: origin.Index);
            }
            else DismissSearch();
            return true;
        }
        if (!_returnToSearch || MainTabControl.SelectedItem != _resultTab)
        {
            if (!ArchiveTab.IsSelected || _sharedArchiveOrigin is not { } origin) return false;
            _sharedArchiveOrigin = null;
            RestoreSearchOrigin(origin);
            UpdateShell();
            return true;
        }
        _returnToSearch = false;
        MainTabControl.Visibility = Visibility.Hidden;
        SearchPanel.Visibility = Visibility.Visible;
        SearchResults.Focus();
        return true;
    }

    private void RefreshSearchFindings()
    {
        if (SearchResults.ItemsSource is not ScanMatch[] matches || !matches.Any(match => match.Finding is not null)) return;
        var current = _workItems.ToLookup(item => (item.Surface, item.Target, item.EvidenceSha256));
        int selected = SearchResults.SelectedIndex;
        var scroll = FindDescendant<ScrollViewer>(SearchResults);
        double offset = scroll?.VerticalOffset ?? 0;
        for (int i = 0; i < matches.Length; i++)
        {
            if (matches[i].Finding is not { } old) continue;
            var item = current[(old.Surface, old.Target, old.EvidenceSha256)].FirstOrDefault();
            if (item is not null) matches[i] = ScanMatch.FromFinding(item, matches[i].Title);
        }
        SearchResults.Items.Refresh();
        SearchResults.SelectedIndex = selected;
        scroll?.ScrollToVerticalOffset(offset);
    }

    private void ResetSearch()
    {
        _searchOrigin = null;
        _sharedArchiveOrigin = null;
        _returnToSearch = false;
        _resultTab = null;
        _focusMod = null;
        _providerOrigin = null;
        SearchResults.ItemsSource = null;
        CloseSearch();
    }

    private void GlobalSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingSearch && SearchPanel.Visibility == Visibility.Visible) RunSearch();
    }

    private void MoreResultsClicked(object sender, RoutedEventArgs e) => RunSearch(true);

    private async void RunSearch(bool more = false, int restoreIndex = 0)
    {
        if (_receipt is not { } scan) return;
        _searchCancellation?.Cancel();
        using CancellationTokenSource pending = new();
        _searchCancellation = pending;
        string query = GlobalSearch.Text.Trim();
        string? provider = _focusMod;
        string scope = SelectedTag(SearchScope, "All");
        ConflictWorkItem[] queue = _workItems;
        int limit = _searchLimit = more ? _searchLimit + 200 : Math.Max(200, restoreIndex + 1);
        int start = more ? SearchResults.Items.Count : restoreIndex;
        SearchResults.ItemsSource = null;
        OpenSearchResult.IsEnabled = false;
        MoreSearchResults.Visibility = Visibility.Collapsed;
        SearchCount.Text = "Searching…";
        try
        {
            if (query.Length > 0 && !more) await Task.Delay(150, pending.Token);
            ScanMatch[] matches = await Task.Run(() => ScanSearch.Find(scan, queue, query, provider, scope, pending.Token).Take(limit + 1).ToArray(), pending.Token);
            if (pending.IsCancellationRequested || !ReferenceEquals(scan, _receipt) || _investigationClosed) return;
            bool hasMore = matches.Length > limit;
            SearchResults.ItemsSource = hasMore ? matches[..limit] : matches;
            if (!ReferenceEquals(queue, _workItems)) RefreshSearchFindings();
            OpenSearchResult.IsEnabled = matches.Length > 0;
            if (matches.Length > 0)
            {
                SearchResults.SelectedIndex = Math.Min(start, SearchResults.Items.Count - 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
            }
            MoreSearchResults.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
            SearchCount.Text = matches.Length == 0 && provider is not null && query.Length == 0 && scope == "All" ? "No findings or archives recorded for this provider. Check coverage for missing inputs."
                : matches.Length == 0 ? "No matches in this view. Try another type or clear the search."
                : hasMore ? $"Showing the first {limit:N0} matches. Choose a result type or load more." : $"Matches · {matches.Length:N0}";
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!pending.IsCancellationRequested) ShowError("search", exception);
        }
        finally { if (ReferenceEquals(pending, _searchCancellation)) _searchCancellation = null; }
    }

    private void SearchSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OpenSearchResult is null) return;
        OpenSearchResult.Content = SearchResults.SelectedItem is ScanMatch { File: not null } ? "Show in folder" : "Open result   ↵";
    }

    private void OpenResultClicked(object sender, RoutedEventArgs e) => OpenSelectedSearchResult();
    private void SearchResultDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem) OpenSelectedSearchResult();
    }

    private void OpenSelectedSearchResult()
    {
        if (_scanLocked || _archiveOperationLocked || SearchResults.SelectedItem is not ScanMatch match) return;
        if (match.File is not null)
        {
            Execute("show-provider-file", () => SourceFileActions.ShowInFolder(match.File));
            return;
        }
        if (match.Mod is not null)
        {
            _providerOrigin = (GlobalSearch.Text, SelectedTag(SearchScope, "All"), SearchResults.SelectedIndex);
            ShowMod(match.Mod);
            return;
        }
        if (match.ResourceHash is { } hash)
        {
            OpenResourceDetails(hash, match.Archive, match.Provider);
            return;
        }
        CloseSearch();
        if (match.Finding is not null) OpenInvestigation("All", item: match.Finding);
        else
        {
            if (_searchOrigin is { Archives: null } origin)
                _searchOrigin = origin with { Archives = CaptureArchiveView() };
            OpenArchiveResult(match.Archive);
        }
        _resultTab = MainTabControl.SelectedItem as TabItem;
        _returnToSearch = true;
        UpdateShell();
    }

    private void OpenArchiveResult(string? archive, bool rememberOrigin = false)
    {
        if (archive is null || rememberOrigin)
            _sharedArchiveOrigin ??= new((TabItem)MainTabControl.SelectedItem, [.. _back], null, CaptureArchiveView());
        NavigateTo(ArchiveTab);
        WinnerChangesPanel.Visibility = Visibility.Collapsed;
        RestoreArchiveFind(string.Empty);
        OnlyConflictingArchivesCheckBox.IsChecked = false;
        ShowNonConflictingFilesCheckBox.IsChecked = archive is not null;
        ArchiveModFilterTextBox.Text = archive ?? string.Empty;
        ArchiveFileFilterTextBox.Text = string.Empty;
        _archiveFilterTimer.Stop();
        if (archive is not null)
        {
            _selectedArchiveNode = null;
            _selectedArchiveNames = [archive];
            SelectArchiveInLoadOrder(archive);
        }
        ApplyArchiveTreeFilter();
        UpdateShell();
    }
}
