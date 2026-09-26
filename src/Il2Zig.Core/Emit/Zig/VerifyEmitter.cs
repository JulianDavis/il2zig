using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-9 (doc 07 §7): <c>gen/verify.zig</c> plus its per-shard test files under <c>gen/verify/</c>
/// (sharded the same way as <c>types/</c>, doc 07 §2.1, so one huge test file never has to be
/// reparsed as a whole). One <c>test "&lt;FullName&gt; layout"</c> per
/// <see cref="ZigTypeForm.ReferenceStruct"/>/<see cref="ZigTypeForm.ValueStruct"/> type, asserting
/// every named field's <c>@offsetOf</c> and the struct's size; plus the fixed runtime tests
/// (<c>Il2CppObject</c> header size, <see cref="Hook.Method"/>'s distinct-RVA identity) and the
/// force-analysis test that walks every emitted declaration (doc 07 §7's "make it lazy analysis
/// safe" requirement).
/// </summary>
public static class VerifyEmitter
{
    /// <summary>
    /// Doc 07 §7's size-assertion decision: <c>InstanceSize</c> (minus the 16-byte header for
    /// <c>Fields</c>) is not always a multiple of the struct's own alignment — IL2CPP's boxed size
    /// accounts for the object header's alignment, not necessarily the unboxed struct's. Asserting
    /// the raw byte count against <c>@sizeOf</c> would then fail on a true, correctly-emitted struct
    /// whenever Zig's own trailing alignment padding pushes <c>@sizeOf</c> past it. The fix used
    /// throughout this file: round our expected size up to the struct's own <c>@alignOf</c> (computed
    /// by the compiler, in the same test) with <c>std.mem.alignForward</c>, and assert equality
    /// against that. This stays exact — a genuinely wrong field composition still changes either the
    /// raw byte count or the alignment and so still fails — while never false-failing on the
    /// alignment-rounding case doc 07 §7 warns about.
    /// </summary>
    private static string AlignForward(int size, string containerExpr) =>
        $"std.mem.alignForward(usize, {size.ToString(CultureInfo.InvariantCulture)}, @alignOf({containerExpr}))";

    public static (GeneratedFile Root, ImmutableArray<GeneratedFile> Shards) Emit(
        SymbolModel model, EmitContext ctx, ShardPlan plan, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);

        var shardFiles = ImmutableArray.CreateBuilder<GeneratedFile>(plan.Shards.Length);
        for (var i = 0; i < plan.Shards.Length; i++)
        {
            shardFiles.Add(EmitShard(plan.Shards[i], i, plan, ctx, model.Provenance, options));
        }

