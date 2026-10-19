using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace ModKit.App.Services;

/// <summary>Deletes to the Windows Recycle Bin so a removed plugin can be restored. Passed to PluginManager.Delete as its deleter.</summary>
public static class RecycleBin
{
    public static void Delete(string path)
    {
        if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}
