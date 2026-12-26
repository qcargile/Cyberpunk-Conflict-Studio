using ConflictStudio.Core;
using System.IO;
using System.Windows;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private EvidenceNoteStore _noteStore = null!;
    private EvidenceNote[] _notes = [];
    private string? _noteReadError;
    private Task _noteSaveTask = Task.CompletedTask;
    private sealed record ReviewDraft(int Outcome, string Text);
    private readonly Dictionary<string, ReviewDraft> _reviewDrafts = [];
    private string? _draftKey;
    private ReviewDraft? _savedReview;
    private bool _selectionCanHaveNotes;
    private bool _selectionHasNotes;
    private bool _selectionCanBeReviewed;
    private bool HasPendingReviewDraft => _reviewDrafts.Count > 0;

    private bool ConfirmDiscardReviewDrafts()
        => !HasPendingReviewDraft || MessageBox.Show(this,
            "Discard unsaved reviews and notes? Cancel to save your work first.",
            "Unsaved changes", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void DiscardReviewDrafts()
    {
        _draftKey = null;
        _reviewDrafts.Clear();
        ResumeDraftButton.Visibility = Visibility.Collapsed;
    }

    private void LoadReviewDraft(ConflictWorkItem[] selected)
    {
        if (selected.Length == 0) return;
        _selectionCanHaveNotes = selected.All(item => item.State != ConflictWorkState.Reviewed);
        _selectionHasNotes = selected.Any(item => item.OpenNote is not null);
        _selectionCanBeReviewed = selected.All(item => item.Classification != EvidenceClassification.Unresolved);
        string key = string.Join("|", selected.Select(item => item.EvidenceSha256).Order(StringComparer.Ordinal));
        _savedReview = new ReviewDraft(ReviewOutcomeComboBox.SelectedIndex, ReviewRationaleTextBox.Text);
        if (_reviewDrafts.TryGetValue(key, out ReviewDraft? draft))
        {
            ReviewOutcomeComboBox.SelectedIndex = draft.Outcome;
            ReviewRationaleTextBox.Text = draft.Text;
        }
        _draftKey = key;
        UpdateReviewActions();
    }

    private void ReviewDraftChanged(object sender, EventArgs e)
    {
        if (_draftKey is null) return;
        ReviewDraft draft = new(ReviewOutcomeComboBox.SelectedIndex, ReviewRationaleTextBox.Text);
        if (draft == _savedReview) _reviewDrafts.Remove(_draftKey);
        else _reviewDrafts[_draftKey] = draft;
        UpdateReviewActions();
    }

    private void UpdateReviewActions()
    {
        ResumeDraftButton.Visibility = _reviewDrafts.Count > (_draftKey is not null && _reviewDrafts.ContainsKey(_draftKey) ? 1 : 0)
            ? Visibility.Visible : Visibility.Collapsed;
        DiscardDraftButton.Visibility = _draftKey is not null && _reviewDrafts.ContainsKey(_draftKey) ? Visibility.Visible : Visibility.Collapsed;
        if (WorkQueueDataGrid.SelectedItem is not ConflictWorkItem) return;
        bool dirty = _draftKey is not null && _reviewDrafts.ContainsKey(_draftKey);
        ReopenButton.IsEnabled = !dirty && WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().Any(IsReviewed);
        ReopenButton.ToolTip = dirty ? "Save or discard your draft before reopening a review." : "Remove the selected saved reviews.";
        SaveReviewButton.IsEnabled = !_historyBusy && _noteSaveTask.IsCompleted && _selectionCanBeReviewed && ReviewOutcomeComboBox.SelectedIndex >= 0;
        SaveReviewButton.ToolTip = !_selectionCanBeReviewed ? "Resolve scan problems before reviewing these findings."
            : ReviewOutcomeComboBox.SelectedIndex < 0 ? "Choose a review outcome first."
            : SaveReviewButton.IsEnabled ? "Record this decision for the selected evidence. You can reopen it from Reviewed."
            : "Wait for profile history and notes to finish saving.";
        string notes = ReviewRationaleTextBox.Text;
        bool clearing = string.IsNullOrWhiteSpace(notes);
        SaveOpenNoteButton.Content = clearing && _selectionHasNotes ? "Clear note" : "Save open note";
        SaveOpenNoteButton.IsEnabled = !_historyBusy && _noteSaveTask.IsCompleted && _selectionCanHaveNotes && (!clearing || _selectionHasNotes);
    }

    private void ResumeDraftClicked(object sender, RoutedEventArgs e)
    {
        string? key = _reviewDrafts.Keys.FirstOrDefault(value => value != _draftKey);
        if (key is null || _receipt is null) return;
        HashSet<string> identities = key.Split('|').ToHashSet(StringComparer.Ordinal);
        ConflictWorkItem[] selected = CodeWorkItems().Where(item => identities.Contains(item.EvidenceSha256)).ToArray();
        if (selected.Length == 0 || selected.Length != identities.Count) return;
        OpenInvestigation("All", item: selected[0]);
        if (selected.Length > 1)
        {
            WorkQueueDataGrid.SelectionChanged -= QueueSelectionChanged;
            try
            {
                foreach (ConflictWorkItem item in selected.Skip(1)) WorkQueueDataGrid.SelectedItems.Add(item);
            }
            finally { WorkQueueDataGrid.SelectionChanged += QueueSelectionChanged; }
            PresentSelection();
        }
        ReviewRationaleTextBox.Focus();
    }

    private void DiscardDraftClicked(object sender, RoutedEventArgs e)
    {
        if (_savedReview is null || _draftKey is null) return;
        ReviewOutcomeComboBox.SelectedIndex = _savedReview.Outcome;
        ReviewRationaleTextBox.Text = _savedReview.Text;
        ReviewDraftChanged(sender, e);
    }

    private bool ConfirmBatch(string action, int count)
        => count <= 1 || MessageBox.Show(this,
            $"{action} for {count:N0} selected findings in {_receipt?.ProfileName}? This replaces the corresponding entries for the selection.",
            "Confirm selection", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private (EvidenceNote[] Notes, string? Error) ReadOpenNotes()
    {
        try
        {
            EvidenceNote[] notes = _noteStore.Load();
            return (notes, _noteStore.LastRecoveryPath is string preserved ? $"Unreadable notes were preserved as {Path.GetFileName(preserved)}." : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EvidenceNoteException)
        {
            _diagnostics.TryWrite("open-notes", exception);
            return ([], "Open notes could not be read. Existing notes were not replaced.");
        }
    }

    private void PresentReviewContext(ConflictWorkItem[] selected)
    {
        if (SaveOpenNoteButton is null) return;
        SaveOpenNoteButton.IsEnabled = !_historyBusy && _noteSaveTask.IsCompleted && selected.Length > 0 && selected.All(item => item.State != ConflictWorkState.Reviewed);
        List<string> context = [];
        if (_noteReadError is not null) context.Add(_noteReadError);
        if (selected.Length == 1)
        {
            ConflictWorkItem item = selected[0];
            if (item.ReviewStatusLabel is not null) context.Add(item.ReviewStatusLabel);
            if (item.PreviousReview is { } previous)
            {
                context.Add($"Previous review ({previous.ReviewedAtUtc.LocalDateTime:g}): {previous.Rationale}");
                context.Add(item.PreviousReviewReason ?? "The previous decision no longer matches this evidence.");
            }
            if (item.OpenNote is { } note && item.State != ConflictWorkState.Reviewed)
            {
                ReviewRationaleTextBox.Text = note.Text;
                context.Add(item.NoteIsStale ? "This open note was written for earlier evidence. It has not accepted the current finding." : "Open note saved. This finding remains open.");
            }
        }
        else if (selected.Length > 1) context.Add("Saving an open note applies this text to each selected finding without reviewing it.");
        ReviewContextTextBlock.Text = string.Join(Environment.NewLine, context);
        ReviewContextTextBlock.Visibility = context.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SaveOpenNoteClicked(object sender, RoutedEventArgs e)
    {
        if (!_noteSaveTask.IsCompleted || !SaveOpenNoteButton.IsEnabled) return;
        _noteSaveTask = SaveOpenNoteAsync();
        await _noteSaveTask;
        if (!_investigationClosed) UpdateReviewActions();
    }

    private async Task SaveOpenNoteAsync()
    {
        ProfileScanReceipt? receipt = _receipt;
        ConflictWorkItem[] selected = WorkQueueDataGrid.SelectedItems.Cast<ConflictWorkItem>().ToArray();
        if (receipt?.InstallationId is not string installation || selected.Length == 0 || selected.Any(item => item.State == ConflictWorkState.Reviewed) || _historyBusy || !_noteSaveTask.IsCompleted || _scanLocked || _archiveOperationLocked) return;
        string text = ReviewRationaleTextBox.Text;
        string? draftKey = _draftKey;
        if (!ConfirmBatch(string.IsNullOrWhiteSpace(text) ? "Clear open notes" : "Save the same note", selected.Length)
            || !ReferenceEquals(receipt, _receipt) || draftKey != _draftKey || _scanLocked || _archiveOperationLocked) return;
        _userStateWriteFailed = false;
        SaveOpenNoteButton.IsEnabled = false;
        SaveReviewButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        ReviewRationaleTextBox.IsEnabled = false;
        try
        {
            EvidenceNote[] notes = await Task.Run(() => _noteStore.SaveMany(installation, receipt.ProfileName, selected, text, DateTimeOffset.UtcNow));
            if (_investigationClosed || !ReferenceEquals(receipt, _receipt)) return;
            _notes = notes;
            if (draftKey is not null) _reviewDrafts.Remove(draftKey);
            ConflictWorkItem current = WorkQueueDataGrid.SelectedItem as ConflictWorkItem ?? selected[0];
            ReloadQueue(current);
            RefreshOverview();
            WorkspaceStatusTextBlock.Text = string.IsNullOrWhiteSpace(text) ? "Open note cleared. No findings were marked reviewed." : "Note saved without marking any findings reviewed.";
        }
        catch (Exception exception)
        {
            _userStateWriteFailed = true;
            if (!_investigationClosed) ShowError("save-open-note", exception);
        }
        finally
        {
            if (!_investigationClosed && ReferenceEquals(receipt, _receipt) && !_historyBusy)
            {
                ReviewRationaleTextBox.IsEnabled = true;
                ExportButton.IsEnabled = true;
            }
        }
    }
}
