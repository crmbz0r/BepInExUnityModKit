using System.Text;
using ModKit.Core.Dump;

namespace ModKit.Core;

/// <summary>
/// Generates clipboard snippets from dump members. Default: BepInEx 6 IL2CPP (Il2CppInterop).
/// Pass DumpBackend.Mono (from DumpIndex.Backend) for BepInEx 5 / HarmonyLib snippets (see MonoSnippets).
/// </summary>
public static class SnippetGenerator
{
    static readonly Dictionary<string, string> Builtins = new()
    {
        ["Void"] = "void", ["Boolean"] = "bool", ["Int32"] = "int", ["UInt32"] = "uint", ["Int64"] = "long",
        ["UInt64"] = "ulong", ["Single"] = "float", ["Double"] = "double", ["String"] = "string", ["Byte"] = "byte",
        ["SByte"] = "sbyte", ["Int16"] = "short", ["UInt16"] = "ushort", ["Char"] = "char", ["Object"] = "Il2CppSystem.Object",
        ["object"] = "Il2CppSystem.Object"
    };

    /// <summary>Maps a dump type name to the name used in interop assemblies (best effort).</summary>
    public static string MapType(string t) => Builtins.TryGetValue(t, out var b) ? b : t;

    /// <summary>Type expression usable inside typeof(); open generics become Name&lt;&gt;.</summary>
    public static string TypeOfName(DumpType type)
    {
        var name = type.FullName;
        int lt = name.IndexOf('<');
        if (lt < 0) return name;
        int args = DumpParser.SplitTopLevel(name[(lt + 1)..name.LastIndexOf('>')], ',').Count;
        return name[..lt] + "<" + new string(',', args - 1) + ">";
    }

    static string SafeIdent(string n) => n.Replace("<", "_").Replace(">", "_").Replace(".", "_").Replace("|", "_").Replace("`", "_");

