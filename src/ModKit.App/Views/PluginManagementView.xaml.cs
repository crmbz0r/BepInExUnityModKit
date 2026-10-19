using System.Windows;
using ModKit.App.ViewModels;

namespace ModKit.App.Views;

/// <summary>Code-behind only bridges drag &amp; drop (cannot be bound); everything else is in PluginManagementViewModel.</summary>
public partial class PluginManagementView : System.Windows.Controls.UserControl
{
    public PluginManagementView() => InitializeComponent();

    private PluginManagementViewModel? Vm => DataContext as PluginManagementViewModel;

    private void Plugins_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && Vm?.HasGame == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Plugins_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Vm == null || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        try { await Vm.AddPaths(paths); }
        catch (Exception ex) { Services.Dialogs.Error(Services.Dialogs.Describe(ex), "Add plugin"); }
    }
}
