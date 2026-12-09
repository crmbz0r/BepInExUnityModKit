using System.Text.RegularExpressions;
using ModKit.Core;
using Xunit;

namespace ModKit.Tests;

public sealed class HelpContentTests
{
    // ---------- parser ----------

    [Fact]
    public void Parse_RecognizesBulletsStepsNotesAndPlainText()
    {
        Assert.Equal(new HelpLine(HelpLineKind.Bullet, "•", "a thing"), HelpLine.Parse("- a thing"));
        Assert.Equal(new HelpLine(HelpLineKind.Step, "3.", "do it"), HelpLine.Parse("3. do it"));
        Assert.Equal(new HelpLine(HelpLineKind.Step, "12.", "twelfth"), HelpLine.Parse("12. twelfth"));
        Assert.Equal(new HelpLine(HelpLineKind.Note, "Tip", "be nice"), HelpLine.Parse("Tip: be nice"));
        Assert.Equal(new HelpLine(HelpLineKind.Note, "Note", "careful"), HelpLine.Parse("Note: careful"));
        Assert.Equal(new HelpLine(HelpLineKind.Text, "", "just text"), HelpLine.Parse("just text"));
        Assert.Equal(HelpLineKind.Text, HelpLine.Parse("version 1.2. is fine").Kind);   // a number inside a sentence is not a step
        Assert.Equal(HelpLineKind.Text, HelpLine.Parse("-no space").Kind);
    }

    // ---------- structure ----------

    [Fact]
    public void EveryTopic_HasASummary_Sections_AndNonEmptyLines()
    {
        foreach (var t in HelpContent.Topics)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Title));
            Assert.False(string.IsNullOrWhiteSpace(t.Summary), t.Title);
            Assert.NotEmpty(t.Sections);
            foreach (var s in t.Sections)
            {
                Assert.False(string.IsNullOrWhiteSpace(s.Heading), t.Title);
                Assert.NotEmpty(s.Lines);
                Assert.All(s.Lines, l => Assert.False(string.IsNullOrWhiteSpace(l.Text), $"{t.Title} / {s.Heading}"));
            }
        }
        Assert.Equal(HelpContent.Topics.Count, HelpContent.Topics.Select(t => t.Title).Distinct().Count());   // unique titles
    }

    [Fact]
    public void NumberedSteps_CountUpFromOne_WithinASection()
    {
        foreach (var t in HelpContent.Topics)
            foreach (var s in t.Sections)
            {
                var steps = s.Lines.Where(l => l.Kind == HelpLineKind.Step).Select(l => int.Parse(l.Marker.TrimEnd('.'))).ToList();
                if (steps.Count > 0) Assert.Equal(Enumerable.Range(1, steps.Count), steps);
            }
    }

    // ---------- tabs ----------

    [Theory]
    [InlineData(0, 1)] [InlineData(1, 2)] [InlineData(2, 3)] [InlineData(3, 4)] [InlineData(4, 5)]
    [InlineData(-1, 0)] [InlineData(5, 0)] [InlineData(99, 0)]
    public void TopicForTab_MapsTabsToTheirTopic_AndFallsBackToTheOverview(int tab, int topic) => Assert.Equal(topic, HelpContent.TopicForTab(tab));

    /// <summary>MainWindow.xaml, found by walking up from the test output folder (null when the tests run without the sources).</summary>
    static string? FindSource(string relative)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, relative);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static readonly string[] AllXaml =
    {
        "src/ModKit.App/MainWindow.xaml", "src/ModKit.App/Views/GameLibraryView.xaml", "src/ModKit.App/Views/PluginManagementView.xaml",
        "src/ModKit.App/Views/DumpGeneratorWindow.xaml", "src/ModKit.App/Views/OptionsWindow.xaml",
        "src/ModKit.App/ViewModels/GameLibraryViewModel.cs"   // "Scan for games" / "Rescan" is a dynamic caption (ScanButtonText)
    };

    static string? AllXamlText()
    {
        var parts = AllXaml.Select(FindSource).ToList();
        return parts.Any(p => p == null) ? null : System.Net.WebUtility.HtmlDecode(string.Join("\n", parts.Select(p => File.ReadAllText(p!))));
    }

    [Fact]
    public void TabTopics_AreInTabOrder_AndNamedLikeTheTabs()
    {
        var main = FindSource("src/ModKit.App/MainWindow.xaml");
        if (main == null) return;   // sources not available (e.g. tests copied elsewhere)
        var headers = Regex.Matches(File.ReadAllText(main), @"<TabItem Header=""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(HelpContent.TabCount, headers.Count);                                  // adding a tab means adding a help topic
        for (int i = 0; i < headers.Count; i++)
            Assert.Equal(headers[i], HelpContent.Topics[HelpContent.TopicForTab(i)].Title);
    }

    // ---------- the help must not name buttons that no longer exist ----------

    [Theory]
    [InlineData("Download & install")]
    [InlineData("Use local zip...")]
    [InlineData("Uninstall BepInEx")]
    [InlineData("Check latest release")]
    [InlineData("Install / update")]
    [InlineData("Inspect")]
    [InlineData("Browse...")]
    [InlineData("Generate from game...")]
    [InlineData("Open dump.cs...")]
    [InlineData("Generate dump.cs")]
    [InlineData("Hide compiler-generated")]
    [InlineData("Game only")]
    [InlineData("Harmony Prefix")]
    [InlineData("Harmony Postfix")]
    [InlineData("Generate project")]
    [InlineData("Open project folder")]
    [InlineData("Open in Visual Studio")]
    [InlineData("Open in VS Code")]
    [InlineData("Build & deploy")]
    [InlineData("Build only")]
    [InlineData("Add existing...")]
    [InlineData("Remove from list")]
    [InlineData("Suggest")]
    [InlineData("Defaults")]
    [InlineData("Rescan")]
    [InlineData("Scan for games")]
    [InlineData("Update all outdated")]
    [InlineData("Add folder...")]
    [InlineData("Add single game folder...")]
    [InlineData("Refresh detection")]
    [InlineData("Launch game")]
    [InlineData("Add plugin...")]
    [InlineData("Show in folder")]
    [InlineData("Open plugins folder")]
    [InlineData("Open config")]
    [InlineData("Apply profile")]
    [InlineData("Save profile...")]
    [InlineData("Delete profile")]
    [InlineData("Back up...")]
    [InlineData("Restore...")]
    [InlineData("Check for updates")]
    [InlineData("Reset appearance")]
    public void ButtonNamesUsedInTheHelp_ExistInTheUi(string label)
    {
        var helpText = string.Join("\n", HelpContent.Topics.SelectMany(t => t.Sections).SelectMany(s => s.Lines).Select(l => l.Text));
        Assert.Contains(label, helpText);                       // the help really talks about it ...
        var xaml = AllXamlText();
        if (xaml == null) return;
        Assert.Contains($"\"{label}\"", xaml);                  // ... and the button still has exactly that caption
    }

    [Fact]
    public void ToggleButtons_UseTheirCaptionInTheHelp()
    {
        // "Disable"/"Enable" are one button whose caption flips (PluginManagementViewModel.ToggleText), so they are not literal XAML captions.
        var helpText = string.Join("\n", HelpContent.Topics.SelectMany(t => t.Sections).SelectMany(s => s.Lines).Select(l => l.Text));
        Assert.Contains("Disable", helpText);
        Assert.Contains("Enable", helpText);
        var vm = FindSource("src/ModKit.App/ViewModels/PluginManagementViewModel.cs");
        if (vm != null) Assert.Contains("\"Disable\" : \"Enable\"", File.ReadAllText(vm));
    }
}
