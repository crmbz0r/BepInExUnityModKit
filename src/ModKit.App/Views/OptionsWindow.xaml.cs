using System.Windows;
using ModKit.App.Services;

namespace ModKit.App.Views;

/// <summary>Options dialog. All state and commands live in OptionsViewModel (set as DataContext by the caller).</summary>
public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
    }
}
