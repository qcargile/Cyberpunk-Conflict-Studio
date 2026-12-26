using ConflictStudio.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ConflictStudio.App;

public partial class MainWindow
{
    private WinnerChangeView? _winnerView;

    private void WinnerProposalChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_winnerView is not null)
        {
            _winnerView = null;
            WinnerChangesGrid.ItemsSource = null;
            WinnerSuppliers.ItemsSource = null;
            WinnerQuery.Clear();
        }
        if (sender is Border { IsVisible: true }) PopulateWinnerChanges();
    }

    private void WinnerPanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) PopulateWinnerChanges();
        else if (_winnerView?.Changes.Count == 0) _winnerView = null;
    }

    private void PopulateWinnerChanges()
    {
        if (_winnerView is not null || WinnerChangesGrid is null) return;
        var view = new WinnerChangeView(_workspace.WinnerDeltas, ScannedResource);
        WinnerSummary.Text = view.Changes.Count > 0 ? view.Summary : _workspace.HasUnknownImpact
            ? "No winner changes could be confirmed. Some files could not be compared."
            : "No known file winners change in this preview.";
        LargestWinnerGroup.Visibility = view.Groups.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        LargestWinnerGroup.Text = view.Groups.Length > 1 ? $"Largest group · {view.Groups[1].Label}" : "";
        WinnerFilters.Visibility = view.Changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WinnerSuppliers.ItemsSource = view.Groups;
        WinnerSuppliers.SelectedIndex = 0;
        _winnerView = view;
        FilterWinnerChanges();
    }

    private void WinnerFilterChanged(object sender, RoutedEventArgs e) => FilterWinnerChanges();

    private void FilterWinnerChanges()
    {
        if (_winnerView is not { } view) return;
        var pair = (WinnerSuppliers.SelectedItem as WinnerGroup)?.Pair;
        var rows = view.Filter(WinnerQuery.Text, pair);
        WinnerChangesGrid.ItemsSource = rows;
        ClearWinnerFilters.IsEnabled = pair.HasValue || WinnerQuery.Text.Length != 0;
        string count = rows.Count == 0 && view.Changes.Count > 0 ? $"No matches in {view.Changes.Count:N0} rows" : $"Showing {rows.Count:N0} of {view.Changes.Count:N0}";
        WinnerScope.Text = $"{count}. Apply affects the full order." + (_workspace.HasUnknownImpact ? " Unreadable archives may hide other changes." : "");
    }

    private void ClearWinnerFiltersClicked(object sender, RoutedEventArgs e)
    {
        WinnerSuppliers.SelectedIndex = 0;
        WinnerQuery.Clear();
        WinnerQuery.Focus();
    }

    private void LoadWinnerRow(object sender, DataGridRowEventArgs e)
    {
        if (e.Row.Item is ArchiveWinnerDelta delta && _winnerView is { } view)
            e.Row.Tag = view[delta.ResourceHash];
    }

    private void WinnerRowChanged(object sender, SelectionChangedEventArgs e)
        => InspectWinnerButton.IsEnabled = WinnerChangesGrid.SelectedItem is ArchiveWinnerDelta delta && ScannedResource(delta.ResourceHash) is not null;

    private void InspectWinnerClicked(object sender, RoutedEventArgs e) => InspectWinner();

    private void WinnerDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(WinnerChangesGrid, origin) is DataGridRow row
            && ReferenceEquals(row.Item, WinnerChangesGrid.SelectedItem)) InspectWinner();
    }

    private void WinnerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) InspectWinner();
    }

    private void InspectWinner()
    {
        if (_scanLocked || _archiveOperationLocked || _archiveNeedsRefresh || !_workspace.HasPendingOrder
            || !ReferenceEquals(_winnerView?.Changes, _workspace.WinnerDeltas) || !InspectWinnerButton.IsEnabled
            || WinnerChangesGrid.SelectedItem is not ArchiveWinnerDelta delta) return;
        OpenResourceDetails(delta.ResourceHash);
    }
}
