using System.Reflection;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Cli;

/// <summary>
/// C-4 (doc 08 §5): fills <c>src/mod.zig</c>'s two examples with real symbols from the game, on the
/// project's <b>first</b> generation only (ownership: <c>src/**</c> is never touched again after
/// that — <see cref="GenerateCommand"/> decides whether this runs at all). Deterministic: picks the
/// first candidate type by stable id, so two generations of the same game produce the same file.
/// </summary>
internal static class ModZigExampleWriter
{
    private sealed record Candidate(TypeSymbol Type, FieldSymbol? ReadableField, MethodSymbol? StaticAccessor, MethodSymbol? Hookable);

    /// <summary>Builds the whole <c>src/mod.zig</c> file. Falls back to the commented-out template
    /// shape (doc 08 §5's own words: "If no good candidate exists, fall back to commented-out
    /// examples with a note") per example independently — a game might offer one but not the other.</summary>
    public static string Build(SymbolModel model, EmitContext ctx, string projectName)
    {
        var candidate = FindCandidate(model, ctx);
        var w = new ZigSourceWriter();

        w.ModuleDoc("Your code. il2zig never overwrites this file.");
        w.Line();
        w.Line("const std = @import(\"std\");");
        w.Line("const il2cpp = @import(\"il2cpp\");");
        w.Line("const app = @import(\"app\");");
        w.Line("const log = il2cpp.log;");
        w.Line();

        var typeIdent = candidate is null ? null : EmitContext.Ident(candidate.Type);
        if (candidate is not null)
        {
            w.Comment("Types are flat: `Namespace_Type`. Alias the ones you use.");
            w.Line($"const PC = app.{ZigIdentifiers.ForMemberAccess(typeIdent!)};");
            w.Line();
        }

        using (var block = w.Block("pub fn run() !void {", "}"))
        {
            w.Line($"log.info(\"{projectName} loaded. GameAssembly.dll at 0x{{X}}\", .{{il2cpp.base}});");
            w.Line();

            WriteExample1(w, ctx, candidate);
            w.Line();
            WriteExample2(w, ctx, candidate);

            if (candidate is null)
            {
                w.Line();
                w.Line("_ = app;");
            }
        }

        if (candidate?.Hookable is { } hookMethod)
        {
            w.Line();
            WriteDetour(w, ctx, candidate.Type, hookMethod);
        }
        else
        {
            w.Line();
            w.Comment("fn onTakeDamage(self: *app.Game_PlayerController, amount: f32, method: ?*const il2cpp.MethodInfo) callconv(.c) void {");
            w.Comment("    log.info(\"TakeDamage({d}) — blocked\", .{amount});");
            w.Comment("    // Call through to the original with the damage zeroed out.");
            w.Comment("    app.Game_PlayerController.M.TakeDamage.original()(self, 0.0, method);");
            w.Comment("}");
        }

        return w.ToString();
    }

    private static void WriteExample1(ZigSourceWriter w, EmitContext ctx, Candidate? candidate)
    {
        w.Comment("---- Example 1: call a static method and read a field -------------------");
        if (candidate is { ReadableField: { } field, StaticAccessor: { } accessor })
        {
            var accessorName = ZigIdentifiers.ForMemberAccess(EmitContext.Ident(accessor.EmitName!));
            var fieldName = ZigIdentifiers.ForMemberAccess(EmitContext.Ident(field.EmitName!));
            using var block = w.Block($"if (PC.{accessorName}()) |instance| {{", "}");
            w.Line($"log.info(\"{FormatText(field.Name)} = {{any}}\", .{{instance.fields.{fieldName}}});");
        }
        else
        {
            w.Comment("(no candidate found in this game with both a static self-accessor and a readable field —");
            w.Comment(" doc 08 §5. Write your own against `app.*`, e.g.:)");
            w.Comment("const PC = app.Game_PlayerController;");
            w.Comment("if (PC.get_Local()) |player| {");
            w.Comment("    log.info(\"health = {d}\", .{player.fields.health});");
            w.Comment("    player.fields.health = 100.0;");
            w.Comment("}");
        }
    }

    private static void WriteExample2(ZigSourceWriter w, EmitContext ctx, Candidate? candidate)
    {
        w.Comment("---- Example 2: hook an instance method ---------------------------------");
        if (candidate?.Hookable is { } method)
        {
            var name = ZigIdentifiers.ForMemberAccess(EmitContext.Ident(method.EmitName!));
            w.Line($"_ = try PC.M.{name}.hook(&on{SanitizeForFnName(method.EmitName!)});");
            w.Line($"log.info(\"hooked {FormatText(candidate.Type.Name)}.{FormatText(method.Name)}\", .{{}});");
        }
        else
        {
            w.Comment("(no candidate hookable instance method found in this game — doc 08 §5. Write your own:)");
            w.Comment("_ = try PC.M.TakeDamage.hook(&onTakeDamage);");
            w.Comment("log.info(\"hooked PlayerController.TakeDamage\", .{});");
        }
    }

