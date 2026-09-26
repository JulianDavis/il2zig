using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Model.Naming;

/// <summary>How <c>--overload-naming</c> (doc 10 §2) controls the doc 06 §3.3 overload suffix.</summary>
public enum OverloadNaming
{
    /// <summary>Bare name when a method name is unique on its type; suffix only when it collides
    /// with a sibling overload. The default.</summary>
    Auto,

    /// <summary>Always suffix, even for a method name that is unique on its type.</summary>
    Always,
}

public sealed record NamingOptions(OverloadNaming OverloadNaming = OverloadNaming.Auto)
{
    public static readonly NamingOptions Default = new();
}

/// <summary>One entry of <c>symbols.map</c> (doc 07 §2): a symbol whose emitted name differs from
/// its natural, uncollided name because of doc 06 §3.5 collision resolution. Overload suffixing on
/// its own (e.g. <c>Add</c> → <c>Add__Int32</c> because a sibling overload exists) is <b>not</b>
/// recorded here — that is the expected, non-colliding outcome of §3.3, not a rename.</summary>
/// <param name="Kind">The symbol kind renamed (<c>"Type"</c>, <c>"Method"</c> or <c>"Field"</c> —
/// unrelated to <paramref name="RenameKind"/>, which is the *mechanism*.)</param>
/// <param name="RenameKind">
/// Which doc 06 §3.5 step produced this rename (coordinator review, M3):
/// <see cref="FlatNameResolver.RenameKind.ImagePrefix"/> for a flat-scope, step-1 image-name
/// prefix (the same full name in two assemblies, or every image's own <c>&lt;Module&gt;</c>
/// colliding across images) — the design's expected handling of a real, common phenomenon, not a
/// sign of a problem — or <see cref="FlatNameResolver.RenameKind.Suffix"/> for a step-2/3
/// <c>_</c>/<c>_N</c> escalation, which member-scope renames always are (member scope has no
/// image-prefix concept) and which is worth flagging if it spikes. See
/// <see cref="NamingPass.Run"/>'s IL2241 threshold, which counts only this second kind.
/// </param>
public sealed record SymbolsMapEntry(string Kind, string OriginalName, string EmittedName, string Context, FlatNameResolver.RenameKind RenameKind);

public sealed record NamingResult(SymbolModel Model, ImmutableArray<SymbolsMapEntry> SymbolsMap);

