using System.Collections.Frozen;
using System.Collections.Immutable;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>How one type definition appears in the generated tree. Decided once, here, because the
/// type emitter, the member emitter and every type expression that names the type must agree.</summary>
public enum ZigTypeForm
{
    /// <summary><see cref="Emission.None"/>: no declaration. References degrade (doc 06 §6).</summary>
    NotEmitted,

    /// <summary>A class or delegate: <c>extern struct { klass, monitor, fields: Fields }</c> (doc 07 §4.1).
    /// Referenced as <c>?*T</c>.</summary>
    ReferenceStruct,

    /// <summary>A struct with a known unboxed size: the <c>extern struct</c> <i>is</i> the fields, plus a
    /// nested <c>Boxed</c> (doc 07 §4.3). A struct whose own layout is not <see cref="LayoutStatus.Exact"/>
    /// still has this form: its size is known even when its field offsets are not, so it is emitted
    /// with the fields that can be trusted and byte padding for the rest, and stays usable by value.</summary>
    ValueStruct,

    /// <summary><c>enum(tag) { …, _ }</c> (doc 07 §4.3).</summary>
    Enum,

    /// <summary><c>opaque { … }</c>: an interface, an open generic definition, a class whose layout is
    /// <see cref="LayoutStatus.Unknown"/>, or anything without a usable size (doc 07 §4.4). Methods and
    /// <c>klassOf</c> are still emitted; only fields are not.</summary>
    Opaque,
}

/// <summary>
/// Read-only lookups over one filtered, named <see cref="SymbolModel"/>, shared by every part of the
/// Zig emitter. Built once per run; safe to read from many threads (the emitter renders shards in
/// parallel, doc 07 §10).
/// </summary>
public sealed class EmitContext
{
    /// <summary>Container-level names every shard file declares besides its types (doc 07 §2.2): the
    /// import aliases. Nothing else emitted at file scope may use them, and a parameter or local
    /// may not shadow them. Source of truth is <see cref="FlatNameResolver.ReservedFlatNames"/>
    /// (doc 06 §3.2's naming pass reserves the same set before this constructor ever sees a type),
    /// re-exposed here under the emitter's own name because doc 07 is where readers expect it.</summary>
    public static readonly FrozenSet<string> ShardFileScopeNames = FlatNameResolver.ReservedFlatNames;

    private readonly FrozenDictionary<TypeId, TypeSymbol> _types;
    private readonly FrozenDictionary<FieldId, FieldSymbol> _fields;
    private readonly FrozenDictionary<MethodId, MethodSymbol> _methods;
    private readonly FrozenDictionary<ImageId, ImageSymbol> _images;
    private readonly FrozenDictionary<TypeId, ZigTypeForm> _forms;

    public EmitContext(SymbolModel model, ImmutableArray<SymbolsMapEntry> symbolsMap, ZigEmitOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);

        Model = model;
        SymbolsMap = symbolsMap.IsDefault ? [] : symbolsMap;
        Options = options;
        _types = model.Types.ToFrozenDictionary(t => t.Id);
        _fields = model.Fields.ToFrozenDictionary(f => f.Id);
        _methods = model.Methods.ToFrozenDictionary(m => m.Id);
        _images = model.Images.ToFrozenDictionary(i => i.Id);
        _forms = model.Types.ToFrozenDictionary(t => t.Id, ComputeForm);

        foreach (var t in model.Types)
        {
            if (t.FlatName is null)
            {
                throw new ArgumentException($"type {t.FullName} has no FlatName: run NamingPass before emitting", nameof(model));
            }

            if (t.Emit != Emission.None && ShardFileScopeNames.Contains(t.FlatName))
            {
                throw new ArgumentException(
                    $"type {t.FullName} has the flat name '{t.FlatName}', which is reserved at shard file scope", nameof(model));
            }
        }
    }

    public SymbolModel Model { get; }

    public ImmutableArray<SymbolsMapEntry> SymbolsMap { get; }

    public ZigEmitOptions Options { get; }

    public TypeSymbol Type(TypeId id) => _types[id];

    public TypeSymbol? TryType(TypeId id) => _types.GetValueOrDefault(id);

    public FieldSymbol Field(FieldId id) => _fields[id];

    public MethodSymbol Method(MethodId id) => _methods[id];

    public ImageSymbol Image(ImageId id) => _images[id];

    /// <summary>How <paramref name="id"/> is emitted. See <see cref="ZigTypeForm"/>.</summary>
    public ZigTypeForm FormOf(TypeId id) => _forms.TryGetValue(id, out var form) ? form : ZigTypeForm.NotEmitted;

    /// <summary>The type's identifier as it appears in Zig source: its <see cref="TypeSymbol.FlatName"/>,
    /// <c>@"…"</c>-quoted when needed (doc 06 §3.1).</summary>
    public static string Ident(TypeSymbol type) => ZigIdentifiers.Format(type.FlatName!);

    /// <summary>A member's identifier as it appears in Zig source: its <c>EmitName</c>, quoted when needed.</summary>
    public static string Ident(string emitName) => ZigIdentifiers.Format(emitName);

    /// <summary>The adapter <see cref="FieldSizes.Of"/> wants.</summary>
    public TypeShape? Shape(TypeId id) => _types.TryGetValue(id, out var t) ? TypeShape.From(t) : null;

    /// <summary>The size of a value of <paramref name="type"/> embedded in memory, or <see langword="null"/>.</summary>
    public int? SizeOf(TypeRef type) => FieldSizes.Of(type, Shape).Size;

    /// <summary><c>System.String</c> in the core library: emitted as <c>il2cpp.Il2CppString</c>.</summary>
    public static bool IsSystemString(TypeSymbol t) => t.Namespace == "System" && t.Name == "String" && t.DeclaringType is null;

    /// <summary><c>System.Object</c> in the core library: emitted as <c>il2cpp.Il2CppObject</c>.</summary>
    public static bool IsSystemObject(TypeSymbol t) => t.Namespace == "System" && t.Name == "Object" && t.DeclaringType is null;

    private static ZigTypeForm ComputeForm(TypeSymbol t)
    {
        if (t.Emit == Emission.None)
        {
            return ZigTypeForm.NotEmitted;
        }

        var genericDefinition = (t.Flags & TypeFlags.Generic) != 0;
        switch (t.Kind)
        {
            case TypeKind.Enum:
                return t.Enum is { } e && FieldSizes.OfPrimitive(e.UnderlyingType) is not null
                                       && e.UnderlyingType is not (PrimitiveKind.F32 or PrimitiveKind.F64)
                    ? ZigTypeForm.Enum
                    : ZigTypeForm.Opaque;

            case TypeKind.Interface:
                return ZigTypeForm.Opaque;

            case TypeKind.Struct:
                return !genericDefinition && t.InstanceSize > FieldOffsetRules.ObjectHeaderSize
                    ? ZigTypeForm.ValueStruct
                    : ZigTypeForm.Opaque;

            default: // Class, Delegate
                return !genericDefinition && t.Layout != LayoutStatus.Unknown
                                          && t.InstanceSize >= FieldOffsetRules.ObjectHeaderSize
                    ? ZigTypeForm.ReferenceStruct
                    : ZigTypeForm.Opaque;
        }
    }
}