    public static string HarmonyPatch(DumpMember m, bool prefix, DumpBackend backend = DumpBackend.Il2Cpp)
    {
        if (backend == DumpBackend.Mono) return MonoSnippets.HarmonyPatch(m, prefix);
        var sb = new StringBuilder();
        var owner = TypeOfName(m.Owner);
        string kind = prefix ? "Prefix" : "Postfix";
        string patchClass = $"{SafeIdent(m.Owner.Name)}_{SafeIdent(m.Name)}_Patch";
        bool isStatic = m.IsStatic;

        sb.AppendLine("// Requires: using HarmonyLib;  Register with: new Harmony(MyPluginInfo.PLUGIN_GUID).PatchAll();");
        if (m.RawAddressLine != null && m.Kind == MemberKind.Method) sb.AppendLine("// " + m.RawAddressLine.TrimStart('/', ' '));
        sb.AppendLine("// Original: " + m.RawLine);

        string target;
        string returnType;
        var parms = new List<DumpParameter>();
        switch (m.Kind)
        {
            case MemberKind.Property:
                target = $"[HarmonyPatch(typeof({owner}), nameof({owner}.{m.Name}), MethodType.{(m.HasGetter ? "Getter" : "Setter")})]" + (m.HasGetter && m.HasSetter ? "  // use MethodType.Setter (and a 'value' parameter) to patch the setter" : "");
                returnType = m.HasGetter ? m.Type : "void";
                if (!m.HasGetter) parms.Add(new DumpParameter(m.Type, "value", "", null));
                break;
            case MemberKind.Method when m.Name == ".ctor":
                target = $"[HarmonyPatch(typeof({owner}), MethodType.Constructor{TypeArray(m.Parameters, true)})]";
                returnType = "void"; parms = m.Parameters;
                break;
            case MemberKind.Method when m.Name == ".cctor":
                target = $"[HarmonyPatch(typeof({owner}), MethodType.StaticConstructor)]";
                returnType = "void"; isStatic = true;
                break;
            case MemberKind.Method:
                // Pass parameter types so overloads are resolved unambiguously
                target = $"[HarmonyPatch(typeof({owner}), nameof({owner}.{m.Name}){TypeArray(m.Parameters, true)})]";
                returnType = m.Type; parms = m.Parameters;
                break;
            default:
                return $"// Harmony cannot patch fields. Patch a method or property that reads/writes '{m.Name}' instead.\n" + FieldAccess(m);
        }

        sb.AppendLine(target);
        sb.AppendLine($"internal static class {patchClass}_{kind}");
        sb.AppendLine("{");
        var args = new List<string>();
        if (!isStatic) args.Add($"{TypeOfNameOrSelf(m.Owner)} __instance");
        foreach (var p in parms)
        {
            var mod = p.Modifier is "ref" or "out" ? "ref " : "";
            args.Add($"{mod}{MapType(p.Type)} {p.Name}");
        }
        bool hasResult = returnType != "void" && returnType != "Void";
        if (prefix)
        {
            if (hasResult) args.Add($"ref {MapType(returnType)} __result");
            sb.AppendLine("    // Return false to skip the original method (set __result first if it returns a value).");
            sb.AppendLine("    [HarmonyPrefix]");
            sb.AppendLine($"    private static bool Prefix({string.Join(", ", args)})");
            sb.AppendLine("    {");
            sb.AppendLine($"        Plugin.Log.LogInfo(\"{m.Owner.Name}.{m.Name} called\");");
            sb.AppendLine("        return true; // true = run original");
            sb.AppendLine("    }");
        }
        else
        {
            if (hasResult) args.Add($"ref {MapType(returnType)} __result");
            sb.AppendLine("    // Runs after the original. Modify __result to change the return value.");
            sb.AppendLine("    [HarmonyPostfix]");
            sb.AppendLine($"    private static void Postfix({string.Join(", ", args)})");
            sb.AppendLine("    {");
            sb.AppendLine(hasResult
                ? $"        Plugin.Log.LogInfo($\"{m.Owner.Name}.{m.Name} returned {{__result}}\");"
                : $"        Plugin.Log.LogInfo(\"{m.Owner.Name}.{m.Name} finished\");");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    static string TypeOfNameOrSelf(DumpType t) => t.Name.Contains('<') ? TypeOfName(t).Replace("<>", "<object>") : t.FullName;

    static string TypeArray(List<DumpParameter> ps, bool leadingComma)
    {
        if (ps.Count == 0) return leadingComma ? ", new System.Type[0]" : "new System.Type[0]";
        var items = ps.Select(p => $"typeof({MapType(p.Type)})");
        var arr = $"new[] {{ {string.Join(", ", items)} }}";
        bool anyRef = ps.Any(p => p.Modifier is "ref" or "out");
        if (anyRef)
        {
            var kinds = ps.Select(p => p.Modifier == "ref" ? "ArgumentType.Ref" : p.Modifier == "out" ? "ArgumentType.Out" : "ArgumentType.Normal");
            arr += $", new[] {{ {string.Join(", ", kinds)} }}";
        }
        return (leadingComma ? ", " : "") + arr;
    }

    public static string FieldAccess(DumpMember m, DumpBackend backend = DumpBackend.Il2Cpp)
    {
        if (backend == DumpBackend.Mono) return MonoSnippets.MemberAccess(m);
        if (m.Kind == MemberKind.Method) return MethodCall(m);   // a method has no field to read/write (same fallback as Mono)
        var owner = m.Owner.FullName;
        var type = MapType(m.Type);
        var sb = new StringBuilder();
        sb.AppendLine($"// {m.RawLine}");
        sb.AppendLine("// Il2CppInterop exposes IL2CPP fields as C# properties on the interop type.");
        if (m.ConstValue != null)
        {
            sb.AppendLine($"// Constant: value is compiled in -> {m.ConstValue}");
            sb.AppendLine($"var value = {owner}.{m.Name};");
            return sb.ToString();
        }
        if (m.IsStatic)
        {
            sb.AppendLine($"{type} value = {owner}.{m.Name};");
            if (m.Kind != MemberKind.Property || m.HasSetter) sb.AppendLine($"{owner}.{m.Name} = value;");
        }
        else
        {
            sb.AppendLine($"// 'instance' is a {owner} (e.g. __instance in a patch, or found via Object.FindObjectOfType<{m.Owner.Name}>())");
            sb.AppendLine($"{type} value = instance.{m.Name};");
            if (m.Kind != MemberKind.Property || m.HasSetter) sb.AppendLine($"instance.{m.Name} = value;");
        }
        if (m.Offset != null)
        {
            sb.AppendLine($"// Raw offset {m.Offset} (unsafe, only if the interop property is unavailable):");
            sb.AppendLine($"// var ptr = instance.Pointer + {m.Offset};");
        }
        return sb.ToString();
    }

    public static string MethodCall(DumpMember m, DumpBackend backend = DumpBackend.Il2Cpp)
    {
        if (backend == DumpBackend.Mono) return MonoSnippets.MethodCall(m);
        if (m.Kind != MemberKind.Method) return FieldAccess(m);
        var owner = m.Owner.FullName;
        var sb = new StringBuilder();
        sb.AppendLine($"// {m.RawLine}");
        var args = string.Join(", ", m.Parameters.Select(p => (p.Modifier is "ref" or "out" ? p.Modifier + " " : "") + p.Name));
        foreach (var p in m.Parameters)
            sb.AppendLine($"{MapType(p.Type)} {p.Name} = default; // TODO");
        if (m.Name == ".ctor")
            sb.AppendLine($"var obj = new {owner}({args}); // MonoBehaviours: use gameObject.AddComponent<{m.Owner.Name}>() instead");
        else
        {
            var call = m.IsStatic ? $"{owner}.{m.Name}({args})" : $"instance.{m.Name}({args})";
            sb.AppendLine(m.Type is "void" or "Void" ? call + ";" : $"{MapType(m.Type)} result = {call};");
        }
        return sb.ToString();
    }

    /// <summary>IL2CPP: the "// RVA" / field-offset line. Mono has no RVAs -> "Namespace.Type::Member".</summary>
    /// <summary>
    /// The snippet for "how do I use this member": a call for methods, an access for fields/properties. FieldAccess and MethodCall each
    /// fall back to the other kind, so offering both as separate buttons always copied the same text.
    /// </summary>
    public static string MemberUsage(DumpMember m, DumpBackend backend = DumpBackend.Il2Cpp) =>
        m.Kind == MemberKind.Method ? MethodCall(m, backend) : FieldAccess(m, backend);

    /// <summary>Label for the single usage button/menu item, matching what <see cref="MemberUsage"/> produces.</summary>
    public static string UsageLabel(DumpMember? m) =>
        m == null ? "Access / call" : m.Kind == MemberKind.Method ? "Method call" : "Field/Prop access";

    public static string RawAddress(DumpMember m, DumpBackend backend = DumpBackend.Il2Cpp) =>
        backend == DumpBackend.Mono ? MonoSnippets.MemberReference(m) : m.RawAddressLine ?? m.RawLine;
}
