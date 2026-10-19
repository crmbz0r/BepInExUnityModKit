using ModKit.Core;
using ModKit.Core.Dumper;
using Xunit;

namespace ModKit.Tests;

public sealed class OptionsTests
{
    // ======================= Accent palette =======================

    [Fact]
    public void ForHue_Default_ReturnsTheShippedBlue()
    {
        var c = AccentPalette.ForHue(AccentPalette.DefaultHue);
        Assert.Equal("#5B8CFF", c.Accent.ToHex());
        Assert.Equal("#7AA2FF", c.Hover.ToHex());
        Assert.Equal("#456FDB", c.Pressed.ToHex());
        Assert.Equal("#26365A", c.Subtle.ToHex());
        Assert.Equal("#FFFFFF", c.OnAccent.ToHex());
        Assert.Equal(c, AccentPalette.ForHue(AccentPalette.DefaultHue + 360));   // wraps around
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(180)]
    [InlineData(300)]
    public void ForHue_Shifts_AccentToTheRequestedHue_KeepingSaturationAndBrightness(double hue)
    {
        var c = AccentPalette.ForHue(hue);
        var (h, s, v) = AccentPalette.Hsv(c.Accent);
        Assert.InRange(Math.Abs(h - hue), 0, 1.5);
        var (_, s0, v0) = AccentPalette.Hsv(AccentPalette.ForHue(AccentPalette.DefaultHue).Accent);
        Assert.Equal(s0, s, 2);
        Assert.Equal(v0, v, 2);
    }

    [Fact]
    public void ForHue_HoverIsLighterAndSubtleIsDarkerThanAccent_ForEveryHue()
    {
        for (double hue = 0; hue < 360; hue += 15)
        {
            var c = AccentPalette.ForHue(hue);
            var v = (Rgb x) => AccentPalette.Hsv(x).V;
            Assert.True(v(c.Hover) >= v(c.Accent), $"hover at {hue}");
            Assert.True(v(c.Pressed) <= v(c.Accent), $"pressed at {hue}");
            Assert.True(v(c.Subtle) < v(c.Accent), $"subtle at {hue}");
        }
    }

    [Fact]
    public void ForHue_PicksReadableTextColor()
    {
        Assert.Equal("#FFFFFF", AccentPalette.ForHue(222).OnAccent.ToHex());   // blue: white text
        Assert.Equal("#101114", AccentPalette.ForHue(60).OnAccent.ToHex());    // yellow: dark text
        Assert.Equal("#101114", AccentPalette.ForHue(120).OnAccent.ToHex());   // green: dark text
    }

    [Theory]
    [InlineData(-30, 330)]
    [InlineData(400, 40)]
    [InlineData(360, 0)]
    [InlineData(double.NaN, AccentPalette.DefaultHue)]
    [InlineData(double.PositiveInfinity, AccentPalette.DefaultHue)]
    public void Normalize_WrapsAndRejectsGarbage(double input, double expected) => Assert.Equal(expected, AccentPalette.Normalize(input), 6);

    [Fact]
    public void HsvRoundTrip_IsStable()
    {
        foreach (var c in new[] { new Rgb(0x5B, 0x8C, 0xFF), new Rgb(255, 0, 0), new Rgb(0, 0, 0), new Rgb(255, 255, 255), new Rgb(12, 200, 90) })
        {
            var (h, s, v) = AccentPalette.Hsv(c);
            Assert.Equal(c, AccentPalette.FromHsv(h, s, v));
        }
    }

    // ======================= Update check =======================

