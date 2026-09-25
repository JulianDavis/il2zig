using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Model.Layout;

/// <summary>
/// I-3 (doc 06 §4): turns raw <c>fieldOffsets</c> values into header-adjusted
/// <see cref="FieldSymbol.Offset"/>s, decides each field's <see cref="FieldStorage"/> (thread-statics
/// are recognised here), and computes every type's <see cref="LayoutStatus"/>. This is the one place
/// the 16-byte header is subtracted; nothing downstream adjusts an offset again.
/// </summary>
/// <remarks>
/// <para><b>Offsets.</b> Instance fields: <c>raw - 16</c> for classes and value types alike (S-2:
/// a value type's offsets, and its <c>instance_size</c>, are in the boxed convention). Statics: raw,
/// relative to the type's static-field block. Literal and thread-static fields: null. An open
/// generic type definition's instance and static offsets are placeholders (all zero on Ethyrial,
/// with <c>instance_size</c> 0), so they are null too.</para>
/// <para><b>Status</b> is the verdict on the type's <b>own</b> declared instance fields. It starts at
/// <see cref="LayoutStatus.Exact"/> and only ever gets worse:</para>
/// <list type="bullet">
/// <item><see cref="LayoutStatus.Approximate"/> — an open generic definition, or an instance field
/// whose size is unknown (<see cref="FieldSizes"/>: generic parameters, generic instances of
/// structs). A by-value struct whose own layout is not <c>Exact</c> does <b>not</b> demote its
/// container: its size is still exact, and how to render it is the emitter's decision (doc 07
/// §4.4).</item>
/// <item><see cref="LayoutStatus.Unknown"/> — any doc 06 §4 guard failing: no usable size record, a
/// missing instance offset, an offset below the header, a field that starts inside the base type's
/// region or ends past <c>instance_size</c>, overlapping fields (explicit layout), an inheritance
/// cycle, an unresolvable base type. Each is a <c>Degraded</c> diagnostic, except overlapping
/// fields: explicit layout is an expected, known-unsupported feature, so that one is a
/// <c>Warning</c>.</item>
/// </list>
/// <para><b>Inheritance.</b> Instance offsets are absolute from the object's start, so a type's own
/// offsets are exact whatever its base is; the base type's status does not propagate (a
/// generic-instance base, <c>class Foo : Bar&lt;int&gt;</c>, does not demote either). A flattened
/// <c>Fields</c> struct needs every type on the base chain to be <c>Exact</c>; the emitter composes
/// that (doc 06 §1.1, doc 13 Q1). What is checked here: every own instance field starts at or after
/// the base type's <c>instance_size</c> when the base is a laid-out definition (on MSVC, IL2CPP's
/// derived C++ struct never reuses the base's tail padding; Ethyrial: 36,911 fields, 0 violations).</para>
/// <para><b>Statics</b> do not affect the status (it describes the instance <c>Fields</c> struct),
/// but a static whose offset falls outside <c>static_fields_size</c> gets a null offset and a
/// diagnostic.</para>
/// </remarks>
public static class FieldLayoutCalculator
{
    private const int MaxExamples = 5;

    /// <summary>
    /// Lays out every type in <paramref name="types"/>. A field's type may refer to any type in the
    /// set; a reference to a type outside it counts as unknown. Diagnostics are aggregated: at most
    /// one per code, plus one <see cref="DiagnosticCodes.LayoutSummary"/>.
    /// </summary>
    public static ImmutableDictionary<TypeId, TypeLayout> Compute(IReadOnlyCollection<LayoutTypeInput> types, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(bag);

        var inputs = new Dictionary<TypeId, LayoutTypeInput>(types.Count);
        foreach (var type in types)
        {
            if (!inputs.TryAdd(type.Id, type))
            {
                throw new ArgumentException($"type id {type.Id} ({type.FullName}) appears twice", nameof(types));
            }
        }

        var problems = new Problems();
        var results = ImmutableDictionary.CreateBuilder<TypeId, TypeLayout>();
        var counts = new int[3];
        var threadStatics = 0;
        foreach (var type in types)
        {
            var layout = Compute(type, inputs, problems);
            results[type.Id] = layout;
            counts[(int)layout.Status]++;
            threadStatics += layout.Fields.Count(f => f.Storage == FieldStorage.ThreadStatic);
        }

        problems.Report(bag);
        bag.Add(Severity.Info, DiagnosticCodes.LayoutSummary,
            $"field layout: {counts[0]:N0} exact, {counts[1]:N0} approximate, {counts[2]:N0} unknown type(s); {threadStatics:N0} thread-static field(s)");
        return results.ToImmutable();
    }

