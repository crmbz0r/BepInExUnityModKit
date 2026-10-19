using System.Text;
using ModKit.Core.Dump;

namespace ModKit.Core;

/// <summary>
/// Snippets for Mono games (BepInEx 5 + HarmonyLib, plain game types, no interop layer).
/// Public members are accessed directly; non-public ones via AccessTools / Traverse.
/// </summary>
public static class MonoSnippets
{
    static bool IsPublic(string modifiers) => modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("public");
    static bool TypeIsPublic(DumpType t) => IsPublic(t.Modifiers);
    static string SafeIdent(string n) => new(n.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());

    /// <summary>"Namespace.Type::Member" (Mono replacement for the RVA/offset line).</summary>
    public static string MemberReference(DumpMember m) => $"{m.Owner.FullName}::{m.Name}";

    /// <summary>Type name for typeof(): open generics as Name&lt;,&gt;.</summary>
    /// <remarks>Handles nested generics ("Box&lt;T&gt;.Node" -> "Box&lt;&gt;.Node") and compiler names like "&lt;&gt;c".</remarks>
    public static string TypeOf(DumpType t)
    {
        var parts = DumpParser.SplitTopLevel(t.Name, '.').Select(seg =>
        {
            int lt = seg.IndexOf('<');
            if (lt <= 0 || !seg.EndsWith('>')) return seg;
            int arity = DumpParser.SplitTopLevel(seg[(lt + 1)..^1], ',').Count;
            return seg[..lt] + "<" + new string(',', arity - 1) + ">";
        });
        var name = string.Join(".", parts);
        return string.IsNullOrEmpty(t.Namespace) ? name : t.Namespace + "." + name;
    }

    /// <summary>Reflection name for AccessTools.TypeByName: nested '+' and generic arity "`N" (e.g. "Game.Box`1+Node").</summary>
    public static string ReflectionName(DumpType t)
    {
        var parts = DumpParser.SplitTopLevel(t.Name, '.').Select(seg =>
        {
            int lt = seg.IndexOf('<');
            if (lt <= 0 || !seg.EndsWith('>')) return seg;
            int arity = DumpParser.SplitTopLevel(seg[(lt + 1)..^1], ',').Count;
            return seg[..lt] + "`" + arity;
        });
        var name = string.Join("+", parts);
        return string.IsNullOrEmpty(t.Namespace) ? name : t.Namespace + "." + name;
    }

    /// <summary>Method name without generic arguments: "Get&lt;T&gt;" -> "Get" (compiler names like "&lt;Start&gt;b__0" are kept).</summary>
    static string BaseName(string name)
    {
        int lt = name.IndexOf('<');
        return lt > 0 && name.EndsWith('>') ? name[..lt] : name;
    }

    static bool IsGenericMethod(DumpMember m) => m.Kind == MemberKind.Method && BaseName(m.Name) != m.Name;
    static bool IsIndexer(DumpMember m) => m.Kind == MemberKind.Property && m.Name.StartsWith("this[");

    static List<DumpParameter> IndexerParameters(DumpMember m) =>
        IsIndexer(m) ? DumpParser.ParseParameters(m.Name[5..^1]) : new List<DumpParameter>();

    static string TypeArray(List<DumpParameter> ps)
    {
        if (ps.Count == 0) return "System.Type.EmptyTypes";
        var items = ps.Select(p => p.Modifier is "ref" or "out" or "in" ? $"typeof({p.Type}).MakeByRefType()" : $"typeof({p.Type})");
        return $"new[] {{ {string.Join(", ", items)} }}";
    }

    static void Usings(StringBuilder sb, DumpType owner, bool reflection)
    {
        sb.AppendLine("using HarmonyLib;");
        if (reflection) sb.AppendLine("using System.Reflection;");
        if (!string.IsNullOrEmpty(owner.Namespace)) sb.AppendLine($"using {owner.Namespace};");
        sb.AppendLine();
    }

    /// <summary>"Type type = ..." expression for the owner (typeof for public types, TypeByName otherwise).</summary>
    static string OwnerTypeExpr(DumpType t) => TypeIsPublic(t) ? $"typeof({TypeOf(t)})" : $"AccessTools.TypeByName(\"{ReflectionName(t)}\")";

    // ======================= Harmony =======================