    sealed class FakeHttp : IDumperDownloader
    {
        public string? Json; public string? LastUrl;
        public Task<string?> GetStringAsync(string url, CancellationToken ct) { LastUrl = url; return Task.FromResult(Json); }
        public Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct) => throw new InvalidOperationException("must not download");
    }

    static string Release(string tag, string? html = "https://github.com/crmbz0r/BepInExUnityModKit/releases/tag/x") =>
        $$"""{"tag_name":"{{tag}}","published_at":"2026-10-20T10:00:00Z","html_url":{{(html == null ? "null" : "\"" + html + "\"")}},"assets":[]}""";

    [Fact]
    public async Task Check_NoReleaseYet_IsNoReleases_AndAsksTheModKitRepo()
    {
        var http = new FakeHttp { Json = null };                      // GitHub 404
        var r = await UpdateChecker.CheckAsync(http, "0.6.5");
        Assert.Equal(UpdateStatus.NoReleases, r.Status);
        Assert.Equal("https://api.github.com/repos/crmbz0r/BepInExUnityModKit/releases/latest", http.LastUrl);
        Assert.Equal("https://github.com/crmbz0r/BepInExUnityModKit/releases", r.ReleaseUrl);
    }

    [Theory]
    [InlineData("0.6.5", "v0.7.0", UpdateStatus.UpdateAvailable)]
    [InlineData("0.6.5", "0.6.6", UpdateStatus.UpdateAvailable)]
    [InlineData("0.6.5", "v0.6.5", UpdateStatus.UpToDate)]
    [InlineData("0.6.5", "v0.6.4", UpdateStatus.UpToDate)]            // a newer local build is not an update
    [InlineData("0.10.0", "v0.9.9", UpdateStatus.UpToDate)]           // numeric, not string, comparison
    public async Task Check_ComparesVersionsNumerically(string current, string tag, UpdateStatus expected)
    {
        var r = await UpdateChecker.CheckAsync(new FakeHttp { Json = Release(tag) }, current);
        Assert.Equal(expected, r.Status);
        Assert.Equal(tag, r.LatestTag);
    }

    [Fact]
    public async Task Check_UsesReleasePageUrl_AndFallsBackWhenMissing()
    {
        var withUrl = await UpdateChecker.CheckAsync(new FakeHttp { Json = Release("v1.0.0") }, "0.6.5");
        Assert.EndsWith("/releases/tag/x", withUrl.ReleaseUrl);
        var without = await UpdateChecker.CheckAsync(new FakeHttp { Json = Release("v1.0.0", null) }, "0.6.5");
        Assert.Equal(AppInfo.ReleasesUrl, without.ReleaseUrl);
    }

    [Fact]
    public async Task Check_HonorsACustomSource()
    {
        var http = new FakeHttp { Json = Release("v1.0.0") };
        await UpdateChecker.CheckAsync(http, "0.6.5", new DumperSource("someone", "fork", "*"));
        Assert.Equal("https://api.github.com/repos/someone/fork/releases/latest", http.LastUrl);
    }

    // ======================= Settings =======================

    [Fact]
    public void Settings_NewOptions_DefaultsAndRoundTrip()
    {
        var s = new AppSettings();
        Assert.Equal(AccentPalette.DefaultHue, s.AccentHue);
        Assert.False(s.CheckForUpdatesOnStartup);   // no network call without opt-in
        Assert.True(s.AnimatedTitleBar);

        var path = Path.Combine(Path.GetTempPath(), "modkit_opt_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            s.AccentHue = 140; s.CheckForUpdatesOnStartup = true; s.AnimatedTitleBar = false;
            s.Save(path);
            var back = AppSettings.Load(path);
            Assert.Equal(140, back.AccentHue);
            Assert.True(back.CheckForUpdatesOnStartup);
            Assert.False(back.AnimatedTitleBar);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Settings_OldFileWithoutNewOptions_GetsDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "modkit_old_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"LastGameFolder":"C:\\G","AnimatedTitleBar":true}""");
            var s = AppSettings.Load(path);
            Assert.Equal(AccentPalette.DefaultHue, s.AccentHue);
            Assert.False(s.CheckForUpdatesOnStartup);
        }
        finally { File.Delete(path); }
    }
}
