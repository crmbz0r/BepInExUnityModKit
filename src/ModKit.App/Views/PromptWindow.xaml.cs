using System.Windows;
using ModKit.App.Services;

namespace ModKit.App.Views;

/// <summary>One-line text prompt. Simple dialog, no ViewModel needed.</summary>
public partial class PromptWindow : Window
{
    public string? Result { get; private set; }

    public PromptWindow(string title, string message, string initial)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        Input.Text = initial;
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    /// <summary>Shows the dialog; returns the entered text, or null if cancelled.</summary>
    public static string? Ask(string title, string message, string initial = "")
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        var w = new PromptWindow(title, message, initial) { Owner = owner };
        return w.ShowDialog() == true ? w.Result : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = Input.Text;
        DialogResult = true;
    }
}
