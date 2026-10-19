using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace ModKit.App.Services;

/// <summary>
/// Small static helpers for dialogs/shell actions. Kept outside the ViewModels' logic
/// so the ViewModels stay readable (a full MVVM app would inject an interface instead).
/// </summary>
public static class Dialogs
{
    public static string? PickFolder(string title, string? initial = null)
    {
        // OpenFolderDialog is new in .NET 8 WPF.
        var d = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog() == true ? d.FolderName : null;
    }

    public static string? PickFile(string title, string filter, string? initialDirectory = null)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter };
        if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory)) d.InitialDirectory = initialDirectory;
        return d.ShowDialog() == true ? d.FileName : null;
    }

    /// <summary>Like <see cref="PickFile"/>, but lets the user select several files.</summary>
    public static string[]? PickFiles(string title, string filter)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = true };
        return d.ShowDialog() == true ? d.FileNames : null;
    }

    public static bool Confirm(string message, string title = "Please confirm") =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>Yes / No / Cancel question (e.g. "back up first?"): Yes and No both continue, Cancel stops.</summary>
    public static MessageBoxResult YesNoCancel(string message, string title = "Please confirm") =>
        MessageBox.Show(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

    /// <summary>Asks for a line of text. Returns null when cancelled.</summary>
    public static string? Prompt(string title, string message, string initial = "") => Views.PromptWindow.Ask(title, message, initial);

    public static void Error(string message, string title = "Error") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public static void Info(string message, string title = "BepInEx Unity ModKit") =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>Opens a folder or file with the Windows shell (Explorer / default editor).</summary>
    public static void OpenPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { Error($"Not found:\n{path}\n\nLaunch the game once with BepInEx so it gets created."); return; }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>Opens a text file (such as a BepInEx .cfg) in Notepad: .cfg has no default program on most PCs, so the shell would ask which app to use.</summary>
    public static void OpenInEditor(string path)
    {
        if (!File.Exists(path)) { Error($"Not found:\n{path}"); return; }
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Opens a web page in the default browser.</summary>
    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Clipboard can be locked by other apps briefly - retry a few times.</summary>
    public static bool CopyToClipboard(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
        Error("Could not access the clipboard (another app is locking it).");
        return false;
    }

    /// <summary>Friendly text for common exceptions.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access denied. Try running as administrator or move the game out of 'Program Files'.\n\n" + ex.Message,
        System.Net.Http.HttpRequestException => "Network error - check your internet connection, or use 'Use local zip'.\n\n" + ex.Message,
        TaskCanceledException => "The operation timed out or was cancelled.",
        DirectoryNotFoundException or FileNotFoundException => ex.Message,
        IOException => "File error (is the game running?): " + ex.Message,
        _ => ex.Message
    };
}
