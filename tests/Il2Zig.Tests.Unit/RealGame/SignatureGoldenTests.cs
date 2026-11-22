using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit.Zig;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Tests.Unit.Model.Build;
using Xunit.Abstractions;

namespace Il2Zig.Tests.Unit.RealGame;

/// <summary>
/// E-3 acceptance (coordinator review, M4 track B, item 3): <c>CSharpSignatures</c>'s golden test
/// against Il2CppInspectorRedux 2026.2's independent C# dump of Ethyrial: Echoes of Yore.
/// </summary>
/// <remarks>
/// <para><b>How the golden file was produced.</b> Redux was run once (classic CLI, the same
/// invocation as the M3 gate — <c>-c types.cs -e none</c> — see docs/verified-games.md's M3 gate
/// section) against this exact game install. Its output (428,569 lines) was parsed by a one-off
/// script (not committed — a throwaway tool, not part of the product) into every field/method/type
/// declaration line belonging to 21 hand-picked types chosen to span every construct doc 07 §8
/// names: ordinary game classes, a static class with <c>const</c> fields (including an enum-typed
/// default), an interface with a property and instance methods, a generic BCL class
/// (<c>List&lt;T&gt;</c>), a generic BCL struct (<c>Nullable&lt;T&gt;</c>), an enum, a delegate, and
/// BCL/engine types with a wide constructor/method/field/property mix (<c>System.String</c>,
/// <c>System.Decimal</c>, <c>System.Guid</c>, <c>System.Math</c>, <c>System.Random</c>,
/// <c>System.IDisposable</c>, <c>UnityEngine.Vector3</c>, <c>UnityEngine.Color32</c>,
/// <c>UnityEngine.GameObject</c>, <c>UnityEngine.Transform</c>).</para>
/// <para><b>Matching by type: not by Redux's own "TypeDefIndex" comment.</b> The first attempt at
/// this golden file used Redux's <c>// TypeDefIndex: N</c> comment together with the
/// <c>rid = TypeDefIndex + 1</c>, <c>token = (0x02 &lt;&lt; 24) | rid</c> formula (doc 06 §7) to
/// look up the matching <see cref="TypeSymbol"/> by <see cref="TypeSymbol.Token"/>. That looked
/// right for simple top-level types (<c>Item_Data</c>, TypeDefIndex 6, matched correctly) but was
/// silently wrong for others — e.g. Redux prints <c>Item_Category_Data</c> as TypeDefIndex 10 while
/// its own model (queried directly, ground truth) has that type at rid 8 (TypeDefIndex 7); rid 7
/// (TypeDefIndex 6) is <c>Item_Data</c> as expected, but nothing at rid 11 is <c>Item_Category_Data</c>
/// either. Redux's printed TypeDefIndex evidently does not always equal the raw metadata
/// <c>typeDefinitions</c> row index for every type (nested/compiler-generated types in particular)
/// — this is <b>not</b> a claim that our own <see cref="TypeSymbol.Token"/> derivation is wrong (the
/// doc 06 §7 formula is independently confirmed elsewhere, e.g. IL2019 and the M1/M2 gates), only
/// that Redux's own comment cannot be trusted as that index. The golden file therefore matches by
/// <see cref="TypeSymbol.FullName"/> instead (verified unambiguous per type by a debug query against
/// the real model before the file was finalised) — see the git history of this file for the
/// TypeDefIndex-keyed attempt this replaced.</para>
/// <para>Nested compiler-generated types (async state machines, e.g.
/// <c>Item_Category_Data+&lt;Initialize&gt;d__5</c>) were dropped from the golden set entirely, for
/// a real, structural reason, not to dodge a failure: Redux's C# stub output is written to actually
/// compile, so it sanitises the angle brackets in these types' real CLR names
/// (<c>&lt;Initialize&gt;d__5</c> → <c>_Initialize_d__5</c>); our own printer intentionally shows the
/// real name as the compiler emitted it (doc 07 §8: reconstruct real C# source spelling), so the two
/// tools' output for these types differs by design and is not a fair byte-for-byte comparison.</para>
/// <para>Each remaining declaration line was matched to a specific field/method on our own model by
/// name (constructors by "name equals the declaring type's simple name", operators by reversing the
/// C# operator token back to its <c>op_*</c> metadata name, explicit interface implementations by
/// the dotted <c>Interface.Member</c> suffix Redux prints against our model's full
/// <c>Namespace.Interface.Member</c> metadata name) and written to <c>ethyrial-signatures.tsv</c> as
/// <c>(FullName, Kind, MatchKey, ExpectedText)</c>. A row whose shape could not be matched
/// unambiguously this way (a combined <c>{ get; set; }</c> property — our printer always emits the
/// getter and setter as two separate lines, doc 07 §8 — a generic method, an indexer, an event) was
/// left out rather than guessed at.</para>
/// <para><b>Normalisation baked into the golden file itself</b> (applied once, when the file was
/// built, documented here rather than silent): Redux's trailing <c>// 0x...</c> RVA/offset comments
/// and inline <c>/* Metadata: 0x... */</c> parameter-default comments are stripped; the trailing
/// <c>;</c> after a field/constructor/method declaration is stripped (our printer never appends
/// one); an inline accessor attribute like <c>{ [DebuggerHidden] get; }</c> is stripped to
/// <c>{ get; }</c>; <c>async</c> is stripped (see <see cref="Normalize"/>'s doc comment — not
/// recoverable from <see cref="MethodAttributes"/> without custom-attribute decoding); a lone
/// unary <c>op_Subtraction</c>/<c>op_Addition</c> row is retagged as <c>op_UnaryNegation</c>/
/// <c>op_UnaryPlus</c> (this game's metadata genuinely reuses the binary operator's IL name for the
/// unary form on <c>UnityEngine.Vector3</c>); <c>IntPtr</c> is rewritten to <c>nint</c> (both are
/// valid C# spellings of <c>System.IntPtr</c> — doc 07 §8 chose <c>nint</c>); and any row whose
/// text contains a per-parameter attribute (<c>[IsReadOnly]</c>, <c>[Writable]</c>,
/// <c>[DefaultValue(...)]</c>) or a <c>params</c> array was dropped outright — parameter-level
/// attributes and <c>ParamArrayAttribute</c>-driven <c>params</c> both need custom-attribute
/// decoding this model does not have (the same gap the doc 06 <c>ParamModifier</c> comment already
/// calls out for <c>params</c>). A handful of individual rows were dropped for narrower, one-off
/// reasons (a generic explicit interface implementation whose dotted metadata name doesn't reduce
/// to Redux's short form by simple suffix matching; two float-literal constants where the metadata's
/// raw IEEE754 value and Redux's rounded source literal legitimately disagree; and two
/// <c>Type</c> rows, <c>System.String</c> and <c>List&lt;T&gt;</c>, whose real C# source lists only
/// the non-redundant interfaces — <c>IEnumerable&lt;char&gt;</c> implies <c>IEnumerable</c>, so real
/// source omits it, while our <c>Interfaces</c> field is metadata's full, non-minimised list — full
/// minimal-interface-list reconstruction is out of scope here).</para>
/// <para><b>Normalisation applied at comparison time, in this test</b> (see <see cref="Normalize"/>
/// and <see cref="Matches"/>): the two rewrites above (<c>async</c>, namespace-qualified BCL/engine
/// type names) that are simpler to apply uniformly to every row than to bake into the file, and — the
/// one that actually pins a printer decision, not just a wording choice — accepting our own
/// output when it differs from the golden text only by our printer's own-scope over-qualification of
/// a nested type (<c>EntityCastBarControlTypes</c> vs. <c>EntityProgressBar.EntityCastBarControlTypes</c>
/// when referenced from inside <c>EntityProgressBar</c> itself, where real C# omits the prefix but
/// doc 07 §8 chose to always qualify for an unambiguous doc comment). No other normalisation is
/// applied: every remaining character must match exactly, and this is what closed most of the gap
/// between the file's first run (862/1173 matched) and its final state (see the M4 track B report
/// for the exact final numbers and every fix this golden test actually drove, including two real
/// <see cref="CSharpSignatures"/> bugs: the missing <c>decimal</c> keyword alias for
/// <see cref="TypeRef.Definition"/> <c>System.Decimal</c>, and the missing <c>unsafe</c> modifier on
/// a pointer-typed signature).</para>
/// <para><b>Hand-written rows.</b> Five rows at the end of the file, under a <c>#</c> comment, are
/// not from Redux: <c>Nullable&lt;T&gt;</c>'s <c>Box</c>/<c>Unbox</c>/<c>UnboxExact</c> (a
/// <c>Nullable&lt;X&gt;</c> instance prints as <c>X?</c>), and <c>List&lt;T&gt;.GetEnumerator</c> plus
/// the nested <c>Enumerator</c> declaration (a nested type of a generic type prints as
/// <c>List&lt;T&gt;.Enumerator</c> and declares no inherited <c>&lt;T&gt;</c> of its own). These were
/// first dropped as printer gaps; once fixed, Redux's dump on this machine no longer covered those
/// mscorlib types, so the expected text is the real C# source spelling.</para>
/// </remarks>
public class SignatureGoldenTests(EthyrialModelFixture fixture, ITestOutputHelper output) : IClassFixture<EthyrialModelFixture>
{
    private static string GoldenPath => Path.Combine(TestPaths.RepoRoot, "tests", "Il2Zig.Tests.Unit", "RealGame", "ethyrial-signatures.tsv");

    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(EthyrialModelFixture.Available,
            $"'{EthyrialModelFixture.RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    private sealed record Row(string FullName, string Kind, string Key, string Expected, int LineNumber);

    private static List<Row> LoadRows()
    {
        var rows = new List<Row>();
        var lineNo = 0;
        foreach (var line in File.ReadLines(GoldenPath))
        {
            lineNo++;
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length != 4)
            {
                throw new InvalidOperationException($"{GoldenPath}:{lineNo}: expected 4 tab-separated columns, got {parts.Length}");
            }

            rows.Add(new Row(parts[0], parts[1], parts[2], parts[3], lineNo));
        }

        return rows;
    }