        var root = EmitRoot(plan, model.Provenance, options);
        return (root, shardFiles.ToImmutable());
    }

    private static GeneratedFile EmitRoot(ShardPlan plan, Provenance provenance, ZigEmitOptions options)
    {
        var w = new ZigSourceWriter();
        FileHeader.Write(w, provenance, options);
        w.Line("const std = @import(\"std\");");
        w.Line("const il2cpp = @import(\"il2cpp\");");
        w.Line("const app = @import(\"app.zig\");");
        w.Line();

        for (var i = 0; i < plan.Shards.Length; i++)
        {
            using var comptimeBlock = w.Block("comptime {", "}");
            w.Line($"_ = @import(\"verify/{ShardFileBase(i, plan)}.zig\");");
        }

        w.Line();
        WriteRefAllDeclsRecursive(w);
        w.Line();
        WriteIsGeneratedContainer(w);
        w.Line();

        w.Comment("R2 / doc 03 §4.3: a build that succeeds proves every reachable declaration in `app`");
        w.Comment("actually resolves — the thing an ordinary `zig build` of the DLL does not check, because");
        w.Comment("most of a 20k-type barrel is never referenced by src/main.zig. Zig 0.16's std has no");
        w.Comment("refAllDeclsRecursive (only the one-level refAllDecls), so this is hand-rolled: it recurses");
        w.Comment("into every nested type declaration (Fields/Statics/Boxed/M/alias types), forces every");
        w.Comment("non-inline function's signature to be referenced, and skips `inline fn` (S-6/doc 07 §5.1:");
        w.Comment("taking `&` of an inline fn is a compile error — \"Pointers to inline functions are");
        w.Comment("comptime-only\", builtin.zig) and skips recursing back through `Self` to avoid the");
        w.Comment("guaranteed `Self = @This()` cycle every emitted container has.");
        using (w.Block("test \"force analysis of every declaration reachable from app\" {", "}"))
        {
            w.Line("refAllDeclsRecursive(app);");
        }

        w.Line();
        w.Comment("R1's non-negotiable object header shape (doc 01, doc 09 §1): every reference-typed");
        w.Comment("field, and the header of every ReferenceStruct/Boxed value type, assumes this exactly.");
        using (w.Block("test \"Il2CppObject header is 16 bytes\" {", "}"))
        {
            w.Line("try std.testing.expectEqual(@as(usize, 16), @sizeOf(il2cpp.Il2CppObject));");
        }

        w.Line();
        w.Comment("Doc 09 §5's load-bearing property: Method(rva, Fn) must be a distinct type per rva, or");
        w.Comment("two same-signature methods would share one hook/trampoline slot (found for real in zhook's");
        w.Comment("StaticHook during development, ADR-0006). This exercises the mechanism the generated M");
        w.Comment("namespace depends on, independent of whether any type's M entries are emitted yet.");
        using (w.Block("test \"il2cpp.Method captures the rva in its type identity\" {", "}"))
        {
            w.Line("const A = il2cpp.Method(0x1000, fn () callconv(.c) void);");
            w.Line("const B = il2cpp.Method(0x2000, fn () callconv(.c) void);");
            w.Line("try std.testing.expect(A != B);");
        }

        return new GeneratedFile("verify.zig", w.ToString());
    }

    private static void WriteRefAllDeclsRecursive(ZigSourceWriter w)
    {
        using var block = w.Block("fn refAllDeclsRecursive(comptime T: type) void {", "}");
        w.Line("if (!@import(\"builtin\").is_test) return;");
        // A `--preset game` tree has ~8,000 types, each contributing several container-level decls
        // (Fields/Statics/Boxed/M/image_name/…) that this recurses into — comfortably past the
        // default 1000-backwards-branch comptime eval quota. Found running this against real
        // Ethyrial; the multiplier is generous rather than computed, since undershooting fails the
        // build outright and there is no cost to a large quota that is never reached.
        w.Line("@setEvalBranchQuota(4_000_000);");
        using (var loop = w.Block("inline for (comptime std.meta.declarations(T)) |decl| {", "}"))
        {
            w.Line("const V = @field(T, decl.name);");
            w.Line("const V_Type = @TypeOf(V);");
            w.Line("if (V_Type == type) {");
            w.Indent();
            // Only generated containers are walked (Fields/Statics/Boxed/M/__il2zig and the types
            // themselves). A `fn` type (an M entry's Signature) is not a container at all, and an M
            // entry — il2cpp.Method/NoCode, marked by `__il2zig_method_entry` — must not be entered:
            // evaluating `V` above already resolved its fn type, and walking in would take `&ptr`,
            // which for NoCode is a deliberate @compileError (found by the first combined gate run,
            // M4: 24,493 errors).
            using (var ifNotSelf = w.Block("if (V != T and comptime isGeneratedContainer(V)) {", "}"))
            {
                w.Line("refAllDeclsRecursive(V);");
            }

            w.Outdent();
            // zig fmt places a chained `else` on the same line as the previous arm's closing brace,
            // so this line closes the first `if` and opens the next one together —
            // Indent()/Outdent() (not Block, which always ties one opener to one matching closer)
            // let both arms below share one depth level with the line that opened the first `if`.
            //
            // Mirrors std.testing.refAllDecls's own `_ = &@field(...)` idiom (testing.zig) for
            // every non-type, non-inline decl — plain consts included, not just functions: taking
            // `&` is the single, uniform way to force Sema to look at a declaration, and there is
            // no second "else" arm left to produce the "pointless discard of local constant" error
            // this had before (found running this against real Ethyrial: Zig's comptime-unrolled
            // `inline for` diagnoses that error against the *lexical* `_ = V`/`_ = &V` pair, not
            // per iteration, so two discards of the same lexical local — one via `&`, one without —
            // collide even though only one is ever reached in a given iteration).
            w.Line("} else if (@typeInfo(V_Type) == .@\"fn\" and @typeInfo(V_Type).@\"fn\".calling_convention == .@\"inline\") {");
            w.Indent();
            w.Comment("inline fn: taking & is a compile error (S-6/doc 07 §5.1) — nothing more to force.");
            w.Outdent();
            w.Line("} else {");
            w.Indent();
            w.Line("_ = &V;");
            w.Outdent();
            w.Line("}");
        }
    }

    private static void WriteIsGeneratedContainer(ZigSourceWriter w)
    {
        using var fn = w.Block("fn isGeneratedContainer(comptime V: type) bool {", "}");
        using (w.Block("return switch (@typeInfo(V)) {", "};"))
        {
            w.Line(".@\"struct\", .@\"enum\", .@\"union\", .@\"opaque\" => !@hasDecl(V, \"__il2zig_method_entry\"),");
            w.Line("else => false,");
        }
    }

    private static string ShardFileBase(int index, ShardPlan plan) =>
        "v" + index.ToString(CultureInfo.InvariantCulture).PadLeft(plan.DigitWidth, '0');

    private static GeneratedFile EmitShard(
        ImmutableArray<TypeSymbol> types, int shardIndex, ShardPlan plan, EmitContext ctx, Provenance provenance, ZigEmitOptions options)
    {
        var w = new ZigSourceWriter();
        FileHeader.Write(w, provenance, options);
        w.Line("const std = @import(\"std\");");
        w.Line("const app = @import(\"../app.zig\");");
        w.Line();

        var first = true;
        foreach (var type in types)
        {
            var form = ctx.FormOf(type.Id);
            if (form is not (ZigTypeForm.ReferenceStruct or ZigTypeForm.ValueStruct))
            {
                continue;
            }

            if (!first)
            {
                w.Line();
            }

            first = false;
            EmitTypeTest(type, form, w, ctx);
        }

        return new GeneratedFile($"verify/{ShardFileBase(shardIndex, plan)}.zig", w.ToString());
    }

    private static void EmitTypeTest(TypeSymbol type, ZigTypeForm form, ZigSourceWriter w, EmitContext ctx)
    {
        var ident = EmitContext.Ident(type);

        // The C# FullName alone is not always unique across a `--preset game` tree: the same
        // compiler-generated name (`<PrivateImplementationDetails>`, `<Module>`) is emitted, once
        // each, by many different images, and Zig test names must be unique per file across the
        // whole `zig build verify` run (found running this against real Ethyrial: 56 collisions).
        // FlatName is globally unique by construction (doc 06 §3.5), so it goes in the test name
        // too — after the FullName, which stays first for readability when scanning failures.
        var escaped = (type.FullName + " (" + ident + ")")
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

        using var block = w.Block($"test \"{escaped} layout\" {{", "}");
        w.Line($"const T = app.{ident};");

        // wholeStructSizeFix matches TypeEmitter's own choice per form (ValueStruct only) — must
        // stay in sync or verify.zig's own recomputed plan would disagree with what was emitted.
        var fieldsPlan = FieldsPlanner.WithUnknownTail(
            FieldsPlanner.PlanInstanceFields(type, ctx, new EmitLog(), wholeStructSizeFix: form == ZigTypeForm.ValueStruct));

        if (form == ZigTypeForm.ReferenceStruct)
        {
            w.Line("try std.testing.expectEqual(@as(usize, 0x00), @offsetOf(T, \"klass\"));");
            w.Line("try std.testing.expectEqual(@as(usize, 0x08), @offsetOf(T, \"monitor\"));");
            w.Line("try std.testing.expectEqual(@as(usize, 0x10), @offsetOf(T, \"fields\"));");
            WriteFieldAssertions(fieldsPlan, "T.Fields", w);
            w.Line($"try std.testing.expectEqual({AlignForward(fieldsPlan.TotalSize, "T.Fields")}, @sizeOf(T.Fields));");
            w.Line($"try std.testing.expectEqual({AlignForward(type.InstanceSize!.Value, "T")}, @sizeOf(T));");
        }
        else
        {
            WriteFieldAssertions(fieldsPlan, "T", w);
            w.Line($"try std.testing.expectEqual({AlignForward(fieldsPlan.TotalSize, "T")}, @sizeOf(T));");
            w.Line("try std.testing.expectEqual(@as(usize, 0x00), @offsetOf(T.Boxed, \"klass\"));");
            w.Line("try std.testing.expectEqual(@as(usize, 0x08), @offsetOf(T.Boxed, \"monitor\"));");
            w.Line("try std.testing.expectEqual(@as(usize, 0x10), @offsetOf(T.Boxed, \"fields\"));");
            w.Line($"try std.testing.expectEqual({AlignForward(type.InstanceSize!.Value, "T.Boxed")}, @sizeOf(T.Boxed));");
        }
    }

    private static void WriteFieldAssertions(FieldsPlan plan, string containerExpr, ZigSourceWriter w)
    {
        foreach (var slot in plan.Slots)
        {
            if (slot.IsPadding)
            {
                continue;
            }

            var ident = EmitContext.Ident(slot.EmitName!);
            w.Line($"try std.testing.expectEqual(@as(usize, 0x{slot.Offset:x2}), @offsetOf({containerExpr}, \"{EscapeForFieldNameLiteral(ident)}\"));");
        }
    }

    /// <summary><c>@offsetOf</c>'s second argument is a plain string literal, not an identifier — a
    /// field whose emitted name needed <c>@"…"</c> quoting is passed here with that wrapper
    /// stripped. The content between the quotes already uses ordinary Zig string escapes
    /// (<see cref="Naming.ZigIdentifiers.EscapeForQuotedIdentifier"/>), which are exactly the escapes
    /// a plain string literal needs too, so no further escaping happens here — doing it again would
    /// double-escape.</summary>
    private static string EscapeForFieldNameLiteral(string zigIdent) =>
        zigIdent.StartsWith("@\"", StringComparison.Ordinal) && zigIdent.EndsWith('"')
            ? zigIdent[2..^1]
            : zigIdent;
}
