using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-7 (doc 07 §6): <c>klassOf()</c> — lazily resolved, cached, race-free <c>Il2CppClass*</c> lookup,
/// including the nested-type walk. Emitted for every emitted type (doc 07 §4.1/§4.4: every form,
/// including <see cref="ZigTypeForm.Opaque"/>).
/// </summary>
/// <remarks>
/// <para>The cache lives in a container named <c>__il2zig</c> (doc 07 §4.2's reserved list): a
/// nested <c>struct</c> rather than a bare file/container-level <c>var</c>, so it can never collide
/// with a C# member name — a C# member becomes a Zig declaration directly in the type's container,
/// never inside a synthesised sub-container.</para>
/// <para><b>Concurrency (doc 09 §6).</b> Hooks fire on arbitrary game threads, so a hook detour that
/// calls <c>klassOf()</c> must not race the first caller that is still resolving it. The cache is a
/// single <c>?*Il2CppClass</c> read/written with <c>@atomicLoad</c>/<c>@atomicStore</c>
/// (acquire/release — verified against the pinned Zig 0.16.0 compiler that atomics on an optional
/// pointer are legal and lower to a plain pointer-sized load/store, since <c>?*T</c> uses the null
/// pointer itself as its own "none" sentinel). Two threads racing the first resolution both call
/// <c>il2cpp_class_from_name</c>/<c>il2cpp_class_get_nested_types</c> and store the same answer —
/// wasted work, never a torn read, and IL2CPP's own class table makes both calls return the same
/// pointer so the redundant store is harmless.</para>
/// </remarks>
public static class KlassOfEmitter
{
    public static void Emit(TypeSymbol type, ZigSourceWriter w, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(ctx);

        var image = ctx.Image(type.Image).Name;

        // Outermost-first chain of declared names to walk from `classFromName` through
        // `nestedClass` (doc 07 §6). The walk is emitted purely from names, so it works even when
        // an outer type in the chain is itself not emitted (ZigTypeForm.NotEmitted): klassOf still
        // needs no declaration for it, only its namespace/name text.
        var chain = new List<TypeSymbol> { type };
        var cursor = type;
        while (cursor.DeclaringType is { } declId)
        {
            cursor = ctx.Type(declId);
            chain.Add(cursor);
        }

        chain.Reverse();
        var outermost = chain[0];

        w.Line();
        w.Line("const __il2zig = struct {");
        w.Line("    var klass: ?*il2cpp.Il2CppClass = null;");
        w.Line("};");
        w.Line();
        w.Doc($"Resolves and caches `Il2CppClass*` for `{type.FullName}`.");
        using (w.Block("pub fn klassOf() *il2cpp.Il2CppClass {", "}"))
        {
            // Every local/capture here uses the `__il2zig_` prefix. Obfuscated games routinely have
            // C# members named things like `k`, `outer`, `n1` — Zig rejects a local or capture that
            // shadows any enclosing declaration (including a same-named method on this very type), so
            // an unprefixed name here would break the build for that one type. `__il2zig` (and by
            // extension `__il2zig_*`) is reserved: see ZigIdentifiers.IsReservedMemberName, which
            // NamingPass consults so no C# member can ever be assigned a colliding emitted name.
            w.Line("if (@atomicLoad(?*il2cpp.Il2CppClass, &__il2zig.klass, .acquire)) |__il2zig_k| return __il2zig_k;");
            w.Line();

            w.Line($"const __il2zig_outer = il2cpp.classFromName(\"{ZigStrings.Escape(image)}\", " +
                    $"\"{ZigStrings.Escape(outermost.Namespace)}\", \"{ZigStrings.Escape(outermost.Name)}\") orelse");
            w.Line($"    std.debug.panic(\"il2zig: class not found: {ZigStrings.Escape(type.FullName)} " +
                    "(game updated? regenerate)\", .{});");

            var varName = "__il2zig_outer";
            for (var i = 1; i < chain.Count; i++)
            {
                var next = chain[i];
                var nextVar = i == chain.Count - 1 ? "__il2zig_k" : $"__il2zig_n{i}";
                w.Line($"const {nextVar} = il2cpp.nestedClass({varName}, \"{ZigStrings.Escape(next.Name)}\") orelse");
                w.Line($"    std.debug.panic(\"il2zig: class not found: {ZigStrings.Escape(type.FullName)} " +
                        "(game updated? regenerate)\", .{});");
                varName = nextVar;
            }

            var result = chain.Count == 1 ? "__il2zig_outer" : "__il2zig_k";
            w.Line($"@atomicStore(?*il2cpp.Il2CppClass, &__il2zig.klass, {result}, .release);");
            w.Line($"return {result};");
        }
    }
}

/// <summary>Zig string-literal escaping shared by <see cref="KlassOfEmitter"/> and <see cref="MethodEmitter"/>
/// for the text that lands inside a doc comment or a <c>"…"</c> string literal, not an identifier
/// (identifiers go through <see cref="Il2Zig.Core.Model.Naming.ZigIdentifiers.Format"/> instead).</summary>
internal static class ZigStrings
{
    /// <summary>Escapes for placement inside a Zig <c>"…"</c> string literal.</summary>
    public static string Escape(string s)
    {
        if (s.IndexOfAny(['\\', '"']) < 0)
        {
            return s;
        }

        var sb = new System.Text.StringBuilder(s.Length + 4);
        foreach (var c in s)
        {
            if (c is '\\' or '"')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}
