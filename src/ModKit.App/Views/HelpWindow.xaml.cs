using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using ModKit.App.Services;
using ModKit.Core;

namespace ModKit.App.Views;

/// <summary>What the Help window binds to: the topics and the selected one.</summary>
public sealed partial class HelpViewModel : ObservableObject
{
    public IReadOnlyList<HelpTopic> Topics => HelpContent.Topics;
    [ObservableProperty] private HelpTopic? selectedTopic = HelpContent.Topics[HelpContent.OverviewIndex];
}

/// <summary>Help window. Only a topic index is needed from the outside; the text lives in ModKit.Core.HelpContent.</summary>
public partial class HelpWindow : Window
{
    private readonly HelpViewModel _vm = new();

    public HelpWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
    }

    /// <summary>Selects a topic by index (see <see cref="HelpContent.TopicForTab"/>).</summary>
    public void ShowTopic(int index)
    {
        if (index >= 0 && index < HelpContent.Topics.Count) _vm.SelectedTopic = HelpContent.Topics[index];
    }

    // A new topic starts at the top, not at the scroll position of the previous one.
    private void TopicList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ContentScroll.ScrollToTop();
}
