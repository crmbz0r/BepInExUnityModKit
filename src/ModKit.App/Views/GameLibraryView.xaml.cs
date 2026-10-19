using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ModKit.App.ViewModels;

namespace ModKit.App.Views;

/// <summary>Code-behind only bridges things XAML cannot bind (multi-selection, right-click selection).</summary>
public partial class GameLibraryView : UserControl
{
    public GameLibraryView() => InitializeComponent();

    private GameLibraryViewModel? Vm => DataContext as GameLibraryViewModel;

    // DataGrid.SelectedItems is not bindable -> forward the current selection to the ViewModel.
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Vm?.SetSelection(Grid.SelectedItems.OfType<GameRowViewModel>());

    // Right-click on an unselected row selects just that row before the context menu opens.
    private void Grid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow) dep = VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow row && !row.IsSelected)
        {
            Grid.SelectedItems.Clear();
            row.IsSelected = true;
        }
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindRow(d) != null) Vm?.SendToInspectorCommand.Execute(null);
    }

    private static DataGridRow? FindRow(DependencyObject d)
    {
        while (d != null && d is not DataGridRow) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as DataGridRow;
    }

    private void Log_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
