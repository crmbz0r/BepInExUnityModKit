namespace ModKit.Core.UnityExplorer;

/// <summary>Minimal file-system surface used by the UnityExplorer installer (fakeable in tests).</summary>
public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    void CopyFile(string source, string destination, bool overwrite);
    void MoveFile(string source, string destination);
    void DeleteFile(string path);
    /// <summary>Deletes the directory only if it exists and is empty; returns true if deleted.</summary>
    bool DeleteDirectoryIfEmpty(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string text);
}

public sealed class PhysicalFileSystem : IFileSystem
{
    public static PhysicalFileSystem Instance { get; } = new();
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void CopyFile(string source, string destination, bool overwrite) => File.Copy(source, destination, overwrite);
    public void MoveFile(string source, string destination) => File.Move(source, destination, overwrite: true);
    public void DeleteFile(string path) => File.Delete(path);
    public bool DeleteDirectoryIfEmpty(string path)
    {
        if (!Directory.Exists(path) || Directory.EnumerateFileSystemEntries(path).Any()) return false;
        Directory.Delete(path);
        return true;
    }
    public string ReadAllText(string path) => File.ReadAllText(path);
    public void WriteAllText(string path, string text) => File.WriteAllText(path, text);
}
