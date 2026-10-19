using System.IO;
using System.Windows;
using System.Windows.Threading;
using ModKit.App.Services;
using ModKit.Core.Dumper;

namespace ModKit.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Last line of defense: show unexpected errors instead of crashing silently, and keep the details (stack trace) in a log file.
        DispatcherUnhandledException += (_, args) =>
        {
            var logPath = WriteCrashLog(args.Exception);
            MessageBox.Show(args.Exception.Message + (logPath != null ? $"\n\nDetails were saved to:\n{logPath}" : ""),
                "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
    }

    /// <summary>Appends the full exception to ModKit.crash.log in the data folder. Never throws; returns null if it could not be written.</summary>
    private static string? WriteCrashLog(Exception ex)
    {
        try
        {
            var dir = ModKitPaths.DefaultDataRoot();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "ModKit.crash.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ModKit {AppVersion.Current}\n{ex}\n\n");
            return path;
        }
        catch { return null; }
    }
}
