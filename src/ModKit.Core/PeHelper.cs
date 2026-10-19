namespace ModKit.Core;

/// <summary>Reads the machine type from a PE (Windows executable/DLL) header.</summary>
public static class PeHelper
{
    public static Architecture GetArchitecture(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            if (fs.Length < 0x40 || br.ReadUInt16() != 0x5A4D) return Architecture.Unknown; // "MZ"
            fs.Position = 0x3C;
            int peOffset = br.ReadInt32();
            if (peOffset <= 0 || peOffset + 6 > fs.Length) return Architecture.Unknown;
            fs.Position = peOffset;
            if (br.ReadUInt32() != 0x00004550) return Architecture.Unknown; // "PE\0\0"
            return br.ReadUInt16() switch
            {
                0x8664 => Architecture.X64,
                0x014C => Architecture.X86,
                0xAA64 => Architecture.Arm64,
                _ => Architecture.Unknown
            };
        }
        catch (IOException) { return Architecture.Unknown; }
        catch (UnauthorizedAccessException) { return Architecture.Unknown; }
    }
}
