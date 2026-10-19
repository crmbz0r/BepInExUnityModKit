using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace ModKit.Core.Dumper;

public sealed record MetadataInfo(bool ValidMagic, int? Version, string? Error);

/// <summary>Reads the IL2CPP global-metadata.dat header: uint32 magic 0xFAB11BAF, then int32 version (little-endian).</summary>
public static class MetadataHeader
{
    public const uint Magic = 0xFAB11BAF;

    public static MetadataInfo Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> buf = stackalloc byte[8];
            int read = 0;
            while (read < 8) { int n = fs.Read(buf[read..]); if (n == 0) break; read += n; }
            return Parse(buf[..read]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, null, "Could not read global-metadata.dat: " + ex.Message);
        }
    }

    public static MetadataInfo Parse(ReadOnlySpan<byte> header)
    {
        if (header.Length < 8) return new(false, null, "global-metadata.dat is too small (less than 8 bytes).");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
            return new(false, null, "global-metadata.dat does not start with the IL2CPP magic 0xFAB11BAF - it is most likely encrypted or obfuscated.");
        return new(true, BinaryPrimitives.ReadInt32LittleEndian(header[4..]), null);
    }
}

/// <summary>Decides when to show the "experimental support" banner. Never blocks a run.</summary>
public static class ExperimentalCheck
{
    public const int MetadataVersionThreshold = 35;
    public const int UnityMajorThreshold = 6000;
    public const string WarningText = "Experimental support for this Unity/metadata version. The dump may fail or be incomplete.";

    public static bool IsExperimental(int? metadataVersion, string? unityVersion) =>
        metadataVersion >= MetadataVersionThreshold || UnityMajor(unityVersion) >= UnityMajorThreshold;

    /// <summary>"6000.0.23f1" -> 6000, "2022.3.10f1" -> 2022, junk -> null.</summary>
    public static int? UnityMajor(string? unityVersion)
    {
        if (string.IsNullOrWhiteSpace(unityVersion)) return null;
        var m = Regex.Match(unityVersion, @"^\s*(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }
}
