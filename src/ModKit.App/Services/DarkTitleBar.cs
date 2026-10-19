using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ModKit.App.Services;

/// <summary>Asks Windows 10 (20H1+) / 11 to draw the native title bar of a window in dark mode. No-op elsewhere.</summary>
public static class DarkTitleBar
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }
        catch (Exception) { /* older Windows: keep the default title bar */ }
    }
}
