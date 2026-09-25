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
/// <para><b>Status.</b> A type's own verdict (<see cref="TypeLayout.OwnStatus"/>) starts at
/// <see cref="LayoutStatus.Exact"/> and only ever gets worse:</para>
/// <list type="bullet">
/// <item><see cref="LayoutStatus.Approximate"/> — an open generic definition; an instance field
/// whose size is unknown (<see cref="FieldSizes"/>: generic parameters, generic instances of
/// structs); or a by-value struct field whose struct is not itself <c>Exact</c>.</item>
/// <item><see cref="LayoutStatus.Unknown"/> plus a <c>Degraded</c> diagnostic — any doc 06 §4 guard
/// failing: no usable size record, a missing instance offset, an offset below the header, a field
/// that starts inside the base type's region or ends past <c>instance_size</c>, overlapping fields
/// (explicit layout), a by-value or inheritance cycle.</item>
/// </list>
/// <para><b>Inheritance.</b> Instance offsets are absolute from the object's start, so a type's own
/// fields sit after its base type's (checked: every own instance field must start at or after the
/// base's <c>instance_size</c> — on MSVC, IL2CPP's derived C++ struct never reuses the base's tail
/// padding; Ethyrial: 36,911 fields, 0 violations). <see cref="TypeLayout.Status"/>, which is what
/// <see cref="TypeSymbol.Layout"/> gets, is the worse of the type's own verdict and its base type's
/// <see cref="TypeLayout.Status"/>: <c>Exact</c> means the entire instance — every inherited field
/// too — is known, which is what a flattened <c>Fields</c> struct (doc 13 Q1's leaning) needs. A base
/// that is a generic instance (<c>class Foo : Bar&lt;int&gt;</c>) has an unknown layout here, so
/// such a type is at best <c>Approximate</c>.</para>
/// <para><b>Statics</b> do not affect the status (it describes the instance <c>Fields</c> struct),
/// but a static whose offset falls outside <c>static_fields_size</c> gets a null offset and a
/// diagnostic.</para>
/// </remarks>
public static class FieldLayoutCalculator
{
    /// <summary>
    /// Lays out every type in <paramref name="types"/>. A field's type may refer to any type in the
    /// set; a reference to a type outside it counts as unknown. Diagnostics are aggregated: at most
    /// one per code, plus one <see cref="DiagnosticCodes.LayoutSummary"/>.
    /// </summary>
    public static ImmutableDictionary<TypeId, TypeLayout> Compute(IReadOnlyCollection<LayoutTypeInput> types, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(bag);

        var run = new Run(types);
        foreach (var type in types)
        {
            run.Get(type.Id);
        }

        run.Report(bag);
        return run.Results.ToImmutableDictionary();
    }

    private sealed class Run
    {
        private const int MaxExamples = 5;

        private readonly Dictionary<TypeId, LayoutTypeInput> _inputs;
        private readonly List<TypeId> _stack = [];
        private readonly HashSet<TypeId> _onStack = [];
        private readonly HashSet<TypeId> _poisoned = [];
        private readonly Dictionary<string, Problem> _problems = new(StringComparer.Ordinal);
        private readonly List<LayoutTypeInput> _order = [];

        public Run(IReadOnlyCollection<LayoutTypeInput> types)
        {
            _inputs = new Dictionary<TypeId, LayoutTypeInput>(types.Count);
            foreach (var type in types)
            {
                if (!_inputs.TryAdd(type.Id, type))
                {
                    throw new ArgumentException($"type id {type.Id} ({type.FullName}) appears twice", nameof(types));
                }

                _order.Add(type);
            }
        }

        public Dictionary<TypeId, TypeLayout> Results { get; } = [];

        private TypeShape? ShapeOf(TypeId id) => _inputs.TryGetValue(id, out var input) ? input.Shape : null;

        /// <summary>The finished layout of <paramref name="id"/>, or <see langword="null"/> when
        /// <paramref name="id"/> is already being computed further up the stack (a cycle) — every type
        /// on that cycle is then poisoned to <see cref="LayoutStatus.Unknown"/>.</summary>
        public TypeLayout? Get(TypeId id)
        {
            if (Results.TryGetValue(id, out var done))
            {
                return done;
            }

            if (_onStack.Contains(id))
            {
                var start = _stack.IndexOf(id);
                for (var i = start; i < _stack.Count; i++)
                {
                    _poisoned.Add(_stack[i]);
                }

                return null;
            }

            var input = _inputs[id];
            _stack.Add(id);
            _onStack.Add(id);
            var layout = Compute(input);
            _stack.RemoveAt(_stack.Count - 1);
            _onStack.Remove(id);

            if (_poisoned.Contains(id))
            {
                AddProblem(DiagnosticCodes.LayoutCycle, input.FullName, "is part of a by-value or inheritance cycle");
                layout = layout with { Status = LayoutStatus.Unknown, OwnStatus = LayoutStatus.Unknown };
            }

            Results[id] = layout;
            return layout;
        }