/// <summary>
/// Doc 06 §3: fills in <see cref="TypeSymbol.FlatName"/>, <see cref="MethodSymbol.EmitName"/> and
/// <see cref="FieldSymbol.EmitName"/> over the <b>unfiltered</b> model (doc 06 §2's "7 before 6"
/// decision — naming must not depend on <c>--select</c>). Pure: takes a model, returns a new one:
/// no field of the input is mutated.
/// </summary>
public static class NamingPass
{
    public static NamingResult Run(SymbolModel model, NamingOptions options, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var symbolsMap = new List<SymbolsMapEntry>();

        // --- 1. Flat type names ---------------------------------------------------------------
        var flatResult = FlatNameResolver.Resolve(model.Types, model.Images);
        foreach (var r in flatResult.Renamed)
        {
            symbolsMap.Add(new SymbolsMapEntry("Type", r.Candidate, r.Final, r.Id.Value, r.Kind));
        }

        var typesById = model.Types.ToDictionary(t => t.Id);
        TypeSymbol LookupType(TypeId id) => typesById[id];

        var newTypes = model.Types
            .Select(t => t with { FlatName = flatResult.FlatNames[t.Id] })
            .ToImmutableArray();

        // --- 2. Generic-instance flat names (doc 06 §3.6) ---------------------------------------
        var newGenericInstances = model.GenericInstances
            .Select(g => g with
            {
                FlatName = flatResult.FlatNames[g.Open] + "_"
                    + string.Join("_", g.Arguments.Select(a => ShortTypeNames.Of(a, LookupType))) + "_",
            })
            .ToImmutableArray();

        // --- 3. Member names: per type, methods (overloads + ctor mapping) and fields, one shared
        //        member-scope collision resolution (doc 06 §3.4/§3.5). --------------------------
        var methodsByType = model.Methods.ToLookup(m => m.DeclaringType);
        var fieldsByType = model.Fields.ToLookup(f => f.DeclaringType);

        var methodEmitNames = new Dictionary<MethodId, string>();
        var fieldEmitNames = new Dictionary<FieldId, string>();

        foreach (var type in model.Types)
        {
            ResolveMembersOfType(
                type, methodsByType[type.Id], fieldsByType[type.Id],
                options, LookupType, methodEmitNames, fieldEmitNames, symbolsMap);
        }

        var newMethods = model.Methods.Select(m => m with { EmitName = methodEmitNames[m.Id] }).ToImmutableArray();
        var newFields = model.Fields.Select(f => f with { EmitName = fieldEmitNames[f.Id] }).ToImmutableArray();

        // --- 4. Diagnostics -----------------------------------------------------------------------
        // Coordinator review (M3): image-prefix renames (§3.5 step 1) are the design's expected
        // handling of a real, common phenomenon -- the same full name in two assemblies, every
        // image's own <Module> colliding with every other image's, a vendored library shimming BCL
        // type names (Sentry's System.* shims on Ethyrial) -- not evidence of a systematic naming
        // bug. Only _/_N suffix renames (§3.5 steps 2-3, and every member-scope rename, which is
        // always this kind) feed the >0.1% warning threshold.
        var totalSymbols = model.Types.Length + model.Methods.Length + model.Fields.Length;
        var renameCount = symbolsMap.Count;
        var imagePrefixCount = symbolsMap.Count(e => e.RenameKind == FlatNameResolver.RenameKind.ImagePrefix);
        var suffixCount = renameCount - imagePrefixCount;

        diagnostics.Add(
            Severity.Info,
            DiagnosticCodes.NamingRenameSummary,
            $"{renameCount} symbol(s) renamed by collision resolution out of {totalSymbols} total "
            + $"({imagePrefixCount} image-prefix, {suffixCount} _/_N suffix).");

        if (totalSymbols > 0 && suffixCount / (double)totalSymbols > 0.001)
        {
            diagnostics.Add(
                Severity.Warning,
                DiagnosticCodes.NamingRenameRateHigh,
                $"{suffixCount} of {totalSymbols} symbols ({suffixCount * 100.0 / totalSymbols:F3}%) "
                + "needed a _/_N suffix rename (doc 06 §3.5 steps 2-3), over the 0.1% threshold that "
                + "suggests a systematic naming problem. (Image-prefix renames are excluded from this "
                + $"count: {imagePrefixCount} of them occurred, which is normal.)",
                suggestion: "Inspect symbols.map for the _/_N entries specifically and look for a pattern (one image, one namespace) before assuming this is normal.");
        }

        var newModel = model with
        {
            Types = newTypes,
            Methods = newMethods,
            Fields = newFields,
            GenericInstances = newGenericInstances,
        };

        return new NamingResult(newModel, [.. symbolsMap]);
    }