    private static void WriteDetour(ZigSourceWriter w, EmitContext ctx, TypeSymbol type, MethodSymbol method)
    {
        var fnName = "on" + SanitizeForFnName(method.EmitName!);
        var emitName = ZigIdentifiers.ForMemberAccess(EmitContext.Ident(method.EmitName!));
        var parts = new List<string> { "self: *PC" };
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            // self: null — mod.zig is not a gen/ shard, so a cross-type reference must read
            // `app.X`, never `_r.X` (only valid inside a shard, where `_r` is imported) or the bare
            // `Self` alias (only valid inside the type's own container). AsModZigExpr rewrites
            // ZigTypeExprs' shard-relative spelling into mod.zig's own.
            var expr = ZigTypeExprs.Of(p.Type, TypePosition.Parameter, ctx, self: null);
            var paramName = SanitizeParamName(p.Name.Length == 0 ? $"arg{i}" : p.Name);
            parts.Add($"{paramName}: {AsModZigExpr(expr.Text!, type)}");
        }

        parts.Add("method: ?*const il2cpp.MethodInfo");
        var returnExpr = ZigTypeExprs.Of(method.ReturnType, TypePosition.Return, ctx, self: null);
        var returnText = AsModZigExpr(returnExpr.Text!, type);

        // Forwards to the original: a generated example must be safe to inject as-is, and a detour
        // that swallowed a real game method's call (or returned a zeroed value) could break the game.
        // Log the first call only: the hooked method may run every frame (FindCandidate prefers
        // per-frame methods precisely because they are certain to fire after injection), and a line
        // per call would flood the log. One line is enough to prove the hook works.
        var loggedFlag = fnName + "_logged";
        w.Line($"var {loggedFlag} = std.atomic.Value(bool).init(false);");
        w.Line();
        using (var block = w.Block($"fn {fnName}({string.Join(", ", parts)}) callconv(.c) {returnText} {{", "}"))
        {
            w.Line($"if (!{loggedFlag}.swap(true, .monotonic)) log.info(\"{FormatText(method.Name)} called (first call; later calls are not logged)\", .{{}});");
            w.Comment("Change the arguments, skip the call, or replace the result here.");
            var call = $"PC.M.{emitName}.original()({string.Join(", ", CallForwardArgs(method))});";
            w.Line(returnText == "void" ? call : "return " + call);
        }
    }

    /// <summary>A C# name as literal text inside a <c>log.info("…")</c> format string: Zig
    /// string-escaped, with <c>{</c>/<c>}</c> doubled so <c>std.fmt</c> doesn't read them as
    /// placeholders.</summary>
    private static string FormatText(string s) =>
        ZigStrings.Escape(s).Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    /// <summary>Rewrites a <see cref="ZigTypeExprs"/> result — spelled for use <i>inside</i> a
    /// <c>gen/types/tNNNN.zig</c> shard, where <c>_r</c> is the barrel import alias — into the
    /// spelling <c>src/mod.zig</c> needs, where the barrel is imported as <c>app</c> (doc 08 §5's own
    /// example). A reference to <paramref name="hostType"/> itself becomes <c>PC</c> (the alias this
    /// file always declares for its candidate type) for readability; any other type becomes
    /// <c>app.&lt;FlatIdent&gt;</c>.</summary>
    private static string AsModZigExpr(string zigTypeExprText, TypeSymbol hostType)
    {
        var hostRef = "_r." + EmitContext.Ident(hostType);
        return zigTypeExprText
            .Replace(hostRef, "PC", StringComparison.Ordinal)
            .Replace("_r.", "app.", StringComparison.Ordinal);
    }

    private static IEnumerable<string> CallForwardArgs(MethodSymbol method)
    {
        yield return "self";
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            yield return SanitizeParamName(p.Name.Length == 0 ? $"arg{i}" : p.Name);
        }

        yield return "method";
    }

    private static string SanitizeForFnName(string emitName)
    {
        var sb = new System.Text.StringBuilder(emitName.Length);
        foreach (var c in emitName)
        {
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        }

        return sb.Length == 0 ? "Method" : sb.ToString();
    }

    private static string SanitizeParamName(string name)
    {
        var formatted = EmitContext.Ident(name);
        // A detour's own parameter names never appear in Fn's type identity, but they do need to be
        // legal bare-or-quoted identifiers and must not collide with "self"/"method" above.
        return formatted is "self" or "method" ? formatted + "_" : formatted;
    }

    /// <summary>Doc 08 §5's candidate rule, made concrete: the first type (by stable id, for
    /// determinism) in a non-framework image that is emitted as a <see cref="ZigTypeForm.ReferenceStruct"/>
    /// with <see cref="Emission.Full"/>, carrying at least one readable instance field and either a
    /// static self-returning accessor (Example 1) or a hookable instance method (Example 2) — ideally
    /// both, but each example degrades independently (see <see cref="WriteExample1"/>/<see cref="WriteExample2"/>).
    /// The hook skips one-shot Unity messages (<c>Awake</c>, <c>Start</c>, …) and prefers per-frame
    /// ones (<c>Update</c>, …), so it fires after injection; a type offering both examples with a
    /// per-frame hook wins outright.</summary>
    private static Candidate? FindCandidate(SymbolModel model, EmitContext ctx)
    {
        var typesSorted = model.Types
            .Where(t => t.Emit == Emission.Full && ctx.FormOf(t.Id) == ZigTypeForm.ReferenceStruct)
            .Where(t => !FrameworkImages.IsFramework(System.IO.Path.GetFileNameWithoutExtension(ctx.Image(t.Image).Name)))
            .OrderBy(t => t.Id.Value, StringComparer.Ordinal);

        // Preference: both examples with a per-frame hook > both examples > either example.
        Candidate? full = null;
        Candidate? partial = null;
        foreach (var t in typesSorted)
        {
            var fields = t.Fields.Select(ctx.Field).Where(f => f.Storage == FieldStorage.Instance).ToArray();
            FieldSymbol? readable = null;
            foreach (var f in fields)
            {
                var expr = ZigTypeExprs.Of(f.Type, TypePosition.Field, ctx, t.Id);
                if (expr.IsRepresentable && IsSimpleReadableType(f.Type))
                {
                    readable = f;
                    break;
                }
            }

            if (readable is null)
            {
                continue;
            }

            var methods = t.Methods.Select(ctx.Method).ToArray();

            // Property getters only: Example 1 runs once at injection, so it must not change game
            // state. A parameterless static method returning the type can be anything — the first
            // Vaultbreakers example called DynamicBone.GetWorkFromQueue(), which pops a work item.
            // Getters are side-effect free by convention; the usual singleton names come first.
            var accessors = methods.Where(m =>
                m.Rva is not null && m.GenericParameters.IsEmpty && !m.RequiresRealMethodInfo
                && m.Kind == MethodKind.Getter
                && m.Parameters.IsEmpty && (m.Attributes & MethodAttributes.Static) != 0
                && m.ReturnType is TypeRef.Definition d && d.Id == t.Id)
                .ToArray();
            MethodSymbol? staticAccessor = accessors.FirstOrDefault(IsSingletonGetter) ?? accessors.FirstOrDefault();

            var hookables = methods.Where(m =>
                m.Rva is not null && m.GenericParameters.IsEmpty && !m.RequiresRealMethodInfo
                && (m.Attributes & MethodAttributes.Static) == 0 && m.Kind == MethodKind.Ordinary
                && !IsOneShotUnityMessage(m)
                && IsFullyRepresentable(m, ctx, t.Id) && m.Parameters.All(p => p.Modifier == ParamModifier.None))
                .ToArray();
            MethodSymbol? hookable = hookables.FirstOrDefault(IsPerFrameUnityMessage) ?? hookables.FirstOrDefault();

            if (staticAccessor is not null && hookable is not null)
            {
                if (IsPerFrameUnityMessage(hookable))
                {
                    return new Candidate(t, readable, staticAccessor, hookable);
                }

                full ??= new Candidate(t, readable, staticAccessor, hookable);
            }

            if (partial is null && (staticAccessor is not null || hookable is not null))
            {
                partial = new Candidate(t, readable, staticAccessor, hookable);
            }
        }

        return full ?? partial;
    }

    /// <summary>Unity messages that run once, early in an object's life (T6, 2026-09-27: the first
    /// Ethyrial example hooked <c>OSNotificationManager.Awake</c>, which had already run by the time
    /// the DLL was injected, so the hook never fired). A hook example must fire after injection.</summary>
    private static bool IsOneShotUnityMessage(MethodSymbol m) =>
        m.Parameters.IsEmpty && m.Name is "Awake" or "Start" or "OnEnable" or "OnDisable" or "OnDestroy"
            or "Reset" or "OnValidate" or "OnApplicationQuit";

    private static bool IsSingletonGetter(MethodSymbol m) =>
        m.Name is "get_Instance" or "get_instance" or "get_Current" or "get_Singleton" or "get_Main" or "get_Local";

    /// <summary>Unity messages called every frame while the object is active: a hook on one fires
    /// soon after injection without the user doing anything in game.</summary>
    private static bool IsPerFrameUnityMessage(MethodSymbol m) =>
        m.Parameters.IsEmpty && m.Name is "Update" or "LateUpdate" or "FixedUpdate";

    /// <summary>A field type simple enough to <c>log.info</c> with <c>{any}</c> without needing a
    /// game-specific format string — primitives, enums, and pointers (nullable, so <c>{any}</c>
    /// still renders something useful) all qualify; a raw byte-blob (an unlaid-out embedded struct)
    /// does not, since printing a byte array is not illustrative.</summary>
    private static bool IsSimpleReadableType(TypeRef type) => type is TypeRef.Primitive or TypeRef.Definition or TypeRef.GenericInstance;

    private static bool IsFullyRepresentable(MethodSymbol m, EmitContext ctx, TypeId selfId)
    {
        if (!ZigTypeExprs.Of(m.ReturnType, TypePosition.Return, ctx, selfId).IsRepresentable)
        {
            return false;
        }

        foreach (var p in m.Parameters)
        {
            if (!ZigTypeExprs.Of(p.Type, TypePosition.Parameter, ctx, selfId).IsRepresentable)
            {
                return false;
            }
        }

        return true;
    }
}
