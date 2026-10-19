using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using ModKit.App.ViewModels;
using ModKit.Core;
using ModKit.Core.Dump;

namespace ModKit.App;

/// <summary>
/// Code-behind: only for things that are awkward to bind in XAML
/// (drag &amp; drop, TreeView selection, auto-scroll). All real logic lives in the ViewModels.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        // Setting DataContext makes every {Binding} in MainWindow.xaml resolve against _vm.
        DataContext = _vm;
        // Wave strip (Options window / "AnimatedTitleBar" in the JSON settings) and accent hue; re-applied whenever the Options window changes them.
        _vm.AppearanceChanged += ApplyAppearance;
        InputBindings.Add(new KeyBinding(new RelayCommand(() => OpenHelp()), Key.F1, ModifierKeys.None));
        _vm.ApplyAppearance();
        Closing += (_, _) => { _vm.SaveSettings(); _vm.Library.Shutdown(); };
        // Re-inspect the last used game folder on startup.
        Loaded += async (_, _) =>
        {
            // First start: show the Help overview once so new users know what the tabs are for.
            if (!_vm.Settings.WelcomeShown)
            {
                _vm.Settings.WelcomeShown = true;
                _vm.SaveSettings();
                OpenHelp(HelpContent.OverviewIndex);
            }
            if (Directory.Exists(_vm.Inspector.GameFolder)) await _vm.Inspector.InspectCommand.ExecuteAsync(null);
            await _vm.CheckForUpdateOnStartup();
        };
    }

    private void ApplyAppearance()
    {
        WaveBar.Visibility = _vm.Settings.AnimatedTitleBar ? Visibility.Visible : Visibility.Collapsed;
        WaveBar.IsAnimationEnabled = _vm.Settings.AnimatedTitleBar;
    }

    private Views.HelpWindow? _help;

    private void Help_Click(object sender, RoutedEventArgs e) => OpenHelp();

    /// <summary>Opens the (single) Help window on the page of the current tab, or brings it to the front.</summary>
    private void OpenHelp(int? topic = null)
    {
        if (_help == null)
        {
            _help = new Views.HelpWindow { Owner = this };
            _help.Closed += (_, _) => _help = null;
            _help.Show();
        }
        else
        {
            if (_help.WindowState == WindowState.Minimized) _help.WindowState = WindowState.Normal;
            _help.Activate();
        }
        _help.ShowTopic(topic ?? HelpContent.TopicForTab(_vm.SelectedTabIndex));
    }

    /// <summary>Cogwheel at the right end of the tab strip.</summary>
    private void Options_Click(object sender, RoutedEventArgs e)
    {
        var w = new Views.OptionsWindow { DataContext = new OptionsViewModel(_vm), Owner = this };
        w.Closed += (_, _) => _vm.SaveSettings();
        w.ShowDialog();
    }

    private static string? DroppedPath(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files ? files[0] : null;

    private void GameFolder_Drop(object sender, DragEventArgs e)
    {
        if (DroppedPath(e) is { } p) _vm.Inspector.OnDrop(p);
    }

    private async void Dump_Drop(object sender, DragEventArgs e)
    {
        if (DroppedPath(e) is { } p && File.Exists(p)) await _vm.DumpBrowser.LoadFile(p);
    }

    // TreeView.SelectedItem is read-only, so it cannot be bound TwoWay; forward it manually.
    private void TypeTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is DumpType t) _vm.DumpBrowser.SelectedType = t;
    }

    private void Members_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.DumpBrowser.SelectedMember is { } m)
        {
            if (m.Kind == MemberKind.Method) _vm.DumpBrowser.CopyPrefixCommand.Execute(m);
            else _vm.DumpBrowser.CopyAccessCommand.Execute(m);
        }
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        if (b.ContextMenu == null) return;
        b.ContextMenu.PlacementTarget = b;
        b.ContextMenu.IsOpen = true;
    }

    private void Log_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();

    // ======================= CUSTOM TITLE BAR =======================

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    /// <summary>
    /// With WindowStyle=None + WindowChrome, a maximized window extends past the screen by the
    /// resize frame width, so the outer pixels would be clipped. Pad the root by that amount.
    /// </summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        RootBorder.Margin = max ? MaximizedFrameThickness() : new Thickness(0);
        RootBorder.BorderThickness = new Thickness(max ? 0 : 1);
        MaxRestoreButton.Content = max ? "\uE923" : "\uE922";   // restore / maximize glyph
        MaxRestoreButton.ToolTip = max ? "Restore" : "Maximize";
    }

    /// <summary>Dims the title bar slightly while the window is inactive (like native windows).</summary>
    private void Window_ActiveChanged(object? sender, EventArgs e) => TitleArea.Opacity = IsActive ? 1.0 : 0.6;

    private Thickness MaximizedFrameThickness()
    {
        try
        {
            // Frame + padded border in physical pixels, converted to WPF device-independent units.
            double scaleX = 1, scaleY = 1;
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                scaleX = src.CompositionTarget.TransformToDevice.M11;
                scaleY = src.CompositionTarget.TransformToDevice.M22;
            }
            int padded = GetSystemMetrics(SM_CXPADDEDBORDER);
            double x = (GetSystemMetrics(SM_CXFRAME) + padded) / scaleX;
            double y = (GetSystemMetrics(SM_CYFRAME) + padded) / scaleY;
            if (x <= 0 || y <= 0) return new Thickness(8);
            return new Thickness(x, y, x, y);
        }
        catch
        {
            return new Thickness(8);   // typical value on Windows 10/11 at 100 % scaling
        }
    }

    private const int SM_CXFRAME = 32, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