        private TypeLayout Compute(LayoutTypeInput t)
        {
            var (baseStatus, baseEnd) = LayOutBase(t);

            var shape = t.Shape;
            var own = LayoutStatus.Exact;
            var fields = new FieldLayout[t.Fields.Length];
            var hasInstanceFields = false;
            for (var i = 0; i < t.Fields.Length; i++)
            {
                hasInstanceFields |= FieldOffsetRules.ClassifyStorage(t.Fields[i].Attributes, t.Fields[i].RawOffset) == FieldStorage.Instance;
            }

            var instanceSize = shape.InstanceSize is int s && s >= FieldOffsetRules.ObjectHeaderSize ? s : (int?)null;
            if (shape.IsGenericDefinition)
            {
                own = LayoutStatus.Approximate;
            }
            else if (hasInstanceFields && instanceSize is null)
            {
                own = LayoutStatus.Unknown;
                AddProblem(DiagnosticCodes.LayoutMissingData, t.FullName, $"has instance fields but no usable instance_size ({Show(shape.InstanceSize)})");
            }

            var placed = new List<(int Offset, int Size, string Name)>();
            for (var i = 0; i < t.Fields.Length; i++)
            {
                var field = t.Fields[i];
                var storage = FieldOffsetRules.ClassifyStorage(field.Attributes, field.RawOffset);
                switch (storage)
                {
                    case FieldStorage.Literal:
                        fields[i] = new FieldLayout(storage, null, null);
                        break;

                    case FieldStorage.ThreadStatic:
                        fields[i] = new FieldLayout(storage, null, FieldSizes.Of(field.Type, ShapeOf).Size);
                        break;

                    case FieldStorage.Static:
                        fields[i] = LayOutStatic(t, field);
                        break;

                    default:
                        fields[i] = LayOutInstance(t, field, instanceSize, baseEnd, ref own);
                        if (fields[i] is { Offset: int offset, Size: int size })
                        {
                            placed.Add((offset, size, field.Name));
                        }

                        break;
                }
            }

            if (!shape.IsGenericDefinition && Overlap(placed) is { } overlap)
            {
                own = LayoutStatus.Unknown;
                AddProblem(DiagnosticCodes.LayoutFieldsOverlap, t.FullName, overlap);
            }

            return new TypeLayout(Worst(own, baseStatus), own, [.. fields]);
        }

        private (LayoutStatus Status, int? End) LayOutBase(LayoutTypeInput t)
        {
            switch (t.BaseType)
            {
                case null:
                    return (LayoutStatus.Exact, null);

                case TypeRef.Definition d when _inputs.TryGetValue(d.Id, out var baseInput):
                {
                    var baseLayout = Get(d.Id);
                    if (baseLayout is null)
                    {
                        _poisoned.Add(t.Id);
                        return (LayoutStatus.Unknown, null);
                    }

                    var end = !baseInput.Shape.IsGenericDefinition
                        && baseInput.Shape.InstanceSize is int size && size >= FieldOffsetRules.ObjectHeaderSize
                            ? size
                            : (int?)null;
                    return (baseLayout.Status, end);
                }

                // The instantiated base's layout depends on its type arguments; libil2cpp computes it
                // at runtime. The derived type's own offsets are still real (it is concrete), so this
                // is Approximate, not Unknown.
                case TypeRef.GenericInstance gi when _inputs.ContainsKey(gi.Open):
                    return (LayoutStatus.Approximate, null);

                default:
                    AddProblem(DiagnosticCodes.LayoutBaseUnresolvable, t.FullName, $"base type {Describe(t.BaseType)} cannot be laid out");
                    return (LayoutStatus.Unknown, null);
            }
        }

        private FieldLayout LayOutStatic(LayoutTypeInput t, LayoutFieldInput field)
        {
            var size = FieldSizes.Of(field.Type, ShapeOf).Size;
            if (t.Shape.IsGenericDefinition)
            {
                // Each instantiation has its own static block; the definition's offsets are placeholders.
                return new FieldLayout(FieldStorage.Static, null, size);
            }

            if (field.RawOffset is not int raw || t.StaticSize is not int staticSize)
            {
                AddProblem(DiagnosticCodes.LayoutMissingData, t.FullName,
                    $"static field {field.Name}: offset {Show(field.RawOffset)}, static_fields_size {Show(t.StaticSize)}");
                return new FieldLayout(FieldStorage.Static, null, size);
            }

            if (raw >= staticSize || (size is int sz && (long)raw + sz > staticSize))
            {
                AddProblem(DiagnosticCodes.LayoutStaticOutOfRange, t.FullName,
                    $"static field {field.Name} at {raw} (size {Show(size)}) is outside static_fields_size {staticSize}");
                return new FieldLayout(FieldStorage.Static, null, size);
            }

            return new FieldLayout(FieldStorage.Static, raw, size);
        }

