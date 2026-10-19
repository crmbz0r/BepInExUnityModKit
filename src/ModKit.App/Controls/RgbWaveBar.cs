using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ModKit.App.Controls;

/// <summary>
/// Animated strip of thin vertical bars for the title bar.
/// hue(i, t)    = (i * HueStep + t * HueSpeed) mod 360
/// height(i, t) = BaseHeight + Amplitude * sin(i * WaveFreq - t * WaveSpeed)   (fractions of the control height)
/// Driven by CompositionTarget.Rendering using elapsed time. No per-frame allocations:
/// rectangles and ScaleTransforms are created once, colours come from a pre-built palette of frozen brushes.
/// Pauses automatically while the window is minimized, inactive, hidden or unloaded.
/// </summary>
public sealed class RgbWaveBar : Canvas
{
    // ---------------- Tweakable parameters ----------------
    public const double BarWidth = 3.0;      // thin bars (pixels)
    public const double BarGap = 2.0;            // pixels between bars
    public const double HueStepPerPixel = 0.7;   // hue degrees per pixel (was 7.5 per bar at ~5px pitch -> 1.5; lower = wider rainbow)
    public const double WaveFreqPerPixel = 0.064; // radians per pixel (0.32 per bar / 5px)
    public const double EdgeFraction = 0.10;     // tapered zone on each side (fraction of width)
    public const double MinBarHeight = 0.08;     // fraction of strip height, edges never vanish
    public const bool EdgeFade = true;           // also fade opacity at the ends
    public const double HueSpeed = 40.0;     // hue degrees per second (colour drift)
    public const double WaveSpeed = 2.6;     // radians per second (wave speed)
    public const double Amplitude = 0.30;    // wave amplitude, fraction of the strip height
    public const double BaseHeight = 0.50;   // resting bar height, fraction of the strip height
    public const double Saturation = 0.80;   // HSV saturation of the bars
    public const double Value = 0.95;        // HSV value (brightness) of the bars
    public const double ActiveOpacity = 0.85;   // strip opacity while animating
    public const double InactiveOpacity = 0.35; // strip opacity while paused (window inactive)
    public const int TargetFps = 30;            // update rate cap (Rendering fires at monitor rate)

    // 360 frozen brushes, one per hue degree, shared by all instances.
    private static readonly SolidColorBrush[] Palette = BuildPalette();

    private Rectangle[] _bars = Array.Empty<Rectangle>();
    private ScaleTransform[] _scales = Array.Empty<ScaleTransform>();
    private double[] _env = Array.Empty<double>();   // envelope per bar
    private double[] _x = Array.Empty<double>();     // x position per bar (pixels)
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private Window? _window;
    private bool _subscribed;
    private double _lastUpdateSeconds = -1;
    private bool _animationEnabled = true;

    public RgbWaveBar()
    {
        IsHitTestVisible = false;   // never steal clicks/drag from the title bar
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        // for (int i = 0; i < BarCount; i++)
        // {
        //     _scales[i] = new ScaleTransform(1, BaseHeight);
        //     _bars[i] = new Rectangle
        //     {
        //         RadiusX = 1, RadiusY = 1,
        //         Fill = Palette[0],
        //         RenderTransform = _scales[i],
        //         // Fade the bars out towards both ends so the strip blends into the title bar
        //         Opacity = 0.25 + 0.75 * Math.Sin(Math.PI * (i + 0.5) / BarCount)
        //     };
        //     Children.Add(_bars[i]);
        // }
        Opacity = InactiveOpacity;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => LayoutBars();
        IsVisibleChanged += (_, _) => UpdateRunningState();
        DrawFrame(0); // static first frame (also used when the animation is disabled)
    }

