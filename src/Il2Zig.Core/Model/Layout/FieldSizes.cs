namespace Il2Zig.Core.Model.Layout;

/// <summary>How big a field of a given type is, embedded in its declaring type's memory, and — for a
/// by-value struct — which struct it embeds.</summary>
/// <param name="Size">Bytes, or <see langword="null"/> when not statically knowable.</param>
/// <param name="ByValueStruct">The embedded struct's id when the field holds a non-enum struct by
/// value, so the caller can take that struct's own layout status into account; otherwise
/// <see langword="null"/>.</param>
/// <param name="UnknownReason">Why <paramref name="Size"/> is null, for doc comments and
/// diagnostics.</param>
public readonly record struct FieldSize(int? Size, TypeId? ByValueStruct, string? UnknownReason)
{
    internal static FieldSize Known(int size) => new(size, null, null);

    internal static FieldSize Unknown(string reason) => new(null, null, reason);
}

/// <summary>
/// The size oracle for doc 06 §4's guards, following libil2cpp's own
/// <c>FieldLayout::GetTypeSizeAndAlignment</c> (<c>metadata/FieldLayout.cpp</c>, Unity 6000.3):
/// primitives by kind; references, pointers, arrays and byrefs are one pointer (8 bytes, x64 only —
/// ADR-0005); an enum is its underlying primitive (including an enum nested in a generic type, reached
/// as a generic instance); a by-value struct is its <c>instance_size</c> minus the 16-byte header
/// (<c>Class::GetValueSize</c> — the boxed size less <c>sizeof(Il2CppObject)</c>, S-2).
/// </summary>
/// <remarks>
/// Deliberately returns "unknown" where libil2cpp would compute an answer at runtime that this
/// project cannot reproduce from definitions alone: a generic parameter (<c>T</c> may be a 1-byte
/// struct or a reference), a generic instance of a struct (<c>Nullable&lt;int&gt;</c>,
/// <c>KeyValuePair&lt;K,V&gt;</c> — its size depends on its arguments' layout), an open generic struct
/// definition (placeholder <c>instance_size</c>), and anything opaque. Doc 13 R2: when in doubt, say
/// unknown rather than guess.
/// </remarks>
public static class FieldSizes
{
    /// <summary>x64 only (ADR-0005).</summary>
    public const int PointerSize = 8;

    /// <summary>The size of a primitive, or <see langword="null"/> for <see cref="PrimitiveKind.Void"/>.</summary>
    public static int? OfPrimitive(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Bool or PrimitiveKind.I8 or PrimitiveKind.U8 => 1,
        PrimitiveKind.Char or PrimitiveKind.I16 or PrimitiveKind.U16 => 2,
        PrimitiveKind.I32 or PrimitiveKind.U32 or PrimitiveKind.F32 => 4,
        PrimitiveKind.I64 or PrimitiveKind.U64 or PrimitiveKind.F64 => 8,
        PrimitiveKind.IntPtr or PrimitiveKind.UIntPtr => PointerSize,
        _ => null,
    };

    /// <summary>
    /// The size of a field of type <paramref name="type"/>. <paramref name="lookup"/> answers for
    /// every <see cref="TypeId"/> in the model, and returns <see langword="null"/> for one it does not
    /// know (which makes the size unknown, never a guess).
    /// </summary>
    public static FieldSize Of(TypeRef type, Func<TypeId, TypeShape?> lookup)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(lookup);

        switch (type)
        {
            case TypeRef.Primitive p:
                return OfPrimitive(p.Kind) is int size ? FieldSize.Known(size) : FieldSize.Unknown("a void-typed field");

            case TypeRef.Pointer or TypeRef.ByRef or TypeRef.SzArray or TypeRef.MdArray:
                return FieldSize.Known(PointerSize);

            case TypeRef.GenericParameter g:
                return FieldSize.Unknown($"generic parameter {g.Name} has no fixed size");

            case TypeRef.Opaque o:
                return FieldSize.Unknown($"unresolved type {o.OriginalName}");

            case TypeRef.Definition d:
            {
                if (lookup(d.Id) is not { } shape)
                {
                    return FieldSize.Unknown($"type {d.Id} is not in the model");
                }

                return shape.Kind switch
                {
                    TypeKind.Class or TypeKind.Interface or TypeKind.Delegate => FieldSize.Known(PointerSize),
                    TypeKind.Enum => OfEnum(shape),
                    _ => OfStruct(d.Id, shape),
                };
            }

            case TypeRef.GenericInstance gi:
            {
                if (lookup(gi.Open) is not { } shape)
                {
                    return FieldSize.Unknown($"type {gi.Open} is not in the model");
                }

                return shape.Kind switch
                {
                    TypeKind.Class or TypeKind.Interface or TypeKind.Delegate => FieldSize.Known(PointerSize),

                    // An enum nested in a generic type is itself generic, so a field of it is a
                    // generic instance — but its size is still the underlying primitive's
                    // (GetTypeSizeAndAlignment's GENERICINST + enumtype branch).
                    TypeKind.Enum => OfEnum(shape),
                    _ => FieldSize.Unknown("a generic instance of a struct: its size depends on its type arguments"),
                };
            }

            default:
                return FieldSize.Unknown($"unhandled type reference {type.GetType().Name}");
        }
    }

    private static FieldSize OfEnum(TypeShape shape) =>
        shape.EnumUnderlying is { } underlying && OfPrimitive(underlying) is int size
            ? FieldSize.Known(size)
            : FieldSize.Unknown("an enum with no known underlying type");

    private static FieldSize OfStruct(TypeId id, TypeShape shape)
    {
        if (shape.IsGenericDefinition)
        {
            return FieldSize.Unknown("an open generic struct has no fixed size");
        }

        // A struct's instance_size is its boxed size; the smallest possible one is header + 1 byte
        // (IL2CPP_SIZEOF_STRUCT_WITH_NO_INSTANCE_FIELDS). Anything smaller is not a real struct size.
        if (shape.InstanceSize is not int instanceSize || instanceSize <= FieldOffsetRules.ObjectHeaderSize)
        {
            return FieldSize.Unknown("a struct with no usable instance_size");
        }

        return new FieldSize(instanceSize - FieldOffsetRules.ObjectHeaderSize, id, null);
    }
}