    private static TypeLayout Compute(LayoutTypeInput t, Dictionary<TypeId, LayoutTypeInput> inputs, Problems problems)
    {
        TypeShape? ShapeOf(TypeId id) => inputs.TryGetValue(id, out var input) ? input.Shape : null;

        var shape = t.Shape;
        var status = LayoutStatus.Exact;
        var baseEnd = LayOutBase(t, inputs, problems, ref status);

        var hasInstanceFields = t.Fields.Any(f => FieldOffsetRules.ClassifyStorage(f.Attributes, f.RawOffset) == FieldStorage.Instance);
        var instanceSize = shape.InstanceSize is int s && s >= FieldOffsetRules.ObjectHeaderSize ? s : (int?)null;
        if (shape.IsGenericDefinition)
        {
            status = Worst(status, LayoutStatus.Approximate);
        }
        else if (hasInstanceFields && instanceSize is null)
        {
            status = LayoutStatus.Unknown;
            problems.Add(DiagnosticCodes.LayoutMissingData, t.FullName, $"has instance fields but no usable instance_size ({Show(shape.InstanceSize)})");
        }

        var fields = new FieldLayout[t.Fields.Length];
        var placed = new List<(int Offset, int Size, string Name)>();
        for (var i = 0; i < t.Fields.Length; i++)
        {
            var field = t.Fields[i];
            var storage = FieldOffsetRules.ClassifyStorage(field.Attributes, field.RawOffset);
            fields[i] = storage switch
            {
                FieldStorage.Literal => new FieldLayout(storage, null, null),
                FieldStorage.ThreadStatic => new FieldLayout(storage, null, FieldSizes.Of(field.Type, ShapeOf).Size),
                FieldStorage.Static => LayOutStatic(t, field, ShapeOf, problems),
                _ => LayOutInstance(t, field, instanceSize, baseEnd, ShapeOf, problems, ref status),
            };

            if (storage == FieldStorage.Instance && fields[i] is { Offset: int offset, Size: int size })
            {
                placed.Add((offset, size, field.Name));
            }
        }

        if (!shape.IsGenericDefinition && Overlap(placed) is { } overlap)
        {
            status = LayoutStatus.Unknown;
            problems.Add(DiagnosticCodes.LayoutFieldsOverlap, t.FullName, overlap);
        }

        return new TypeLayout(status, [.. fields]);
    }

    /// <summary>Checks the base type can be resolved and is not part of an inheritance cycle, and
    /// returns its <c>instance_size</c> (where own fields must start) when it is a laid-out
    /// definition. The base's own status never propagates.</summary>
    private static int? LayOutBase(LayoutTypeInput t, Dictionary<TypeId, LayoutTypeInput> inputs, Problems problems, ref LayoutStatus status)
    {
        switch (t.BaseType)
        {
            case null:
                return null;

            case TypeRef.Definition d when inputs.TryGetValue(d.Id, out var baseInput):
            {
                if (IsOnInheritanceCycle(t.Id, inputs))
                {
                    status = LayoutStatus.Unknown;
                    problems.Add(DiagnosticCodes.LayoutCycle, t.FullName, "is part of an inheritance cycle");
                    return null;
                }

                return !baseInput.Shape.IsGenericDefinition
                    && baseInput.Shape.InstanceSize is int size && size >= FieldOffsetRules.ObjectHeaderSize
                        ? size
                        : null;
            }

            // The instantiated base's size depends on its type arguments (libil2cpp computes it at
            // runtime), so there is no boundary to check; the derived type's own offsets are real.
            case TypeRef.GenericInstance gi when inputs.ContainsKey(gi.Open):
                return null;

            default:
                status = LayoutStatus.Unknown;
                problems.Add(DiagnosticCodes.LayoutBaseUnresolvable, t.FullName, $"base type {Describe(t.BaseType)} cannot be resolved");
                return null;
        }
    }

