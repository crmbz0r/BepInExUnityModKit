using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace ModKit.Core;

/// <summary>Version data of a DLL, as shown in the Explorer "Details" tab (file/product version) plus the assembly version.</summary>
public sealed record DllVersionInfo(string Path, string? AssemblyName, Version? AssemblyVersion, string? FileVersion, string? ProductVersion, string? Product)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Product version without a "+commit" suffix, else file version, else assembly version.</summary>
    public string? BestVersion
    {
        get
        {
            var pv = ProductVersion;
            if (!string.IsNullOrWhiteSpace(pv)) { int plus = pv.IndexOf('+'); return (plus > 0 ? pv[..plus] : pv).Trim(); }
            if (!string.IsNullOrWhiteSpace(FileVersion)) return FileVersion.Trim();
            return AssemblyVersion?.ToString();
        }
    }
}

/// <summary>
/// Reads version attributes straight from .NET metadata (works on any OS and never loads the assembly).
/// C# builds write the same values into the Win32 version resource that Explorer displays:
/// AssemblyInformationalVersion = product version, AssemblyFileVersion = file version.
/// </summary>
public static class AssemblyVersionReader
{
    public static DllVersionInfo? Read(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return Win32Fallback(path);
            var md = pe.GetMetadataReader();
            if (!md.IsAssembly) return Win32Fallback(path);
            var def = md.GetAssemblyDefinition();
            string? file = null, info = null, product = null;
            foreach (var h in def.GetCustomAttributes())
            {
                var ca = md.GetCustomAttribute(h);
                switch (AttributeTypeName(md, ca))
                {
                    case "AssemblyFileVersionAttribute": file = ReadStringArg(md, ca); break;
                    case "AssemblyInformationalVersionAttribute": info = ReadStringArg(md, ca); break;
                    case "AssemblyProductAttribute": product = ReadStringArg(md, ca); break;
                }
            }
            return new DllVersionInfo(path, md.GetString(def.Name), def.Version, file, info ?? file, product);
        }
        catch (BadImageFormatException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Native DLLs: Win32 version resource (only populated on Windows).</summary>
    static DllVersionInfo? Win32Fallback(string path)
    {
        var fvi = FileVersionInfo.GetVersionInfo(path);
        if (string.IsNullOrWhiteSpace(fvi.FileVersion) && string.IsNullOrWhiteSpace(fvi.ProductVersion)) return null;
        return new DllVersionInfo(path, null, null, fvi.FileVersion, fvi.ProductVersion, fvi.ProductName);
    }

    static string? AttributeTypeName(MetadataReader md, CustomAttribute ca)
    {
        switch (ca.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
                return mr.Parent.Kind switch
                {
                    HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name),
                    HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)mr.Parent).Name),
                    _ => null
                };
            case HandleKind.MethodDefinition:
                var m = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
                return md.GetString(md.GetTypeDefinition(m.GetDeclaringType()).Name);
            default: return null;
        }
    }

    /// <summary>Decodes the single string constructor argument (blob: prolog 0x0001, SerString).</summary>
    static string? ReadStringArg(MetadataReader md, CustomAttribute ca)
    {
        var br = md.GetBlobReader(ca.Value);
        if (br.Length < 3 || br.ReadUInt16() != 1) return null;
        return br.ReadSerializedString();
    }
}
