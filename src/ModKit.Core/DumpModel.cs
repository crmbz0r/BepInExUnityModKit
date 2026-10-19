namespace ModKit.Core.Dump;

public enum TypeKind { Class, Struct, Enum, Interface }
public enum MemberKind { Field, Property, Method }
/// <summary>Which scripting backend a dump.cs describes (from the "// ModKit-Backend:" header line).</summary>
public enum DumpBackend { Il2Cpp, Mono, Unknown }

public sealed class DumpType
{
    public string Namespace { get; init; } = "";
    public string Name { get; init; } = "";
    public TypeKind Kind { get; init; }
    public string Modifiers { get; init; } = "";
    public List<string> BaseTypes { get; init; } = new();
    public int TypeDefIndex { get; init; } = -1;
    public string Image { get; init; } = "";
    public int Line { get; init; }
    public List<DumpMember> Members { get; } = new();
    public string FullName => string.IsNullOrEmpty(Namespace) ? Name : $"{Namespace}.{Name}";
    public bool IsStatic => Modifiers.Contains("static");
    public override string ToString() => FullName;
}

public sealed record DumpParameter(string Type, string Name, string Modifier, string? Default)
{
    public override string ToString() => $"{(Modifier.Length > 0 ? Modifier + " " : "")}{Type} {Name}";
}

public sealed class DumpMember
{
    public DumpType Owner { get; init; } = null!;
    public MemberKind Kind { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Field type, property type or method return type.</summary>
    public string Type { get; init; } = "";
    public string Modifiers { get; init; } = "";
    public List<DumpParameter> Parameters { get; init; } = new();
    public string? Offset { get; init; }          // field offset like 0x10
    public string? ConstValue { get; init; }
    public bool HasGetter { get; init; }
    public bool HasSetter { get; init; }
    public string? Rva { get; init; }
    public string? FileOffset { get; init; }
    public string? Va { get; init; }
    public string? Slot { get; init; }
    /// <summary>Raw "// RVA: ..." comment line (methods) or the field line.</summary>
    public string? RawAddressLine { get; init; }
    public string RawLine { get; init; } = "";
    public int Line { get; init; }

    public bool IsStatic => Modifiers.Split(' ').Contains("static") || Modifiers.Contains("const");
    public bool IsConstructor => Name is ".ctor" or ".cctor";

    public string Signature => Kind switch
    {
        MemberKind.Method => $"{Type} {Name}({string.Join(", ", Parameters)})",
        MemberKind.Property => $"{Type} {Name} {{ {(HasGetter ? "get; " : "")}{(HasSetter ? "set; " : "")}}}",
        _ => $"{Type} {Name}{(ConstValue != null ? " = " + ConstValue : "")}"
    };
    public string AddressInfo => Kind == MemberKind.Field ? (Offset ?? "") : (Rva != null ? $"RVA {Rva}" : "");
}

/// <summary>The whole parsed dump.</summary>
public sealed class DumpIndex
{
    public List<DumpType> Types { get; } = new();
    /// <summary>Il2Cpp for files without a "// ModKit-Backend:" marker (classic Il2CppDumper output).</summary>
    public DumpBackend Backend { get; set; } = DumpBackend.Il2Cpp;
    public string SourcePath { get; set; } = "";
    public int LineCount { get; set; }
    public int MemberCount => Types.Sum(t => t.Members.Count);
}