    private static bool IsOnInheritanceCycle(TypeId start, Dictionary<TypeId, LayoutTypeInput> inputs)
    {
        var seen = new HashSet<TypeId>();
        var current = start;
        while (inputs.TryGetValue(current, out var input) && input.BaseType is TypeRef.Definition d)
        {
            if (d.Id == start)
            {
                return true;
            }

            if (!seen.Add(d.Id))
            {
                return false; // a cycle further up the chain that does not include start
            }

            current = d.Id;
        }

        return false;
    }

    private static FieldLayout LayOutStatic(LayoutTypeInput t, LayoutFieldInput field, Func<TypeId, TypeShape?> shapeOf, Problems problems)
    {
        var size = FieldSizes.Of(field.Type, shapeOf).Size;
        if (t.Shape.IsGenericDefinition)
        {
            // Each instantiation has its own static block; the definition's offsets are placeholders.
            return new FieldLayout(FieldStorage.Static, null, size);
        }

        if (field.RawOffset is not int raw || t.StaticSize is not int staticSize)
        {
            problems.Add(DiagnosticCodes.LayoutMissingData, t.FullName,
                $"static field {field.Name}: offset {Show(field.RawOffset)}, static_fields_size {Show(t.StaticSize)}");
            return new FieldLayout(FieldStorage.Static, null, size);
        }

        if (raw >= staticSize || (size is int sz && (long)raw + sz > staticSize))
        {
            problems.Add(DiagnosticCodes.LayoutStaticOutOfRange, t.FullName,
                $"static field {field.Name} at {raw} (size {Show(size)}) is outside static_fields_size {staticSize}");
            return new FieldLayout(FieldStorage.Static, null, size);
        }

        return new FieldLayout(FieldStorage.Static, raw, size);
    }

    private static FieldLayout LayOutInstance(
        LayoutTypeInput t, LayoutFieldInput field, int? instanceSize, int? baseEnd, Func<TypeId, TypeShape?> shapeOf, Problems problems, ref LayoutStatus status)
    {
        var size = FieldSizes.Of(field.Type, shapeOf).Size;

        // Placeholder data (open generic) or nothing to check against (already reported): no offset.
        if (t.Shape.IsGenericDefinition || instanceSize is not int bound)
        {
            return new FieldLayout(FieldStorage.Instance, null, size);
        }

        const int header = FieldOffsetRules.ObjectHeaderSize;
        string? code = null;
        string? failure = null;
        if (field.RawOffset is not int raw)
        {
            (code, failure) = (DiagnosticCodes.LayoutMissingData, $"instance field {field.Name} has no offset");
            raw = 0;
        }
        else if (raw < header)
        {
            (code, failure) = (DiagnosticCodes.LayoutOffsetBelowHeader, $"instance field {field.Name} at raw offset {raw} (< {header})");
        }
        else if (baseEnd is int end && raw < end)
        {
            (code, failure) = (DiagnosticCodes.LayoutFieldBeforeBaseEnd, $"instance field {field.Name} at raw offset {raw} starts inside the base type's {end} bytes");
        }
        else if (raw >= bound || (size is int sz && (long)raw + sz > bound))
        {
            (code, failure) = (DiagnosticCodes.LayoutFieldExceedsInstanceSize, $"instance field {field.Name} at raw offset {raw} (size {Show(size)}) ends past instance_size {bound}");
        }

        if (code is not null)
        {
            status = LayoutStatus.Unknown;
            problems.Add(code, t.FullName, failure!);
            return new FieldLayout(FieldStorage.Instance, null, size);
        }

        if (size is null)
        {
            status = Worst(status, LayoutStatus.Approximate);
        }

        return new FieldLayout(FieldStorage.Instance, raw - header, size);
    }

