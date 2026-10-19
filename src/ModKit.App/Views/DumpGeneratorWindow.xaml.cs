using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModKit.App.Services;
using ModKit.App.ViewModels;

namespace ModKit.App.Views;

/// <summary>Code-behind only for window plumbing (dark title bar, auto-scroll, double-click, close while running).</summary>
public partial class DumpGeneratorWindow : Window
{
    public DumpGeneratorWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        Closing += OnClosing;
    }

    private DumpGeneratorViewModel? Vm => DataContext as DumpGeneratorViewModel;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Vm is not { IsBusy: true } vm) return;
        if (!Dialogs.Confirm("A dumper task is still running. Cancel it and close this window?")) { e.Cancel = true; return; }
        vm.CancelRunning();
    }

    private void DumpList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm?.LoadSelectedDumpCommand.CanExecute(null) == true) Vm.LoadSelectedDumpCommand.Execute(null);
    }

    private void Log_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