        private FieldLayout LayOutInstance(LayoutTypeInput t, LayoutFieldInput field, int? instanceSize, int? baseEnd, ref LayoutStatus own)
        {
            var fieldSize = FieldSizes.Of(field.Type, ShapeOf);
            var size = fieldSize.Size;

            // Placeholder data (open generic) or nothing to check against (already reported): no offset.
            if (t.Shape.IsGenericDefinition || instanceSize is not int bound)
            {
                return new FieldLayout(FieldStorage.Instance, null, size);
            }

            const int header = FieldOffsetRules.ObjectHeaderSize;
            string? failure = null;
            string? code = null;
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

            if (failure is not null)
            {
                own = LayoutStatus.Unknown;
                AddProblem(code!, t.FullName, failure);
                return new FieldLayout(FieldStorage.Instance, null, size);
            }

            if (size is null)
            {
                own = Worst(own, LayoutStatus.Approximate);
            }

            if (fieldSize.ByValueStruct is TypeId nested)
            {
                var nestedLayout = Get(nested);
                if (nestedLayout is null)
                {
                    _poisoned.Add(t.Id);
                }
                else if (nestedLayout.Status != LayoutStatus.Exact)
                {
                    // Its size is still exact (instance_size), but its contents can't be emitted as
                    // an exact struct, so neither can this one's.
                    own = Worst(own, LayoutStatus.Approximate);
                }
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

        private void AddProblem(string code, string typeName, string detail)
        {
            if (!_problems.TryGetValue(code, out var problem))
            {
                _problems[code] = problem = new Problem();
            }

            problem.Count++;
            problem.Types.Add(typeName);
            if (problem.Examples.Count < MaxExamples)
            {
                problem.Examples.Add($"{typeName}: {detail}");
            }
        }

        public void Report(DiagnosticBag bag)
        {
            foreach (var (code, what, suggestion) in Catalogue)
            {
                if (!_problems.TryGetValue(code, out var p))
                {
                    continue;
                }

                bag.Add(Severity.Degraded, code,
                    $"{p.Count:N0} occurrence(s) in {p.Types.Count:N0} type(s): {what}",
                    context: string.Join("; ", p.Examples),
                    suggestion: suggestion);
            }

            var counts = new int[3];
            var threadStatics = 0;
            foreach (var input in _order)
            {
                var layout = Results[input.Id];
                counts[(int)layout.Status]++;
                threadStatics += layout.Fields.Count(f => f.Storage == FieldStorage.ThreadStatic);
            }

            bag.Add(Severity.Info, DiagnosticCodes.LayoutSummary,
                $"field layout: {counts[0]:N0} exact, {counts[1]:N0} approximate, {counts[2]:N0} unknown type(s); {threadStatics:N0} thread-static field(s)");
        }

        private static readonly (string Code, string What, string Suggestion)[] Catalogue =
        [
            (DiagnosticCodes.LayoutMissingData,
                "a size record or field offset is missing; these types are emitted opaque",
                "the binary has no layout data for these types. Check `il2zig inspect`'s registration section; if many types are affected, the registration structs may be wrong."),
            (DiagnosticCodes.LayoutOffsetBelowHeader,
                "an instance field offset lies inside the 16-byte object header; these types are emitted opaque",
                "real IL2CPP output never does this. If many types are affected, the field-offset mode is probably wrong: try --field-offset-mode pointers|values."),
            (DiagnosticCodes.LayoutFieldBeforeBaseEnd,
                "an instance field starts inside its base type's fields; these types are emitted opaque",
                "the offsets or the base type's size are inconsistent. If many types are affected, the field-offset mode or registration structs are probably wrong."),
            (DiagnosticCodes.LayoutFieldExceedsInstanceSize,
                "an instance field ends past instance_size; these types are emitted opaque",
                "the offsets and sizes are inconsistent. If many types are affected, the field-offset mode or registration structs are probably wrong: try --field-offset-mode pointers|values."),
            (DiagnosticCodes.LayoutFieldsOverlap,
                "instance fields overlap ([FieldOffset] explicit layout); these types are emitted opaque until union support (M7)",
                "read these fields at runtime through il2cpp_field_get_value, or by the per-field offsets in symbols.json."),
            (DiagnosticCodes.LayoutStaticOutOfRange,
                "a static field lies outside static_fields_size; those fields get no offset",
                "read these statics at runtime through il2cpp_field_static_get_value."),
            (DiagnosticCodes.LayoutCycle,
                "a by-value struct or inheritance cycle; these types are emitted opaque",
                "IL2CPP cannot load such types, so the metadata is probably corrupt or wrongly decrypted."),
            (DiagnosticCodes.LayoutBaseUnresolvable,
                "the base type could not be resolved; these types are emitted opaque",
                "see the type-resolution diagnostics (IL2200-IL2219) for why the base type is unresolved."),
        ];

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

        private sealed class Problem
        {
            public int Count { get; set; }

            public HashSet<string> Types { get; } = new(StringComparer.Ordinal);

            public List<string> Examples { get; } = [];
        }
    }
}
