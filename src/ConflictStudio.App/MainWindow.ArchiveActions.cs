using ConflictStudio.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private bool _archiveNeedsRefresh;
    private DiagnosticAction? _archiveOperationReport;

    private void PresentLegacySource(ArchiveOrderEvidence order, bool reliable, bool maintenance)
    {
        if (_receipt is null) return;
        var inherited = _workspace.Inheritance;
        bool available = reliable && (_workspace.CanCreateOrder || inherited is not null);
        PersistOrderButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        PersistOrderButton.Content = inherited is null ? "Create custom order" : inherited.Evidence.SourcePath is null ? "Return to default" : "Use inherited order";
        PersistOrderButton.ToolTip = inherited is null
            ? "Preview saving this order even if no archives have moved."
            : "Preview removing the current override. Apply only after checking which file will take over.";
        List<string> details = [];
        if (order.SourcePath is not null) details.Add($"Active archive list · {order.SourcePath}");
        details.AddRange(order.ShadowedSources.Select(path => $"Lower priority · {path}"));
        details.AddRange(order.InactiveSources.Select(path => $"Inactive mapping · {path}"));
        if (order.Mo2MappingNotice is not null) details.Add(order.Mo2MappingNotice);
        if (order.InheritedOrder?.Evidence is { Kind: ArchiveOrderEvidenceKind.Unresolved } lower)
            details.Add($"Cannot remove this override until the inherited list is readable and valid. {lower.Message}");
        details.Add(_workspace.WriteDestination);
        if (_receipt.ManagerKind == ModManagerKind.Manual)
            details.Add(@"Keep regular archives in archive\pc\mod. Save a custom modlist.txt to set precedence. Return to default removes that file after preview. REDmods stay separate.");
        if (_receipt.ManagerKind == ModManagerKind.Vortex)
            details.Add("Vortex saves the deployed list through the extension. The manager may display new archives in different positions. Resetting its order to default can remove the list.");
        OrderOriginDetails.Text = string.Join(Environment.NewLine, details);
        ArchiveOrderDetailsExpander.Visibility = Visibility.Visible;
        if (!reliable) return;
        bool filename = order.Kind == ArchiveOrderEvidenceKind.FilenameFallback;
        if (!maintenance)
        {
            ArchiveOrderEvidenceTitleTextBlock.Text = filename ? "Game default · filename order"
                : order.Provider == "Profile archive order" ? "Profile-specific archive order" : $"Archive list · {order.Provider ?? "modlist.txt"}";
            ArchiveOrderEvidenceTextBlock.Text = filename ? "No active modlist.txt. Earlier filenames win shared files." : "The first listed archive supplying a file wins.";
            if (_receipt.EditableArchiveOrder?.Length == 0) ArchiveOrderEvidenceTextBlock.Text = "No regular archives were found. REDmods have a separate order.";
        }
        else if (order.UnlistedArchives.Length > 0 && order.UnlistedArchives.Length == _receipt.EditableArchiveOrder?.Length)
        {
            ArchiveOrderEvidenceTitleTextBlock.Text = "No active entries in modlist.txt";
            ArchiveOrderEvidenceTextBlock.Text = "Showing filename order. Review the list before filling it with the active archives.";
        }
        if (order.Mo2Priority?.LaunchOrder is not null)
        {
            ArchiveOrderEvidenceTitleTextBlock.Text = "MO2 controls the next launch";
            ArchiveOrderEvidenceTextBlock.Text = "Showing the scanned order. Expand MO2 priority to see what happens at launch. Turn off enforcement in MO2 to save a custom list.";
        }
        else if (_workspace.SaveRestriction is { } blocked) ArchiveOrderEvidenceTextBlock.Text = blocked;
    }

    private void IncludeRecoveryAction(bool afterSave = false)
    {
        if ((_archiveNeedsRefresh || afterSave) && _archiveOperationReport is { } action && !_sessionActions.Contains(action))
            _sessionActions.Insert(0, action);
    }

    private void ClearArchiveOutcome()
    {
        PersistOrderButton.Visibility = Visibility.Collapsed;
        OrderOriginDetails.Text = "";
        _archiveNeedsRefresh = false;
        _archiveOperationReport = null;
        ArchiveOutcome.Visibility = Visibility.Collapsed;
        WinnerChangesPanel.Visibility = Visibility.Collapsed;
        RetryArchiveScanButton.Visibility = Visibility.Collapsed;
        ArchiveMovePane.IsEnabled = true;
        UndoArchiveOrderButton.IsEnabled = true;
        MoveArchiveExpander.IsExpanded = false;
        ArchiveDestination.Clear();
        DestinationMatch.Text = "";
    }

    private void ShowArchiveOutcome(string message, bool needsRefresh)
    {
        _archiveNeedsRefresh = needsRefresh;
        ArchiveMovePane.IsEnabled = !needsRefresh;
        WinnerChangesPanel.Visibility = Visibility.Collapsed;
        RetryArchiveScanButton.Visibility = needsRefresh ? Visibility.Visible : Visibility.Collapsed;
        ArchiveOutcome.Text = message;
        ArchiveOutcome.Visibility = Visibility.Visible;
        if (needsRefresh && _receipt is not null)
        {
            CloseInspector();
            _previewingArchiveOrder = false;
            _archivePreviewUnavailable = false;
            _archiveTree.Load(_receipt.ArchiveSummaries ?? []);
            RefreshArchiveRail();
            ApplyArchiveTreeFilter();
            ArchiveOrderEvidenceTitleTextBlock.Text = "Earlier scan · refresh needed";
            ArchiveOrderEvidenceTextBlock.Text = "Retry the scan to see the current order. Retrying does not write to your files.";
            ArchiveOrderEvidenceTextBlock.Visibility = Visibility.Visible;
        }
        WorkspaceStatusTextBlock.Text = message;
        UpdateShell();
    }

    private async Task<bool> RunArchiveChangeAsync(bool undo, bool closing = false)
    {
        string operation = undo ? "archive-undo" : closing ? "archive-order-close" : "archive-apply";
        if (RejectArchiveMutationWhileBusy(operation)) return false;
        if (undo)
        {
            if (!_workspace.CanUndo || !UndoArchiveOrderButton.IsEnabled) return false;
            if (_workspace.HasPendingOrder && MessageBox.Show(this, "Discard the pending preview and undo the last applied order?", "Undo archive order", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        }
        else if (_archiveNeedsRefresh || !_workspace.CanApply) return false;
        if (!closing && !ConfirmDiscardReviewDrafts()) return false;
        if (_scanAttempt is not null)
        {
            _scanAttempt = null;
            _sessionActions.Clear();
        }
        SetArchiveOperationLocked(true);
        try
        {
            ErrorTextBlock.Visibility = Visibility.Collapsed;
            WorkspaceStatusTextBlock.Text = undo ? "Restoring the previous order…" : "Checking the preview and writing the order…";
            RecordAction(operation, "started", WorkspaceStatusTextBlock.Text);
            try
            {
                if (undo) await Task.Run(_workspace.UndoLastApply);
                else await Task.Run(_workspace.ApplyOrder);
            }
            catch (Exception exception)
            {
                ShowError(operation, exception);
                _archiveOperationReport = _sessionActions.LastOrDefault();
                bool retry = _workspace.LastMutation is ArchiveMutation.Uncertain or ArchiveMutation.Restored or ArchiveMutation.RolledBack;
                if (retry)
                {
                    _workspace.BlockPreview("Scan again before changing the archive order.");
                    UndoArchiveOrderButton.IsEnabled = false;
                }
                string status = _workspace.LastMutation switch
                {
                    ArchiveMutation.Refused => "The change was stopped before writing.",
                    ArchiveMutation.Preserved => "Apply failed. The previous order is still on disk.",
                    ArchiveMutation.Restored => "Undo succeeded. The refreshed order could not be loaded. Retry the scan.",
                    ArchiveMutation.RolledBack => "Verification failed. The previous order was restored. Retry the scan.",
                    _ => "The order on disk could not be confirmed. Retry the scan before making changes."
                };
                ShowArchiveOutcome(status, retry || _archiveNeedsRefresh);
                return false;
            }
            string message = undo ? "Previous order restored." : _workspace.LastSaveRemovedOverride ? "Override removed and inherited order verified." : "Order applied and verified.";
            if (!undo && _workspace.BackupPath is not null) message += " Backup saved.";
            RecordAction(operation, "completed", message);
            _archiveOperationReport = _sessionActions.LastOrDefault();
            if (!closing) await RefreshAfterArchiveChangeAsync(message);
            return true;
        }
        finally
        {
            SetArchiveOperationLocked(false);
            UpdateShell();
        }
    }

    private async Task RefreshAfterArchiveChangeAsync(string result)
    {
        string? backup = _workspace.BackupPath;
        try
        {
            await RefreshCommittedArchiveProfileAsync(_workspace.CanUndo);
            ShowArchiveOutcome(result + " Scan updated.", false);
        }
        catch (OperationCanceledException)
        {
            RecordAction("archive-refresh", "cancelled", "No partial receipt was saved");
            ShowArchiveOutcome(result + " Scan cancelled. Retry to update the results.", true);
        }
        catch (Exception exception)
        {
            ShowError("archive-refresh", exception);
            ShowArchiveOutcome(result + " Scan incomplete. Results may be stale. Retry the scan.", true);
        }
        ArchiveOutcome.ToolTip = backup;
    }

    private async void RetryArchiveScanClicked(object sender, RoutedEventArgs e)
        => await RetryArchiveScanAsync();

    private void PreviewPersistenceClicked(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh || _receipt is null) return;
        bool remove = _workspace.Inheritance is not null;
        if (_workspace.HasPendingOrder && MessageBox.Show(this, "Replace your pending preview? This does not change any files.", "Preview archive order", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Execute(remove ? "preview-inherited-order" : "preview-create-order", () =>
        {
            _workspace.PreviewPersistence(remove);
            WinnerChangesPanel.Visibility = Visibility.Collapsed;
            RefreshArchiveRail();
            RefreshArchiveConflictPreview();
            ShowProposalStatus();
        });
    }

    private async Task RetryArchiveScanAsync()
    {
        if (!_archiveNeedsRefresh || RejectArchiveMutationWhileBusy("archive-refresh") || !ConfirmDiscardReviewDrafts()) return;
        _sessionActions.Clear();
        _scanAttempt = null;
        SetArchiveOperationLocked(true);
        try { await RefreshAfterArchiveChangeAsync("No additional order change was requested."); }
        finally
        {
            SetArchiveOperationLocked(false);
            UpdateShell();
        }
    }

    private void ToggleWinnerChanges(object sender, RoutedEventArgs e)
    {
        if (_scanLocked || _archiveOperationLocked || !_workspace.HasPendingOrder || _archiveNeedsRefresh) return;
        bool show = WinnerChangesPanel.Visibility != Visibility.Visible;
        WinnerChangesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            PopulateWinnerChanges();
            if (WinnerFilters.IsVisible) WinnerQuery.Focus();
            else WinnerChangesGrid.Focus();
        }
        else WinnerChangesButton.Focus();
    }

    private void ShowProposalStatus()
    {
        WorkspaceStatusTextBlock.Text = _workspace.PreviewStatus;
        if (!_workspace.HasPendingOrder) WinnerChangesPanel.Visibility = Visibility.Collapsed;
        ArchiveOutcome.Visibility = Visibility.Collapsed;
        UpdateShell();
    }

    private void ArchiveOrderKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        ArchivePlacement? action = (e.Key == Key.System ? e.SystemKey : e.Key) switch
        {
            Key.Home => ArchivePlacement.Top,
            Key.End => ArchivePlacement.Bottom,
            Key.Up => ArchivePlacement.Up,
            Key.Down => ArchivePlacement.Down,
            _ => null
        };
        if (action is null) return;
        e.Handled = true;
        MoveSelectedArchives(action.Value);
    }

    private void MoveArchiveClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse(tag, out ArchivePlacement placement)) MoveSelectedArchives(placement);
    }

    private void DestinationChanged(object sender, TextChangedEventArgs e)
    {
        if (MoveAfterButton is not null) UpdateArchiveSelectionControls();
    }

    private void UpdateArchiveSelectionControls()
    {
        UpdateArchiveMatchCount();
        var selected = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>();
        int count = ArchiveOrderListBox.SelectedItems.Count;
        bool redmod = selected.Any(row => row.IsRedmod);
        bool movable = !redmod && count > 0 && count < _workspace.ProposedOrder.Count;
        MoveTopButton.IsEnabled = movable && selected.Any(row => row.Position > count);
        MoveBottomButton.IsEnabled = movable && selected.Any(row => row.Position <= _workspace.ProposedOrder.Count - count);
        MoveArchiveExpander.Header = redmod || _workspace.ProposedOrder.Count == 0 && _archiveRailItems.Length > 0 ? "REDmod · fixed order"
            : _workspace.ProposedOrder.Count < 2 ? "No moves available"
            : count == 0 ? "Select to move" : movable ? "Move to…" : "All selected";
        MoveArchiveExpander.ToolTip = redmod ? "Change REDmod order through REDmod deployment."
            : "Select regular archives and place them before or after another archive.";
        string? target = ResolveArchiveDestination();
        bool valid = movable && target is not null;
        if (valid && selected.Any(row => row.ArchiveName.Equals(target, StringComparison.OrdinalIgnoreCase)))
        {
            DestinationMatch.Text = "Choose a destination outside the selection.";
            valid = false;
        }
        MoveBeforeButton.IsEnabled = MoveAfterButton.IsEnabled = valid;
    }

    private string? ResolveArchiveDestination()
    {
        string query = ArchiveDestination.Text.Trim();
        if (query.Length == 0)
        {
            DestinationMatch.Text = "Enter a destination archive or mod name.";
            return null;
        }
        string? match = null;
        int matches = 0;
        foreach (var row in _archiveRailItems)
        {
            if (row.IsRedmod) continue;
            string name = row.ArchiveName;
            if (name.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                match = name;
                matches = 1;
                break;
            }
            if (row.Matches(query))
            {
                matches++;
                match = name;
            }
        }
        DestinationMatch.Text = matches switch { 0 => "No matching regular archive.", 1 => match!, _ => $"{matches:N0} matches. Enter more of the name." };
        return matches == 1 ? match : null;
    }

    private void MoveSelectedArchives(ArchivePlacement placement)
    {
        if (_archiveNeedsRefresh || RejectArchiveMutationWhileBusy("archive-move")) return;
        string? target = placement is ArchivePlacement.Before or ArchivePlacement.After ? ResolveArchiveDestination() : string.Empty;
        if (target is null)
        {
            ArchiveDestination.Focus();
            return;
        }
        bool keepFocus = ArchiveOrderListBox.IsKeyboardFocusWithin;
        string[] moved = ArchiveOrderListBox.SelectedItems.Cast<ArchiveRailItem>().Select(row => row.ArchiveName).ToArray();
        if (moved.Length == 0)
        {
            WorkspaceStatusTextBlock.Text = "Select one or more regular archives to move.";
            ArchiveOrderListBox.Focus();
            return;
        }
        Execute("archive-move", () =>
        {
            if (!MoveArchiveOrder(moved, target, placement))
            {
                WorkspaceStatusTextBlock.Text = "The selection is already in that position.";
                return;
            }
            RefreshArchiveRail();
            SelectArchivesInLoadOrder(moved);
            SetOverviewSelection(moved);
            if (keepFocus) ArchiveOrderListBox.Focus();
            ShowProposalStatus();
        });
    }
}