    /// <summary>The first overlap between two placed instance fields, described, or null.</summary>
    private static string? Overlap(List<(int Offset, int Size, string Name)> placed)
    {
        if (placed.Count < 2)
        {
            return null;
        }

        placed.Sort((a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : a.Size.CompareTo(b.Size));
        var end = placed[0].Offset + placed[0].Size;
        var endName = placed[0].Name;
        for (var i = 1; i < placed.Count; i++)
        {
            var (offset, size, name) = placed[i];
            if (offset < end)
            {
                return $"field {name} at +{offset} overlaps {endName} (ends at +{end}) — explicit layout";
            }

            if (offset + size > end)
            {
                end = offset + size;
                endName = name;
            }
        }

        return null;
    }

    private static LayoutStatus Worst(LayoutStatus a, LayoutStatus b) => (LayoutStatus)Math.Max((int)a, (int)b);

    private static string Show(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";

    private static string Describe(TypeRef? type) => type switch
    {
        TypeRef.Opaque o => $"{o.OriginalName} (opaque: {o.Reason})",
        TypeRef.Definition d => $"{d.Id} (not in the model)",
        TypeRef.GenericInstance gi => $"generic instance of {gi.Open} (not in the model)",
        null => "none",
        _ => type.GetType().Name,
    };

    /// <summary>Problems collected per code, reported once per code.</summary>
    private sealed class Problems
    {
        private static readonly (string Code, Severity Severity, string What, string Suggestion)[] Catalogue =
        [
            (DiagnosticCodes.LayoutMissingData, Severity.Degraded,
                "a size record or field offset is missing; these types are emitted opaque",
                "the binary has no layout data for these types. Check `il2zig inspect`'s registration section; if many types are affected, the registration structs may be wrong."),
            (DiagnosticCodes.LayoutOffsetBelowHeader, Severity.Degraded,
                "an instance field offset lies inside the 16-byte object header; these types are emitted opaque",
                "real IL2CPP output never does this. If many types are affected, the field-offset mode is probably wrong: try --field-offset-mode pointers|values."),
            (DiagnosticCodes.LayoutFieldBeforeBaseEnd, Severity.Degraded,
                "an instance field starts inside its base type's fields; these types are emitted opaque",
                "the offsets or the base type's size are inconsistent. If many types are affected, the field-offset mode or registration structs are probably wrong."),
            (DiagnosticCodes.LayoutFieldExceedsInstanceSize, Severity.Degraded,
                "an instance field ends past instance_size; these types are emitted opaque",
                "the offsets and sizes are inconsistent. If many types are affected, the field-offset mode or registration structs are probably wrong: try --field-offset-mode pointers|values."),
            (DiagnosticCodes.LayoutFieldsOverlap, Severity.Warning,
                "instance fields overlap ([FieldOffset] explicit layout); these types are emitted opaque until union support (M7)",
                "read these fields at runtime through il2cpp_field_get_value, or by the per-field offsets in symbols.json."),
            (DiagnosticCodes.LayoutStaticOutOfRange, Severity.Degraded,
                "a static field lies outside static_fields_size; those fields get no offset",
                "read these statics at runtime through il2cpp_field_static_get_value."),
            (DiagnosticCodes.LayoutCycle, Severity.Degraded,
                "an inheritance cycle; these types are emitted opaque",
                "IL2CPP cannot load such types, so the metadata is probably corrupt or wrongly decrypted."),
            (DiagnosticCodes.LayoutBaseUnresolvable, Severity.Degraded,
                "the base type could not be resolved; these types are emitted opaque",
                "see the type-resolution diagnostics (IL2200-IL2219) for why the base type is unresolved."),
        ];

        private readonly Dictionary<string, (int Count, HashSet<string> Types, List<string> Examples)> _byCode = new(StringComparer.Ordinal);

        public void Add(string code, string typeName, string detail)
        {
            if (!_byCode.TryGetValue(code, out var p))
            {
                _byCode[code] = p = (0, new HashSet<string>(StringComparer.Ordinal), []);
            }

            p.Types.Add(typeName);
            if (p.Examples.Count < MaxExamples)
            {
                p.Examples.Add($"{typeName}: {detail}");
            }

            _byCode[code] = p with { Count = p.Count + 1 };
        }

        public void Report(DiagnosticBag bag)
        {
            foreach (var (code, severity, what, suggestion) in Catalogue)
            {
                if (_byCode.TryGetValue(code, out var p))
                {
                    bag.Add(severity, code,
                        $"{p.Count:N0} occurrence(s) in {p.Types.Count:N0} type(s): {what}",
                        context: string.Join("; ", p.Examples),
                        suggestion: suggestion);
                }
            }
        }
    }
}