    /// <summary>Turns the animation on/off (bound to the "AnimatedTitleBar" setting).</summary>
    public bool IsAnimationEnabled
    {
        get => _animationEnabled;
        set { _animationEnabled = value; UpdateRunningState(); }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window != null)
        {
            _window.Activated += OnWindowStateChanged;
            _window.Deactivated += OnWindowStateChanged;
            _window.StateChanged += OnWindowStateChanged;
        }
        LayoutBars();
        UpdateRunningState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window != null)
        {
            _window.Activated -= OnWindowStateChanged;
            _window.Deactivated -= OnWindowStateChanged;
            _window.StateChanged -= OnWindowStateChanged;
            _window = null;
        }
        SetRendering(false);
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateRunningState();

    private void UpdateRunningState()
    {
        bool run = _animationEnabled && IsLoaded && IsVisible && _window != null
                   && _window.IsActive && _window.WindowState != WindowState.Minimized;
        SetRendering(run);
        Opacity = run ? ActiveOpacity : InactiveOpacity;
    }

    private void SetRendering(bool on)
    {
        if (on == _subscribed) return;
        if (on) CompositionTarget.Rendering += OnRendering;
        else CompositionTarget.Rendering -= OnRendering;
        _subscribed = on;
    }

    /// <summary>Positions the bars once per size change; per-frame work only touches ScaleY and Fill.</summary>
    private void LayoutBars()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        int count = Math.Max(2, (int)Math.Floor((w + BarGap) / (BarWidth + BarGap)));
        double pitch = BarWidth + BarGap;
        double x0 = Math.Max(0, (w - (count * pitch - BarGap)) / 2);

        if (count != _bars.Length)
        {
            Children.Clear();
            _bars = new Rectangle[count];
            _scales = new ScaleTransform[count];
            _env = new double[count];
            _x = new double[count];
            for (int i = 0; i < count; i++)
            {
                _scales[i] = new ScaleTransform(1, BaseHeight);
                _bars[i] = new Rectangle { RadiusX = 1, RadiusY = 1, Fill = Palette[0], RenderTransform = _scales[i] };
                Children.Add(_bars[i]);
            }
        }

        for (int i = 0; i < count; i++)
        {
            // Smoothstep envelope: 0 at both ends, 1 after EdgeFraction of the width
            double t = i / (double)(count - 1);
            double edge = Math.Clamp(Math.Min(t, 1 - t) / EdgeFraction, 0, 1);
            _env[i] = edge * edge * (3 - 2 * edge);

            _x[i] = x0 + i * pitch;
            var r = _bars[i];
            r.Width = BarWidth;
            r.Height = h;
            SetLeft(r, _x[i]);
            SetTop(r, 0);
            r.Opacity = EdgeFade ? 0.25 + 0.75 * _env[i] : 1.0;
            _scales[i].CenterY = h / 2;
        }
        DrawFrame(_clock.Elapsed.TotalSeconds);
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds;
        if (t - _lastUpdateSeconds < 1.0 / TargetFps) return;   // frame-rate cap
        _lastUpdateSeconds = t;
        DrawFrame(t);
    }

    private void DrawFrame(double t)
    {
        for (int i = 0; i < _bars.Length; i++)
        {
            double hue = (_x[i] * HueStepPerPixel + t * HueSpeed) % 360.0;
            double phase = _x[i] * WaveFreqPerPixel - t * WaveSpeed;
            double scale = MinBarHeight + (BaseHeight + Amplitude * Math.Sin(phase)) * _env[i];
            _scales[i].ScaleY = Math.Clamp(scale, MinBarHeight, 1.0);
            var brush = Palette[(int)hue % 360];
            if (!ReferenceEquals(_bars[i].Fill, brush)) _bars[i].Fill = brush;
        }
    }

    private static SolidColorBrush[] BuildPalette()
    {
        var p = new SolidColorBrush[360];
        for (int h = 0; h < 360; h++)
        {
            var b = new SolidColorBrush(HsvToColor(h, Saturation, Value));
            b.Freeze();   // frozen brushes are cheap to share and render
            p[h] = b;
        }
        return p;
    }

    /// <summary>Standard HSV -> RGB conversion (h in degrees, s and v in 0..1).</summary>
    public static Color HsvToColor(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)(h / 60) switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
            3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