    public static string HarmonyPatch(DumpMember m, bool prefix)
    {
        if (m.Kind == MemberKind.Field)
            return $"// Harmony cannot patch fields. Patch a method or property that reads/writes '{m.Name}' instead.\n" + MemberAccess(m);

        var owner = m.Owner;
        bool typePublic = TypeIsPublic(owner);
        bool memberPublic = IsPublic(m.Modifiers);
        bool genericOwner = owner.Name.Contains('<');
        bool isStatic = m.IsStatic || m.Name == ".cctor";
        string ownerTypeOf = TypeOf(owner);
        string harmonyName = IsIndexer(m) ? "Item" : BaseName(m.Name);
        bool useTargetMethod = !typePublic || IsGenericMethod(m);

        var sb = new StringBuilder();
        Usings(sb, owner, useTargetMethod);
        sb.AppendLine("// Mono / BepInEx 5 (HarmonyLib). Register with: new Harmony(MyPluginInfo.PLUGIN_GUID).PatchAll();");
        sb.AppendLine("// Original: " + m.RawLine);

        string returnType;
        var parms = new List<DumpParameter>();
        string attribute;
        string? targetBody = null;   // body of TargetMethod() when the attribute form cannot be used
        string ownerExpr = OwnerTypeExpr(owner);

        switch (m.Kind)
        {
            case MemberKind.Property:
            {
                var methodType = m.HasGetter ? "Getter" : "Setter";
                var idx = IndexerParameters(m);
                string nameArg = memberPublic && !genericOwner && !IsIndexer(m) ? $"nameof({ownerTypeOf}.{m.Name})" : $"\"{harmonyName}\"";
                attribute = $"[HarmonyPatch(typeof({ownerTypeOf}), {nameArg}, MethodType.{methodType}{(idx.Count > 0 ? ", " + TypeArray(idx) : "")})]"
                            + (m.HasGetter && m.HasSetter ? "  // use MethodType.Setter (and a 'value' parameter) to patch the setter" : "");
                targetBody = $"AccessTools.Property{methodType}({ownerExpr}, \"{harmonyName}\")";
                returnType = m.HasGetter ? m.Type : "void";
                parms.AddRange(idx);
                if (!m.HasGetter) parms.Add(new DumpParameter(m.Type, "value", "", null));
                break;
            }
            case MemberKind.Method when m.Name == ".ctor":
                attribute = $"[HarmonyPatch(typeof({ownerTypeOf}), MethodType.Constructor, {TypeArray(m.Parameters)})]";
                targetBody = $"AccessTools.Constructor({ownerExpr}, {TypeArray(m.Parameters)})";
                returnType = "void"; parms = m.Parameters;
                break;
            case MemberKind.Method when m.Name == ".cctor":
                attribute = $"[HarmonyPatch(typeof({ownerTypeOf}), MethodType.StaticConstructor)]";
                targetBody = $"AccessTools.Constructor({ownerExpr}, System.Type.EmptyTypes, searchForStatic: true)";
                returnType = "void";
                break;
            default:
            {
                // Argument types make overloads unambiguous; non-public members use the string form (resolved by AccessTools).
                string nameArg = memberPublic && !genericOwner ? $"nameof({ownerTypeOf}.{harmonyName})" : $"\"{harmonyName}\"";
                attribute = $"[HarmonyPatch(typeof({ownerTypeOf}), {nameArg}, {TypeArray(m.Parameters)})]";
                targetBody = $"AccessTools.Method({ownerExpr}, \"{harmonyName}\", {TypeArray(m.Parameters)})";
                if (IsGenericMethod(m))
                {
                    var gargs = DumpParser.SplitTopLevel(m.Name[(m.Name.IndexOf('<') + 1)..^1], ',');
                    targetBody += $".MakeGenericMethod({string.Join(", ", gargs.Select(_ => "typeof(object)"))}) /* TODO: concrete type arguments */";
                }
                returnType = m.Type; parms = m.Parameters;
                break;
            }
        }

        if (!memberPublic && !useTargetMethod)
            sb.AppendLine($"// '{m.Name}' is not public: the string name is resolved by Harmony via AccessTools ({targetBody}).");
        if (useTargetMethod)
        {
            sb.AppendLine(!typePublic ? $"// '{owner.FullName}' is not public, so typeof() cannot be used - the target is resolved in TargetMethod()."
                                      : "// Generic method: Harmony patches one closed instance - set the type arguments in TargetMethod().");
            sb.AppendLine("[HarmonyPatch]");
        }
        else sb.AppendLine(attribute);

        string kind = prefix ? "Prefix" : "Postfix";
        sb.AppendLine($"internal static class {SafeIdent(owner.Name)}_{SafeIdent(m.Name)}_Patch_{kind}");
        sb.AppendLine("{");
        if (useTargetMethod)
        {
            sb.AppendLine($"    private static MethodBase TargetMethod() => {targetBody};");
            sb.AppendLine();
        }

        var args = new List<string>();
        if (!isStatic) args.Add($"{(typePublic && !genericOwner ? owner.FullName : "object")} __instance");
        foreach (var p in parms) args.Add($"{(p.Modifier is "ref" or "out" ? "ref " : "")}{p.Type} {p.Name}");
        bool hasResult = returnType is not ("void" or "Void");
        if (hasResult) args.Add($"ref {returnType} __result");

        // ___field injection hint (private instance fields of the owner)
        if (!isStatic && owner.Members.FirstOrDefault(f => f.Kind == MemberKind.Field && !f.IsStatic && !IsPublic(f.Modifiers) && !f.Name.StartsWith('<')) is { } pf)
            sb.AppendLine($"    // Private fields can be injected with three underscores, e.g. add: ref {pf.Type} ___{pf.Name}");

        if (prefix)
        {
            sb.AppendLine("    // Return false to skip the original method (set __result first if it returns a value).");
            sb.AppendLine("    [HarmonyPrefix]");
            sb.AppendLine($"    private static bool Prefix({string.Join(", ", args)})");
            sb.AppendLine("    {");
            sb.AppendLine($"        Plugin.Log.LogInfo(\"{owner.Name}.{m.Name} called\");");
            sb.AppendLine("        return true; // true = run original");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine("    // Runs after the original. Modify __result to change the return value.");
            sb.AppendLine("    [HarmonyPostfix]");
            sb.AppendLine($"    private static void Postfix({string.Join(", ", args)})");
            sb.AppendLine("    {");
            sb.AppendLine(hasResult
                ? $"        Plugin.Log.LogInfo($\"{owner.Name}.{m.Name} returned {{__result}}\");"
                : $"        Plugin.Log.LogInfo(\"{owner.Name}.{m.Name} finished\");");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    // ======================= Field / property access =======================

    public static string MemberAccess(DumpMember m)
    {
        if (m.Kind == MemberKind.Method) return MethodCall(m);
        var owner = m.Owner;
        bool typePublic = TypeIsPublic(owner);
        bool direct = typePublic && IsPublic(m.Modifiers) && !IsIndexer(m);
        var sb = new StringBuilder();
        Usings(sb, owner, !direct);
        sb.AppendLine($"// {m.RawLine}");

        if (m.ConstValue != null)
        {
            sb.AppendLine($"// Constant: value is compiled in -> {m.ConstValue}");
            sb.AppendLine(typePublic && IsPublic(m.Modifiers) ? $"var value = {owner.FullName}.{m.Name};" : $"var value = {m.ConstValue};");
            return sb.ToString();
        }

        string inst = m.IsStatic ? "null" : "instance";
        if (!m.IsStatic)
            sb.AppendLine($"// 'instance' is a {owner.FullName} (e.g. __instance in a patch, or Object.FindObjectOfType<{owner.Name}>())");

        if (direct)
        {
            sb.AppendLine("// Mono: game types are referenced directly, plain C# access works.");
            var target = m.IsStatic ? $"{owner.FullName}.{m.Name}" : $"instance.{m.Name}";
            sb.AppendLine($"{m.Type} value = {target};");
            if (m.Kind != MemberKind.Property || m.HasSetter) sb.AppendLine($"{target} = value;");
            return sb.ToString();
        }

        var typeExpr = OwnerTypeExpr(owner);
        if (IsIndexer(m))
        {
            var ip = IndexerParameters(m);
            sb.AppendLine($"var pi = AccessTools.Property({typeExpr}, \"Item\");  // indexer {m.Name}");
            sb.AppendLine($"var value = ({m.Type})pi.GetValue({inst}, new object[] {{ {string.Join(", ", ip.Select(p => p.Name))} }});");
            return sb.ToString();
        }
        if (m.Kind == MemberKind.Field)
        {
            if (typePublic && !owner.Name.Contains('<'))
            {
                sb.AppendLine("// Fast cached accessor (recommended, create once):");
                if (m.IsStatic)
                    sb.AppendLine($"ref {m.Type} {m.Name}Ref = ref AccessTools.StaticFieldRefAccess<{m.Type}>(typeof({owner.FullName}), \"{m.Name}\");");
                else
                {
                    sb.AppendLine($"static readonly AccessTools.FieldRef<{owner.FullName}, {m.Type}> {SafeIdent(m.Name)}Ref = AccessTools.FieldRefAccess<{owner.FullName}, {m.Type}>(\"{m.Name}\");");
                    sb.AppendLine($"{m.Type} value = {SafeIdent(m.Name)}Ref(instance);");
                    sb.AppendLine($"{SafeIdent(m.Name)}Ref(instance) = value;");
                }
                sb.AppendLine();
            }
            sb.AppendLine("// Reflection:");
            sb.AppendLine($"FieldInfo fi = AccessTools.Field({typeExpr}, \"{m.Name}\");");
            sb.AppendLine($"var v = ({m.Type})fi.GetValue({inst});");
            if (!m.Modifiers.Contains("readonly")) sb.AppendLine($"fi.SetValue({inst}, v);");
            if (!m.IsStatic)
            {
                sb.AppendLine("// Or Traverse:");
                sb.AppendLine($"var v2 = Traverse.Create(instance).Field(\"{m.Name}\").GetValue<{m.Type}>();");
            }
        }
        else
        {
            sb.AppendLine($"PropertyInfo pi = AccessTools.Property({typeExpr}, \"{m.Name}\");");
            if (m.HasGetter) sb.AppendLine($"var v = ({m.Type})pi.GetValue({inst});");
            if (m.HasSetter) sb.AppendLine($"pi.SetValue({inst}, {(m.HasGetter ? "v" : "default(" + m.Type + ")")});");
            if (!m.IsStatic && m.HasGetter)
            {
                sb.AppendLine("// Or Traverse:");
                sb.AppendLine($"var v2 = Traverse.Create(instance).Property(\"{m.Name}\").GetValue<{m.Type}>();");
            }
        }
        return sb.ToString();
    }

    // ======================= Method call =======================

    public static string MethodCall(DumpMember m)
    {
        if (m.Kind != MemberKind.Method) return MemberAccess(m);
        var owner = m.Owner;
        bool typePublic = TypeIsPublic(owner);
        // Instance calls on public generic types work directly too; static calls need a closed type, so use reflection there.
        bool direct = typePublic && IsPublic(m.Modifiers) && (!owner.Name.Contains('<') || !m.IsStatic && m.Name != ".ctor");
        var sb = new StringBuilder();
        Usings(sb, owner, !direct);
        sb.AppendLine($"// {m.RawLine}");
        foreach (var p in m.Parameters) sb.AppendLine($"{p.Type} {p.Name} = default; // TODO");
        bool isVoid = m.Type is "void" or "Void";

        if (direct)
        {
            var args = string.Join(", ", m.Parameters.Select(p => (p.Modifier is "ref" or "out" or "in" ? p.Modifier + " " : "") + p.Name));
            if (m.Name == ".ctor")
                sb.AppendLine($"var obj = new {owner.FullName}({args}); // MonoBehaviours: use gameObject.AddComponent<{owner.Name}>() instead");
            else
            {
                var call = m.IsStatic ? $"{owner.FullName}.{m.Name}({args})" : $"instance.{m.Name}({args})";
                sb.AppendLine(isVoid ? call + ";" : $"{m.Type} result = {call};");
            }
            return sb.ToString();
        }

        var typeExpr = OwnerTypeExpr(owner);
        var objArgs = $"new object[] {{ {string.Join(", ", m.Parameters.Select(p => p.Name))} }}";
        if (m.Name == ".ctor")
        {
            sb.AppendLine($"ConstructorInfo ci = AccessTools.Constructor({typeExpr}, {TypeArray(m.Parameters)});");
            sb.AppendLine($"object obj = ci.Invoke({objArgs});");
            return sb.ToString();
        }
        string inst = m.IsStatic ? "null" : "instance";
        sb.AppendLine($"MethodInfo mi = AccessTools.Method({typeExpr}, \"{BaseName(m.Name)}\", {TypeArray(m.Parameters)});");
        if (IsGenericMethod(m)) sb.AppendLine("mi = mi.MakeGenericMethod(typeof(object)); // TODO: concrete type arguments");
        sb.AppendLine($"object[] args = {objArgs};");
        sb.AppendLine(isVoid ? $"mi.Invoke({inst}, args);" : $"var result = ({m.Type})mi.Invoke({inst}, args);");
        if (m.Parameters.Any(p => p.Modifier is "ref" or "out")) sb.AppendLine("// ref/out values are written back into args[i]");
        if (!m.IsStatic)
        {
            sb.AppendLine("// Or Traverse:");
            sb.AppendLine($"Traverse.Create(instance).Method(\"{BaseName(m.Name)}\", {TypeArray(m.Parameters)}).GetValue({string.Join(", ", m.Parameters.Select(p => p.Name))});");
        }
        return sb.ToString();
    }
}
