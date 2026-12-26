using ConflictStudio.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private ResourceConflict[]? _indexedConflicts;
    private ArchiveCompetition? _competition;
    private ArchiveCompetitor[] _competitors = [];
    private ArchiveRailItem[] _inspectionSelection = [];
    private FrameworkElement? _inspectionFocus;
    private FrameworkElement? _fileFocus;
    private bool _bindingPairs;
    private ulong? _selectedResource;

    private void SelectionActionClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedResource is { } hash) OpenResourceDetails(hash);
        else if (SelectionAction.Tag is "Unlisted") FocusArchiveLoadOrderClicked(sender, e);
        else if (SelectionAction.Tag is string scope) OpenInvestigation(scope);
        else ShowCoverageClicked(sender, e);
    }

    private void SetSelectionAction(string? label, string? scope = null, ulong? hash = null)
    {
        _selectedResource = hash;
        SelectionAction.Content = label;
        SelectionAction.Tag = scope;
        SelectionAction.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private ArchiveCompetition Competition
    {
        get
        {
            if (_competition is null || !ReferenceEquals(_indexedConflicts, _receipt?.ResourceConflicts))
            {
                _indexedConflicts = _receipt?.ResourceConflicts;
                _competition = new ArchiveCompetition(_indexedConflicts ?? []);
            }
            return _competition;
        }
    }

    private ResourceConflict? ScannedResource(ulong hash) => Competition.Find(hash);

    private IReadOnlyList<ResourceConflict> CurrentFiles(IReadOnlyList<ResourceConflict> scanned)
    {
        if (!InspectingPreview || _receipt is null || scanned.Count == 0) return scanned;
        string[] order = ArchiveOverviewProjection.ComposeCombinedOrder(_workspace.ProposedOrder, _receipt.ArchiveOrder);
        return ResourceConflictAnalyzer.Analyze(scanned.SelectMany(file => file.Providers).ToArray(), order, _receipt.ArchiveFailures, unlistedArchives: _workspace.ProposedUnlisted);
    }

    private bool InspectingPreview => !_archiveNeedsRefresh && !_archivePreviewUnavailable && _previewingArchiveOrder && _workspace.HasPendingOrder;

    private string InspectorCaption() => _archiveNeedsRefresh ? "Earlier scan · retry scan for the current order"
        : _archivePreviewUnavailable ? "Last scan · preview unavailable" : InspectingPreview ? "Preview · not saved" : "Last scan";

    private void ShowInspector()
    {
        if (ArchiveInspector.IsVisible) return;
        _inspectionFocus = Keyboard.FocusedElement as FrameworkElement;
        ArchiveInspector.Visibility = Visibility.Visible;
        InspectorBack.Focus();
    }

    private void CloseInspector()
    {
        if (ArchiveInspector.Visibility != Visibility.Visible) return;
        ArchiveInspector.Visibility = Visibility.Collapsed;
        _bindingPairs = true;
        Competitors.ItemsSource = null;
        InspectedArchive.ItemsSource = null;
        PairFiles.ItemsSource = null;
        ResourceSources.ItemsSource = null;
        _competitors = [];
        _inspectionSelection = [];
        _bindingPairs = false;
        _fileFocus = null;
        if (_inspectionFocus?.IsVisible == true) _inspectionFocus.Focus();
        _inspectionFocus = null;
    }

    private void InspectorBackClicked(object sender, RoutedEventArgs e)
    {
        if (ResourcePanel.IsVisible && _inspectionSelection.Length > 0)
        {
            ResourcePanel.Visibility = Visibility.Collapsed;
            ResourceSources.ItemsSource = null;
            CompetitorPanel.Visibility = Visibility.Visible;
            InspectorTitle.Text = "Compare archives";
            InspectorMode.Text = InspectorCaption();
            _fileFocus?.Focus();
            _fileFocus = null;
        }
        else CloseInspector();
    }

    private sealed record FileSupplier(string Provider, string ArchiveName, string Scan, string Preview);

    private static bool IsRecordedFile(ArchiveResourceOutcome file) => file.ResourceHash != 0
        || file.Disposition != ArchiveResourceDisposition.Unresolved || !file.DisplayName.StartsWith("Archive unreadable:", StringComparison.Ordinal);

    private void OpenResourceDetails(ulong hash, string? archive = null, string? provider = null)
    {
        if (_receipt is null || _scanLocked || _archiveOperationLocked) return;
        var scanned = ScannedResource(hash);
        var proposed = scanned is null ? null : CurrentFiles([scanned])[0];
        List<FileSupplier> rows = [];
        string? name = scanned?.DisplayName;
        string? single = null;
        if (scanned is not null)
        {
            foreach (var source in scanned.Providers)
                rows.Add(new(source.Provider, source.ArchiveName, FileRole(scanned, source), FileRole(proposed, source)));
        }
        else
        {
            foreach (var summary in _receipt.ArchiveSummaries ?? [])
            {
                var file = summary.Unique.Concat(summary.Unresolved).Concat(summary.Winning).Concat(summary.Losing)
                    .FirstOrDefault(value => value.ResourceHash == hash && IsRecordedFile(value));
                if (file is null) continue;
                name ??= file.DisplayName;
                single = file.Disposition == ArchiveResourceDisposition.Unresolved ? "Unresolved" : "Only known copy";
                rows.Add(new(summary.Provider, summary.ArchiveName, single, "Not compared"));
            }
        }
        _fileFocus = Keyboard.FocusedElement as FrameworkElement;
        CompetitorPanel.Visibility = Visibility.Collapsed;
        ResourcePanel.Visibility = Visibility.Visible;
        InspectorMode.Text = InspectorCaption();
        InspectorTitle.Text = name ?? "File unavailable in the current scan";
        ResourceIdentity.Text = $"Resource {hash}  ·  {rows.Count:N0} known supplier{(rows.Count == 1 ? "" : "s")}"
            + (scanned?.Providers.All(item => item.PathConfidence == ResourcePathConfidence.Unresolved) == true
                ? "  ·  No filename available. This number identifies the same file across archives." : "");
        ResourceWinners.Text = scanned is null ? single ?? "No current supplier was recorded."
            : $"Last scan · {scanned.EngineWinnerArchive}" + (InspectingPreview ? $"     Preview · {proposed?.EngineWinnerArchive ?? "Unknown"}" : "");
        SourcePreviewColumn.Visibility = InspectingPreview ? Visibility.Visible : Visibility.Collapsed;
        ResourceSources.ItemsSource = rows;
        ShowInspector();
        var target = rows.FirstOrDefault(row => row.ArchiveName.Equals(archive, StringComparison.OrdinalIgnoreCase))
            ?? rows.FirstOrDefault(row => row.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));
        if (target is not null)
        {
            ResourceSources.SelectedItem = target;
            ResourceSources.ScrollIntoView(target);
        }
        InspectorBack.Focus();
    }

    private static string FileRole(ResourceConflict? file, ResourceProvider source)
    {
        if (file is null || file.Kind == ResourceConflictKind.Unresolved) return "Unresolved";
        var winner = file.Providers.FirstOrDefault(item => item.ArchiveName.Equals(file.EngineWinnerArchive, StringComparison.OrdinalIgnoreCase));
        if (winner is null) return "See winning mod";
        if (source.ArchiveName.Equals(winner.ArchiveName, StringComparison.OrdinalIgnoreCase)) return "Wins";
        return ResourcePayloadIdentity.Compare(winner, source) switch
        {
            ArchivePayloadRelation.Identical => "Identical to winner",
            ArchivePayloadRelation.Different => "Replaced",
            _ => "Content unknown"
        };
    }

    private void CompareArchivesClicked(object sender, RoutedEventArgs e)
    {
        if (_receipt is null || _scanLocked || _archiveOperationLocked) return;
        _inspectionSelection = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().OrderBy(item => item.Position).ToArray();
        if (_inspectionSelection.Length == 0) return;
        _bindingPairs = true;
        InspectedArchive.ItemsSource = _inspectionSelection.Select(row => row.ArchiveName).ToArray();
        InspectedArchive.SelectedItem = (_inspectionSelection.FirstOrDefault(row => Competition.HasFiles(row.ArchiveName)) ?? _inspectionSelection[0]).ArchiveName;
        CompetitorFilter.Clear();
        PairScope.SelectedIndex = 0;
        _bindingPairs = false;
        InspectorTitle.Text = "Compare archives";
        CompetitorPanel.Visibility = Visibility.Visible;
        ResourcePanel.Visibility = Visibility.Collapsed;
        ShowInspector();
        BindCompetitors(null);
        CompetitorFilter.Focus();
    }

    private void InspectedArchiveChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingPairs || InspectedArchive.SelectedItem is null) return;
        CompetitorFilter.Clear();
        PairScope.SelectedIndex = 0;
        BindCompetitors(null);
    }

    private void BindCompetitors(string? retain)
    {
        if (InspectedArchive.SelectedItem is not string name) return;
        var item = _inspectionSelection.First(row => row.ArchiveName == name);
        InspectorMode.Text = InspectorCaption();
        PairPreviewColumn.Visibility = InspectingPreview ? Visibility.Visible : Visibility.Collapsed;
        InspectionScope.Text = _inspectionSelection.Length == 1 ? $"Inspecting {item.Provider}. Moves affect this whole archive."
            : $"Inspecting {item.Provider}. Moves affect all {_inspectionSelection.Length:N0} selected archives in their current order.";
        string[] unlisted = InspectingPreview ? _workspace.ProposedUnlisted : _receipt?.ArchiveOrderEvidence?.UnlistedArchives ?? [];
        _competitors = Competition.Compare(item.ArchiveName, CurrentFiles(Competition.Files(item.ArchiveName)), unlisted);
        FilterCompetitors(retain);
    }

    private void CompetitorFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (!_bindingPairs) FilterCompetitors(null);
    }

    private void FilterCompetitors(string? retain)
    {
        string query = CompetitorFilter.Text.Trim();
        var matches = query.Length == 0 ? _competitors : _competitors.Where(row =>
            row.Archive.Contains(query, StringComparison.OrdinalIgnoreCase) || row.Provider.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        CompetitorCount.Text = $"Find a competing mod or archive · {matches.Length:N0} of {_competitors.Length:N0}";
        _bindingPairs = true;
        Competitors.ItemsSource = matches;
        Competitors.SelectedItem = matches.FirstOrDefault(row => row.Archive == retain) ?? matches.FirstOrDefault();
        _bindingPairs = false;
        ShowPair();
    }

    private void CompetitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_bindingPairs) ShowPair();
    }

    private void PairScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_bindingPairs && PairFiles is not null) ShowPair();
    }

    private void ShowPair()
    {
        var other = Competitors.SelectedItem as ArchiveCompetitor;
        if (InspectedArchive.SelectedItem is not string inspected) return;
        var all = other?.Files ?? [];
        var shown = Enum.TryParse<PairResult>(SelectedTag(PairScope, "All"), out var result) ? all.Where(file => file.Result == result).ToArray() : all;
        PairFiles.ItemsSource = shown;
        PairFiles.SelectedItem = shown.FirstOrDefault();
        InspectFile.IsEnabled = shown.Length > 0;
        PairCount.Text = $"{shown.Length:N0} of {all.Length:N0} file{(all.Length == 1 ? "" : "s")}";
        ReviewAllChanges.IsEnabled = !_archiveNeedsRefresh && _workspace.HasPendingOrder;
        bool regular = other is not null && !other.Archive.StartsWith("REDmod/", StringComparison.OrdinalIgnoreCase) && !_inspectionSelection.Any(row => row.IsRedmod);
        bool self = other is not null && _inspectionSelection.Any(row => row.ArchiveName.Equals(other.Archive, StringComparison.OrdinalIgnoreCase));
        PreviewAbove.IsEnabled = PreviewBelow.IsEnabled = regular && !self && !_archiveNeedsRefresh && !_archivePreviewUnavailable && _workspace.SaveRestriction is null;
        if (other is null)
        {
            CompetitorEffect.Text = _competitors.Length == 0 ? "No shared files were recorded for this archive." : "No matching competitor. Try another mod or archive name.";
            return;
        }
        int wins = all.Count(file => file.Winner.Equals(inspected, StringComparison.OrdinalIgnoreCase));
        int losses = all.Count(file => file.Winner.Equals(other.Archive, StringComparison.OrdinalIgnoreCase));
        int unknown = all.Count(file => file.Winner.Equals("unresolved", StringComparison.OrdinalIgnoreCase));
        int third = all.Length - wins - losses - unknown;
        string effect = all.Length == 1
            ? unknown > 0 ? "The winner of this file is unknown."
                : third > 0 ? $"Another supplier wins this file · {all[0].Winner}." : $"{all[0].Winner} wins this file."
            : $"Across all {all.Length:N0} shared files, {inspected} wins {wins:N0} and {other.Archive} wins {losses:N0}.";
        if (all.Length > 1 && third > 0) effect += $" Other suppliers win {third:N0}. Check the winner column before moving.";
        if (all.Length > 1 && unknown > 0) effect += $" Unknown winners · {unknown:N0}.";
        if (other.UnlistedPair) effect += " Both archives are missing from the order list. Their relative priority is unknown.";
        if (_workspace.HasPendingOrder) effect += $" Changed winners in the full preview · {_workspace.WinnerDeltas.Count:N0}.";
        effect += !regular ? " REDmods are ordered through deployment." : self ? " The destination is already selected."
            : _archiveNeedsRefresh || _archivePreviewUnavailable ? " Return to the scan to resolve the warning."
            : _workspace.SaveRestriction is { } restriction ? " " + restriction
            : other.Identical == all.Length ? " These copies are identical. Reordering them offers no content benefit here."
            : other.UnlistedPair ? " Preview an explicit order to set their priority."
            : unknown > 0 ? " Check scan coverage before deciding."
            : " If the preferred copy already wins, leave the order alone.";
        CompetitorEffect.Text = effect;
    }

    private void PreviewRelativeClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } || Competitors.SelectedItem is not ArchiveCompetitor target || _receipt is null
            || _archiveNeedsRefresh || RejectArchiveMutationWhileBusy("archive-move")) return;
        string[] moved = _inspectionSelection.Select(item => item.ArchiveName).ToArray();
        if (!moved.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().Select(row => row.ArchiveName))) return;
        Execute("archive-move", () =>
        {
            if (!MoveArchiveOrder(moved, target.Archive, sender == PreviewAbove ? ArchivePlacement.Before : ArchivePlacement.After))
            {
                CompetitorEffect.Text = "The selection is already in that position.";
                return;
            }
            RefreshArchiveRail();
            SelectArchivesInLoadOrder(moved);
            SetOverviewSelection(moved);
            ShowProposalStatus();
            BindCompetitors(target.Archive);
        });
        if (ErrorTextBlock.Visibility == Visibility.Visible) CloseInspector();
    }

    private void InspectFileClicked(object sender, RoutedEventArgs e)
    {
        if (PairFiles.SelectedItem is SharedFile file) OpenResourceDetails(file.Hash);
    }

    private void InspectFileKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        InspectFileClicked(sender, e);
    }

    private void ReviewAllChangesClicked(object sender, RoutedEventArgs e)
    {
        CloseInspector();
        if (WinnerChangesPanel.Visibility != Visibility.Visible) ToggleWinnerChanges(sender, e);
    }
}
