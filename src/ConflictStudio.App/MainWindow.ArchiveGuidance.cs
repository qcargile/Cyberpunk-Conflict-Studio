using ConflictStudio.Core;
using System.Windows;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private void PresentArchiveStart()
    {
        if (_receipt is not { } scan) return;
        if (_archiveNeedsRefresh)
        {
            OrderRule.Text = "Retry scan";
            if (_selectedArchiveNames.Length == 0)
            {
                SetSelectionAction(null);
                ArchiveSelectedTitleTextBlock.Text = "These results are from the earlier scan";
                ArchiveSelectedMeaningTextBlock.Text = "Retry the scan before deciding which archive should win.";
            }
            return;
        }
        var evidence = scan.ArchiveOrderEvidence;
        bool uncertain = evidence?.Kind == ArchiveOrderEvidenceKind.Unresolved || scan.ArchiveFailures.Length > 0 || !scan.DeploymentFresh;
        OrderRule.Text = uncertain ? "Check order" : scan.EditableArchiveOrderEvidence?.Mo2Priority?.LaunchOrder is not null ? "MO2 at launch"
            : evidence?.UnlistedArchives.Length > 0 ? "Partial order" : "Higher wins";
        if (_selectedArchiveNames.Length != 0) return;
        SetSelectionAction(null);
        if (uncertain)
        {
            ArchiveSelectedTitleTextBlock.Text = "Some archive winners are uncertain";
            ArchiveSelectedMeaningTextBlock.Text = scan.ArchiveFailures.Length > 0
                ? $"Studio couldn't read {scan.ArchiveFailures[0].ArchiveName}. Check the scan details before changing priority."
                : evidence?.Message ?? "Check the active profile before changing priority.";
            SetSelectionAction("Scan details");
            return;
        }
        if (ArchiveModFilterTextBox.Text.Length > 0 || ArchiveFileFilterTextBox.Text.Length > 0 || OnlyConflictingArchivesCheckBox.IsChecked == true)
        {
            bool any = _archiveTree.VisibleArchives.Count != 0;
            ArchiveSelectedTitleTextBlock.Text = any ? "Filtered results" : "No matching files";
            ArchiveSelectedMeaningTextBlock.Text = any ? "Select an archive to see which mod supplies each shared file." : "Clear or change the filters to see other files.";
            return;
        }
        if (!_previewingArchiveOrder && scan.ResourceConflicts.Any(file => file.Kind == ResourceConflictKind.Unresolved))
        {
            ArchiveSelectedTitleTextBlock.Text = "Some shared files have no verified winner";
            ArchiveSelectedMeaningTextBlock.Text = evidence?.UnlistedArchives.Length > 0
                ? "The saved list leaves out archives that share files. Review their positions before saving."
                : "Select a shared file to inspect its suppliers. Studio couldn't establish which copy wins.";
            if (evidence?.UnlistedArchives.Length > 0) SetSelectionAction("Review additions", "Unlisted");
            return;
        }
        var counts = CodeCaseWorkspace.Counts(_workItems);
        int conflicts = counts.ProvenConflicts;
        int review = counts.NeedsDecision;
        if (conflicts > 0)
        {
            ArchiveSelectedTitleTextBlock.Text = conflicts == 1 ? "1 confirmed conflict" : $"{conflicts:N0} confirmed conflicts";
            ArchiveSelectedMeaningTextBlock.Text = "Review the affected mods in Investigate. Rearranging archives alone may not resolve a code or loose file conflict.";
            SetSelectionAction("Investigate", "Proven");
            return;
        }
        if (review > 0) SetSelectionAction("Needs review", "NeedsDecision");
        if (scan.ArchiveOrder.Length == 0)
        {
            ArchiveSelectedTitleTextBlock.Text = "No archives in this scan";
            ArchiveSelectedMeaningTextBlock.Text = "Some mods only change scripts or settings. Check Investigate for those changes.";
            if (review == 0) SetSelectionAction("Investigate", "All");
            return;
        }
        ArchiveSelectedTitleTextBlock.Text = $"{scan.ArchiveOrder.Length:N0} archive{(scan.ArchiveOrder.Length == 1 ? "" : "s")} · {scan.ResourceConflicts.Length:N0} shared file{(scan.ResourceConflicts.Length == 1 ? "" : "s")}";
        ArchiveSelectedMeaningTextBlock.Text = scan.ResourceConflicts.Length == 0
            ? "No shared archive files were found. There’s no need to rearrange these archives."
            : scan.ResourceConflicts.All(file => file.Kind == ResourceConflictKind.Redundant)
            ? "The shared copies are identical. Changing their order won’t change their content."
            : "Sharing files is normal. Select an archive to see which mod wins. Leave the order alone if it already gives you the version you want.";
    }

    private void PresentArchiveSelection(ArchiveConflictNode node)
    {
        _selectedArchiveNode = node;
        OpenSelectedArchiveButton.IsEnabled = true;
        ArchiveSelectedTitleTextBlock.Text = $"{node.ArchiveName}  ·  {node.Provider}";
        ArchiveSelectedTechnicalTextBlock.Text = $"Load position: {node.OrderPosition}\nPhysical archive: {node.PhysicalPath ?? "unavailable"}";
        SetSelectionAction(null);
        var files = CurrentFiles(Competition.Files(node.ArchiveName));
        if (files.Count == 0)
        {
            ArchiveSelectedMeaningTextBlock.Text = node.UnknownCount > 0 || _receipt?.ArchiveFailures.Length > 0
                ? "This scan could not establish every overlap. Check scan coverage for details."
                : "No other scanned archive supplies these files. Moving this archive has no known benefit.";
            return;
        }
        int wins = 0, same = 0, unknown = 0;
        Dictionary<string, int> suppliers = new(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file.Kind == ResourceConflictKind.Unresolved) { unknown++; continue; }
            if (file.Kind == ResourceConflictKind.Redundant) { same++; continue; }
            var source = file.Providers.First(value => value.ArchiveName.Equals(node.ArchiveName, StringComparison.OrdinalIgnoreCase));
            var winner = file.Providers.FirstOrDefault(value => value.ArchiveName.Equals(file.EngineWinnerArchive, StringComparison.OrdinalIgnoreCase));
            if (winner is null) { unknown++; continue; }
            if (source == winner) { wins++; continue; }
            if (ResourcePayloadIdentity.Compare(winner, source) == ArchivePayloadRelation.Identical) { same++; continue; }
            suppliers[winner.Provider] = suppliers.GetValueOrDefault(winner.Provider) + 1;
        }
        List<string> parts = [];
        if (wins > 0) parts.Add($"This archive wins {wins:N0}.");
        if (suppliers.Count > 0)
        {
            var top = suppliers.MaxBy(pair => pair.Value);
            parts.Add($"{top.Key} supplies {top.Value:N0} shared file{(top.Value == 1 ? "" : "s")} instead." + (suppliers.Count > 1 ? $" Other mods supply {suppliers.Values.Sum() - top.Value:N0} more." : ""));
        }
        if (same > 0) parts.Add(same == 1 ? "One file matches the winning copy." : $"{same:N0} files match their winning copies.");
        if (unknown > 0) parts.Add($"{unknown:N0} uncertain.");
        if (same == files.Count) parts.Add("Reordering identical copies won’t change these files.");
        else if (suppliers.Count > 0) parts.Add("The rest of this mod can still work.");
        else if (unknown == 0) parts.Add("Keep this order if you prefer these files.");
        ArchiveSelectedMeaningTextBlock.Text = string.Join(" ", parts);
    }

    private void PresentMultipleArchives(string[] selected)
    {
        _selectedArchiveNode = null;
        OpenSelectedArchiveButton.IsEnabled = false;
        SetSelectionAction(null);
        ArchiveSelectedTitleTextBlock.Text = $"{selected.Length:N0} archives selected";
        ArchiveSelectedMeaningTextBlock.Text = selected.Any(name => name.StartsWith("REDmod/", StringComparison.OrdinalIgnoreCase))
            ? "This selection includes a REDmod. Select only regular archives to move them together."
            : "Moving this group keeps its internal order. Compare mods to inspect one archive without changing the selection.";
        ArchiveSelectedTechnicalTextBlock.Text = string.Empty;
    }
}