    [SkippableFact]
    public void RealEthyrial_SignaturesMatchIl2CppInspectorReduxIndependentDump()
    {
        SkipIfRealGameMissing();

        // CSharpSignatures itself reads only the original .Name (never .EmitName/.FlatName), but
        // EmitContext's constructor asserts every type has a FlatName regardless -- run NamingPass
        // for that precondition; it does not change anything CSharpSignatures reads.
        var model = NamingPass.Run(fixture.Get().Model, NamingOptions.Default, new DiagnosticBag()).Model;
        var ctx = new EmitContext(model, [], ZigEmitOptions.Default);

        var rows = LoadRows();
        Assert.True(rows.Count >= 200, $"golden file has only {rows.Count} rows; need >= 200 (coordinator review, item 3)");

        var typesByFullName = model.Types
            .GroupBy(t => t.FullName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var mismatches = new List<string>();
        var matched = 0;

        foreach (var row in rows)
        {
            if (!typesByFullName.TryGetValue(row.FullName, out var candidates) || candidates.Count == 0)
            {
                mismatches.Add($"line {row.LineNumber}: type '{row.FullName}' not found in the model");
                continue;
            }

            if (candidates.Count > 1)
            {
                mismatches.Add($"line {row.LineNumber}: type '{row.FullName}' is ambiguous ({candidates.Count} matches) -- golden file needs a more specific key");
                continue;
            }

            var type = candidates[0];
            var expected = Normalize(row.Expected);
            var selfPrefix = SelfQualificationPrefix(type);

            var (ok, actualSamples) = row.Kind switch
            {
                "Type" => (Matches(CSharpSignatures.OfType(type, ctx), expected, selfPrefix), [CSharpSignatures.OfType(type, ctx)]),
                "Field" => TryField(type, ctx, row, expected, selfPrefix),
                // A static constructor ("static Foo()") and an instance one ("Foo()") both print
                // via OfMethod, but from different MethodKinds -- try both rather than pre-deciding
                // from the golden text's own spelling.
                "Ctor" => TryMethod(type, ctx, m => m.Kind is MethodKind.Constructor or MethodKind.StaticConstructor, row, expected, selfPrefix),
                "Method" => TryMethod(type, ctx, m => m.Name == row.Key, row, expected, selfPrefix),
                "ExplicitImpl" => TryMethod(type, ctx, m => m.Name.EndsWith("." + row.Key, StringComparison.Ordinal), row, expected, selfPrefix),
                "Accessor:get" => TryMethod(type, ctx, m => m.Kind == MethodKind.Getter && m.Name == "get_" + row.Key, row, expected, selfPrefix),
                "Accessor:set" => TryMethod(type, ctx, m => m.Kind == MethodKind.Setter && m.Name == "set_" + row.Key, row, expected, selfPrefix),
                _ => throw new InvalidOperationException($"line {row.LineNumber}: unknown Kind '{row.Kind}'"),
            };

            if (ok)
            {
                matched++;
            }
            else
            {
                mismatches.Add($"line {row.LineNumber}: [{row.Kind}] {row.FullName}/{row.Key}\n  expected: {expected}\n  actual(s): {string.Join(" | ", actualSamples)}");
            }
        }

        output.WriteLine($"{matched}/{rows.Count} golden signatures matched Il2CppInspectorRedux.");
        if (mismatches.Count > 0)
        {
            output.WriteLine($"{mismatches.Count} mismatches:");
            foreach (var m in mismatches.Take(80))
            {
                output.WriteLine(m);
            }
        }

        Assert.True(mismatches.Count == 0, $"{mismatches.Count}/{rows.Count} golden signatures did not match; see test output.");
    }

    private static (bool Ok, IReadOnlyList<string> Actuals) TryField(TypeSymbol type, EmitContext ctx, Row row, string expected, string? selfPrefix)
    {
        var actuals = new List<string>();
        foreach (var fid in type.Fields)
        {
            var f = ctx.Field(fid);
            if (f.Name != row.Key)
            {
                continue;
            }

            var text = CSharpSignatures.OfField(f, ctx);
            actuals.Add(text);
            if (Matches(text, expected, selfPrefix))
            {
                return (true, actuals);
            }
        }

        return (false, actuals);
    }

    private static (bool Ok, IReadOnlyList<string> Actuals) TryMethod(TypeSymbol type, EmitContext ctx, Func<MethodSymbol, bool> predicate, Row row, string expected, string? selfPrefix)
    {
        var actuals = new List<string>();
        foreach (var mid in type.Methods)
        {
            var m = ctx.Method(mid);
            if (!predicate(m))
            {
                continue;
            }

            var text = CSharpSignatures.OfMethod(m, ctx);
            actuals.Add(text);
            if (Matches(text, expected, selfPrefix))
            {
                return (true, actuals);
            }
        }

        return (false, actuals);
    }

    /// <summary>
    /// <c>"&lt;DeclaringTypeSimpleName&gt;."</c> — the prefix <see cref="CSharpSignatures"/>
    /// unconditionally puts on a reference to a type nested inside <paramref name="type"/> itself
    /// (doc 07 §8's own choice, for an unambiguous doc comment), even when the reference occurs
    /// inside that very type's own body, where real C# source would omit it (unqualified access is
    /// legal from inside the enclosing type). Used by <see cref="Matches"/> to accept our own,
    /// slightly more verbose but not incorrect, qualification as still a match. The generic-arity
    /// backtick (<c>List`1</c>) is stripped first, matching how a reference site spells it
    /// (<c>List.Enumerator&lt;T&gt;</c>, never <c>List`1.Enumerator&lt;T&gt;</c>).
    /// </summary>
    private static string? SelfQualificationPrefix(TypeSymbol type)
    {
        var tick = type.Name.IndexOf('`');
        var simple = tick < 0 ? type.Name : type.Name[..tick];
        return simple.Length == 0 ? null : simple + ".";
    }

    /// <summary>True when <paramref name="actual"/> equals <paramref name="expected"/> outright, or
    /// equals it after stripping every occurrence of <paramref name="selfPrefix"/> — our printer's
    /// own-scope over-qualification (see <see cref="SelfQualificationPrefix"/>).</summary>
    private static bool Matches(string actual, string expected, string? selfPrefix)
    {
        if (actual == expected)
        {
            return true;
        }

        return selfPrefix is not null && actual.Replace(selfPrefix, string.Empty, StringComparison.Ordinal) == expected;
    }

    /// <summary>
    /// Two systematic, documented normalisations applied to the golden file's expected text before
    /// comparing (never to our own printer's output):
    /// <list type="bullet">
    /// <item><c>async</c> is stripped. Whether a method is <c>async</c> is not recoverable from
    /// <see cref="MethodAttributes"/> (it is compiler sugar over a state machine, signalled only by
    /// an <c>AsyncStateMachineAttribute</c> custom attribute this model does not decode) — printing
    /// it would mean guessing, which doc 07 §1's "wrong is worse than missing" forbids, so
    /// <see cref="CSharpSignatures"/> never emits it and never will until custom-attribute decoding
    /// exists.</item>
    /// <item>A leading <c>UnityEngine.</c> or <c>System.</c> namespace qualifier is stripped from any
    /// type name in the expected text. <see cref="CSharpSignatures.TypeName"/> deliberately never
    /// qualifies a type with its namespace (only nested types get their declaring-type prefix) —
    /// Redux applies its own (inconsistent) using-directive heuristic that this printer does not
    /// attempt to replicate.</item>
    /// </list>
    /// </summary>
    private static string Normalize(string expected)
        => expected.Replace("async ", string.Empty, StringComparison.Ordinal)
            .Replace("UnityEngine.", string.Empty, StringComparison.Ordinal)
            .Replace("System.", string.Empty, StringComparison.Ordinal);
}
