using System.Windows;
using ModKit.App.Services;
using ModKit.Core.Dumper;

namespace ModKit.App.Views;

/// <summary>Edits the DumperSource (owner / repo / asset pattern). Simple dialog, no ViewModel needed.</summary>
public partial class DumperSourceWindow : Window
{
    public DumperSource? Result { get; private set; }

    public DumperSourceWindow(DumperSource current)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        Fill(current);
    }

    /// <summary>Shows the dialog; returns the new source or null if cancelled.</summary>
    public static DumperSource? Edit(DumperSource current)
    {
        var w = new DumperSourceWindow(current) { Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? Application.Current.MainWindow };
        return w.ShowDialog() == true ? w.Result : null;
    }

    private void Fill(DumperSource s)
    {
        OwnerBox.Text = s.Owner;
        RepoBox.Text = s.Repo;
        PatternBox.Text = s.AssetPattern;
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => Fill(DumperSource.Default);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = new DumperSource(OwnerBox.Text.Trim(), RepoBox.Text.Trim(), PatternBox.Text.Trim());
        if (s.Validate() is { } problem) { Dialogs.Error(problem, "Dumper source"); return; }
        Result = s;
        DialogResult = true;
    }
}