    private static void ResolveMembersOfType(
        TypeSymbol type,
        IEnumerable<MethodSymbol> methods,
        IEnumerable<FieldSymbol> fields,
        NamingOptions options,
        Func<TypeId, TypeSymbol> lookupType,
        Dictionary<MethodId, string> methodEmitNames,
        Dictionary<FieldId, string> fieldEmitNames,
        List<SymbolsMapEntry> symbolsMap)
    {
        // 3a. Overload suffixing, per doc 06 §3.3–§3.4, grouped by raw C# name (constructors group
        // under ".ctor"/".cctor" before the _ctor/_cctor rename, exactly like any other overload set).
        var methodBaseCandidates = new Dictionary<MethodId, string>();
        foreach (var group in methods.GroupBy(m => m.Name, StringComparer.Ordinal))
        {
            var members = group.ToArray();
            var mappedBase = CtorMappedName(group.Key);
            var suffixEveryone = options.OverloadNaming == OverloadNaming.Always || members.Length > 1;

            foreach (var m in members)
            {
                methodBaseCandidates[m.Id] = suffixEveryone
                    ? mappedBase + OverloadSuffix(m, lookupType)
                    : mappedBase;
            }
        }

        // 3b. Member-scope collision resolution: methods and fields share one namespace with the
        // doc 06 §3.5 reserved names, resolved in stable-id order.
        var memberEntries = new List<(string Id, string Candidate, bool IsMethod, MethodId? MethodId, FieldId? FieldId, string OriginalName)>();
        foreach (var m in methods)
        {
            memberEntries.Add((m.Id.Value, methodBaseCandidates[m.Id], true, m.Id, null, m.Name));
        }

        foreach (var f in fields)
        {
            memberEntries.Add((f.Id.Value, f.Name, false, null, f.Id, f.Name));
        }

        memberEntries.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));

        var resolved = NameCollisionResolver.Resolve(
            memberEntries.Select(m => m.Candidate).ToArray(),
            alreadyTaken: ZigIdentifiers.ReservedMemberNames,
            isReserved: ZigIdentifiers.HasGeneratedLocalPrefix);

        for (var i = 0; i < memberEntries.Count; i++)
        {
            var (_, candidate, isMethod, methodId, fieldId, originalName) = memberEntries[i];
            var (finalName, renamed) = resolved[i];

            if (isMethod)
            {
                methodEmitNames[methodId!.Value] = finalName;
            }
            else
            {
                fieldEmitNames[fieldId!.Value] = finalName;
            }

            if (renamed)
            {
                // Member scope has no image-prefix step (§3.5's step 1 is flat-scope only), so
                // every member-scope rename is, by construction, a §3.5 step-2/3 suffix.
                symbolsMap.Add(new SymbolsMapEntry(
                    isMethod ? "Method" : "Field",
                    originalName,
                    finalName,
                    $"{type.FullName}.{originalName}",
                    FlatNameResolver.RenameKind.Suffix));
            }
        }
    }

    /// <summary>Doc 06 §3.4: <c>.ctor</c> → <c>_ctor</c>, <c>.cctor</c> → <c>_cctor</c>.</summary>
    private static string CtorMappedName(string rawName) => rawName switch
    {
        ".ctor" => "_ctor",
        ".cctor" => "_cctor",
        _ => rawName,
    };

    /// <summary>Doc 06 §3.3's signature suffix: <c>__</c> + parameter short-type-names joined by
    /// <c>_</c>, ref/out/in-prefixed, empty-parameter-list-safe (<c>Add() → "__"</c>). For a
    /// conversion operator (<see cref="IsCastOperator"/>) the return type is appended as
    /// <c>_to_</c> + its short name (<c>op_Implicit__Single_to_Int32</c>), because C# lets those
    /// overloads differ only by return type. The return type joins the parameters' namespace
    /// disambiguation group, so <c>A.Foo → B.Foo</c> becomes <c>__A_Foo_to_B_Foo</c>.</summary>
    private static string OverloadSuffix(MethodSymbol method, Func<TypeId, TypeSymbol> lookupType)
    {
        var withReturn = IsCastOperator(method.Name);
        if (method.Parameters.IsEmpty && !withReturn)
        {
            return "__";
        }

        ImmutableArray<TypeRef> group = withReturn
            ? [.. method.Parameters.Select(p => p.Type), method.ReturnType]
            : [.. method.Parameters.Select(p => p.Type)];
        var shortNames = ShortTypeNames.DisambiguateGroup(group, lookupType);

        var tokens = method.Parameters.Select((p, i) => ModifierPrefix(p.Modifier) + shortNames[i]);
        var suffix = "__" + string.Join("_", tokens);
        return withReturn ? suffix + "_to_" + shortNames[^1] : suffix;
    }

    /// <summary>The two C# user-defined conversion operators — the only methods C# allows to be
    /// overloaded on return type alone (doc 06 §3.3).</summary>
    private static bool IsCastOperator(string name) => name is "op_Implicit" or "op_Explicit";

    private static string ModifierPrefix(ParamModifier modifier) => modifier switch
    {
        ParamModifier.Ref => "ref_",
        ParamModifier.Out => "out_",
        ParamModifier.In => "in_",
        _ => "",
    };
}
