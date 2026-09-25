using System.Collections.Immutable;
using System.Reflection;

namespace Il2Zig.Core.Model.Layout;

/// <summary>
/// What the size oracle (<see cref="FieldSizes"/>) needs to know about a type that some field
/// refers to. Deliberately tiny, and derivable from a <see cref="TypeSymbol"/> with
/// <see cref="From"/>, so the emitter can reuse exactly the same sizing rules the calculator used.
/// </summary>
/// <param name="Kind">Class, struct, enum, interface or delegate.</param>
/// <param name="InstanceSize"><c>Il2CppTypeDefinitionSizes.instance_size</c> (boxed, header
/// included, for value types — S-2), or <see langword="null"/> without a size record.</param>
/// <param name="EnumUnderlying">An enum's underlying primitive; <see langword="null"/> otherwise
/// (or when unknown).</param>
/// <param name="IsGenericDefinition">An open generic type definition (it, or a type it is nested
/// in, has generic parameters). Its <c>instance_size</c> and instance offsets are placeholders.</param>
public readonly record struct TypeShape(TypeKind Kind, int? InstanceSize, PrimitiveKind? EnumUnderlying, bool IsGenericDefinition)
{
    public static TypeShape From(TypeSymbol type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new TypeShape(type.Kind, type.InstanceSize, type.Enum?.UnderlyingType, (type.Flags & TypeFlags.Generic) != 0);
    }
}

/// <summary>One declared field, as the layout calculator sees it.</summary>
/// <param name="Name">The field's name — for diagnostics only.</param>
/// <param name="Type">The field's type.</param>
/// <param name="Attributes">The raw ECMA-335 attributes (<c>Static</c>, <c>Literal</c> decide the
/// storage class).</param>
/// <param name="RawOffset">The value straight out of <c>Il2CppMetadataRegistration.fieldOffsets</c>
/// (<see cref="Resolve.ResolvedImage.GetFieldOffset"/>) — unadjusted, sentinel bits included — or
/// <see langword="null"/> when the binary has none.</param>
public sealed record LayoutFieldInput(string Name, TypeRef Type, FieldAttributes Attributes, int? RawOffset);

/// <summary>One type, as the layout calculator sees it.</summary>
/// <param name="Id">The type's id; <see cref="TypeRef.Definition"/>s and
/// <see cref="TypeRef.GenericInstance"/>s elsewhere in the input refer to it by this.</param>
/// <param name="FullName">For diagnostics only.</param>
/// <param name="Shape">Kind, sizes, generic-ness.</param>
/// <param name="BaseType">The base type, or <see langword="null"/> (<c>System.Object</c>,
/// interfaces).</param>
/// <param name="StaticSize"><c>Il2CppTypeDefinitionSizes.static_fields_size</c>, or
/// <see langword="null"/>.</param>
/// <param name="Fields">Declared fields, in metadata order. The result's
/// <see cref="TypeLayout.Fields"/> is parallel to this.</param>
public sealed record LayoutTypeInput(
    TypeId Id,
    string FullName,
    TypeShape Shape,
    TypeRef? BaseType,
    int? StaticSize,
    ImmutableArray<LayoutFieldInput> Fields)
{
    /// <summary>
    /// Builds the calculator's input for one model type: its declared fields (in
    /// <see cref="TypeSymbol.Fields"/> order) and each one's raw <c>fieldOffsets</c> value, in the
    /// same order. This is the integration seam for <c>SymbolModelBuilder</c>: it already has the
    /// type, its field symbols and <see cref="Resolve.ResolvedImage.GetFieldOffset"/>.
    /// </summary>
    public static LayoutTypeInput From(TypeSymbol type, IReadOnlyList<FieldSymbol> fields, IReadOnlyList<int?> rawOffsets)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(rawOffsets);
        if (fields.Count != rawOffsets.Count)
        {
            throw new ArgumentException($"{fields.Count} fields but {rawOffsets.Count} raw offsets", nameof(rawOffsets));
        }

        var inputs = ImmutableArray.CreateBuilder<LayoutFieldInput>(fields.Count);
        for (var i = 0; i < fields.Count; i++)
        {
            inputs.Add(new LayoutFieldInput(fields[i].Name, fields[i].Type, fields[i].Attributes, rawOffsets[i]));
        }

        return new LayoutTypeInput(type.Id, type.FullName, TypeShape.From(type), type.BaseType, type.StaticSize, inputs.MoveToImmutable());
    }
}

/// <summary>The calculator's verdict on one field.</summary>
/// <param name="Storage">Where the field lives. <see cref="FieldStorage.ThreadStatic"/> is decided
/// here, from the offset's sentinel bit — the metadata has no attribute for it.</param>
/// <param name="Offset">What goes into <see cref="FieldSymbol.Offset"/>: header-adjusted for instance
/// fields, raw for statics, <see langword="null"/> for literal and thread-static fields and whenever
/// the offset is a placeholder or failed a guard (doc 06 §4).</param>
/// <param name="Size">The field's size in its declaring type's memory, when known
/// (<see cref="FieldSizes"/>); <see langword="null"/> for literals and unknown sizes.</param>
public sealed record FieldLayout(FieldStorage Storage, int? Offset, int? Size);

/// <summary>The calculator's verdict on one type.</summary>
/// <param name="Status">What goes into <see cref="TypeSymbol.Layout"/>: the worse of
/// <paramref name="OwnStatus"/> and the base type's <see cref="Status"/>, so <c>Exact</c> promises that
/// the <b>whole</b> instance, inherited fields included, is known (doc 13 Q1 leans towards
/// flattening inherited fields into one <c>Fields</c> struct).</param>
/// <param name="OwnStatus">The same verdict for this type's declared instance fields alone, ignoring
/// the base type. Its offsets are absolute, so they stay correct whatever the base is; an emitter
/// that nests or pads the inherited region instead of flattening it could use this.</param>
/// <param name="Fields">Parallel to <see cref="LayoutTypeInput.Fields"/>.</param>
public sealed record TypeLayout(LayoutStatus Status, LayoutStatus OwnStatus, ImmutableArray<FieldLayout> Fields);
