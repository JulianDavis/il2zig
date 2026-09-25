using System.Collections.Immutable;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// M-7: the full <c>Il2CppType</c> decoder — <c>metadataRegistration.types[]</c> → one
/// <see cref="DecodedIl2CppType"/> per entry (doc 04 §4.1). Unlike <see cref="Il2CppTypeBits"/>
/// (which reads only <c>attrs</c>/<c>valuetype</c> for M2's field-offset validation), this decodes
/// the whole struct: the type enum, <c>byref</c>, <c>attrs</c>, and the resolved union payload —
/// klass index (CLASS/VALUETYPE), pointee VA (PTR/SZARRAY/BYREF), array shape (ARRAY), generic
/// instantiation (GENERICINST), or generic parameter index (VAR/MVAR).
/// </summary>
/// <remarks>
/// Deliberately shallow: a payload that points at another <c>Il2CppType*</c> (PTR's pointee, an
/// array's element type, a generic instantiation's type definition/arguments) is captured as a VA,
/// not recursively decoded. <c>metadataRegistration.types[]</c> already contains a flat, complete
/// entry for every distinct type the binary references — including the element type of an array and
/// every argument of a generic instantiation — so a consumer that wants the pointee's own decoded
/// shape calls <see cref="Decode"/> again at that VA (typically after finding it in
/// <see cref="ResolvedImage.TypesVa"/>'s own array, though a pointee VA does not have to be a member
/// of that array — doc 04 §4.1 doesn't guarantee it is). This keeps the decoder itself simple,
/// allocation-light, and trivially non-recursive (no cycle handling needed at this layer — TypeRef
/// resolution's memoisation, doc 06 §2, is a later track's problem, not this one's).
/// </remarks>
public static class Il2CppTypeDecoder
{
    /// <summary>Decodes the <c>Il2CppType</c> at <paramref name="typeVa"/>. Binds every native
    /// struct this decoder needs (<c>Il2CppType</c>/<c>Il2CppArrayType</c>/<c>Il2CppGenericClass</c>/
    /// <c>Il2CppGenericInst</c>) fresh on each call — fine for a one-off lookup, but
    /// <see cref="DecodeAll"/> binds once and reuses the offsets across all 70k+ entries instead of
    /// calling this method in a loop; see <see cref="Offsets.Bind"/>.</summary>
    /// <remarks>Never throws for a VA that lands in a readable section (a real file's
    /// <c>types[]</c> entries always do); a VA outside every mapped section propagates the same
    /// exception <see cref="PeImage.Read{T}"/> would throw for it, matching every other binary-side
    /// reader in this project (doc 03 §4.3: binary reads are trusted once discovery has confirmed
    /// the registration structs — see <see cref="DecodeAll"/> for how the batch entry point turns
    /// that into a per-entry failure count instead of an unhandled crash).</remarks>
    public static DecodedIl2CppType Decode(PeImage image, ulong typeVa, VersionSchema schema) =>
        Decode(image, typeVa, Offsets.Bind(schema));

    /// <summary>Decodes every entry of <c>metadataRegistration.types[]</c> — an array of
    /// <c>const Il2CppType*</c> pointers (<paramref name="typesVa"/>, <paramref name="typesCount"/>
    /// entries, 8 bytes each). Binds every native struct's field offsets exactly once
    /// (<see cref="Offsets.Bind"/>), not per entry. A per-entry exception (a VA outside every
    /// mapped section — never observed on a real, unpacked file) is caught and counted rather than
    /// aborting the whole batch, so one corrupt entry doesn't hide the results for the other
    /// 72,982.</summary>
    /// <remarks>
    /// <see cref="Il2CppTypeDecodeResult.Types"/> is always exactly <paramref name="typesCount"/>
    /// long and index-aligned with <c>types[]</c>: a <c>TypeIndex</c> is an index into it. A failed
    /// entry is kept in place as a placeholder whose payload is
    /// <see cref="Il2CppTypePayload.Undecodable"/>. It is never dropped: dropping it would shift
    /// every later entry down by one and silently give every later <c>TypeIndex</c> its
    /// neighbour's type (found by the M3 IL2202 test).
    /// </remarks>
    public static Il2CppTypeDecodeResult DecodeAll(PeImage image, ulong typesVa, int typesCount, VersionSchema schema)
    {
        var offsets = Offsets.Bind(schema);
        var results = ImmutableArray.CreateBuilder<DecodedIl2CppType>(typesCount);
        var failures = ImmutableArray.CreateBuilder<(int Index, string Reason)>();

        for (var i = 0; i < typesCount; i++)
        {
            var slotVa = typesVa + ((ulong)i * 8);
            ulong? entryVa = null;
            try
            {
                entryVa = image.ReadPointer(slotVa);
                results.Add(Decode(image, entryVa.Value, offsets));
            }
            catch (Exception ex)
            {
                failures.Add((i, ex.Message));

                // Keyed by the entry's own pointer when it could be read (so a pointee reference to
                // the same bad VA finds this placeholder too), else by the types[] slot's address,
                // which is unique per entry and is never itself an Il2CppType.
                results.Add(new DecodedIl2CppType(
                    entryVa ?? slotVa, Il2CppTypeEnum.End, Byref: false, Pinned: false, ValueType: false, Attrs: 0,
                    new Il2CppTypePayload.Undecodable(i, ex.Message)));
            }
        }

        return new Il2CppTypeDecodeResult(results.MoveToImmutable(), failures.ToImmutable());
    }

    private static DecodedIl2CppType Decode(PeImage image, ulong typeVa, Offsets offsets)
    {
        var dataRaw = image.Read<ulong>(typeVa + (ulong)offsets.TypeData);
        var bitfield = image.Read<uint>(typeVa + (ulong)offsets.TypeBitfield);

        var attrs = (ushort)(bitfield & 0xFFFF);
        var kind = (Il2CppTypeEnum)((bitfield >> 16) & 0xFF);
        var byref = ((bitfield >> 29) & 1) != 0;
        var pinned = ((bitfield >> 30) & 1) != 0;
        var valueType = ((bitfield >> 31) & 1) != 0;

        var payload = DecodePayload(image, kind, dataRaw, offsets);
        return new DecodedIl2CppType(typeVa, kind, byref, pinned, valueType, attrs, payload);
    }

    /// <summary>Every native struct field offset this decoder reads, bound once from the schema
    /// (doc 04 §3 step 5: "do this once; do not interpret TOML per record") rather than re-bound
    /// (<c>StructReader.Bind</c> + <c>IndexOf</c>) on every one of 70k+ decoded entries.</summary>
    private readonly record struct Offsets(
        int TypeData, int TypeBitfield,
        int ArrayEtype, int ArrayRank,
        int GenericClassType, int GenericClassClassInst,
        int GenericInstArgc, int GenericInstArgv)
    {
        public static Offsets Bind(VersionSchema schema)
        {
            var typeReader = StructReader.Bind(schema.GetStruct("Il2CppType"));
            var arrayReader = StructReader.Bind(schema.GetStruct("Il2CppArrayType"));
            var gcReader = StructReader.Bind(schema.GetStruct("Il2CppGenericClass"));
            var giReader = StructReader.Bind(schema.GetStruct("Il2CppGenericInst"));

            return new Offsets(
                TypeData: typeReader.Fields[typeReader.IndexOf("data")].Offset,
                TypeBitfield: typeReader.Fields[typeReader.IndexOf("bitfield")].Offset,
                ArrayEtype: arrayReader.Fields[arrayReader.IndexOf("etype")].Offset,
                ArrayRank: arrayReader.Fields[arrayReader.IndexOf("rank")].Offset,
                GenericClassType: gcReader.Fields[gcReader.IndexOf("type")].Offset,
                GenericClassClassInst: gcReader.Fields[gcReader.IndexOf("class_inst")].Offset,
                GenericInstArgc: giReader.Fields[giReader.IndexOf("type_argc")].Offset,
                GenericInstArgv: giReader.Fields[giReader.IndexOf("type_argv")].Offset);
        }
    }

    private static Il2CppTypePayload DecodePayload(PeImage image, Il2CppTypeEnum kind, ulong dataRaw, Offsets offsets)
    {
        switch (kind)
        {
            case Il2CppTypeEnum.Class:
            case Il2CppTypeEnum.ValueType:
            // The primitive-shorthand ECMA tags (data below). Confirmed empirically on Ethyrial,
            // not assumed from Class.cpp's FromIl2CppTypeEnum alone: vm/Class.cpp's
            // FromIl2CppTypeEnum resolves these to well-known globals (il2cpp_defaults.int32_class
            // etc.) WITHOUT ever reading type->data — so the runtime does not need
            // data.__klassIndex to be valid here. It is anyway: reading types[System.String's own
            // byvalTypeIndex].data as a low-32-bit int on the real Ethyrial binary gives exactly
            // System.String's own TypeDefinitionIndex (2935), and the same holds for Int32, Void,
            // Object, TypedReference, Boolean (spot-checked, not assumed) — the metadata serializer
            // populates __klassIndex uniformly for every type with a backing TypeDefinition, primitive
            // or not, even though FromIl2CppTypeEnum's runtime shortcut never reads it back. This
            // matters here because doc 06's symbol model DOES need System.String's real
            // TypeDefinitionIndex (its fields, methods, token) — unlike the runtime, which only
            // needs "the string class", this project needs to resolve back to the metadata.
            case Il2CppTypeEnum.Object:
            case Il2CppTypeEnum.Void:
            case Il2CppTypeEnum.Boolean:
            case Il2CppTypeEnum.Char:
            case Il2CppTypeEnum.I1:
            case Il2CppTypeEnum.U1:
            case Il2CppTypeEnum.I2:
            case Il2CppTypeEnum.U2:
            case Il2CppTypeEnum.I4:
            case Il2CppTypeEnum.U4:
            case Il2CppTypeEnum.I:
            case Il2CppTypeEnum.U:
            case Il2CppTypeEnum.I8:
            case Il2CppTypeEnum.U8:
            case Il2CppTypeEnum.R4:
            case Il2CppTypeEnum.R8:
            case Il2CppTypeEnum.String:
            case Il2CppTypeEnum.TypedByRef:
                // data.__klassIndex (TypeDefinitionIndex) at startup / data.typeHandle at runtime —
                // both alias the same 8 bytes; doc 04 §4.1 targets the startup (pre-JIT) shape, so
                // this is a plain 32-bit TypeDefinitionIndex zero/sign-extended into the 8-byte union
                // slot, never a real pointer. Low 32 bits only.
                return new Il2CppTypePayload.Klass((int)(uint)dataRaw);

            case Il2CppTypeEnum.Ptr:
            case Il2CppTypeEnum.SzArray:
            case Il2CppTypeEnum.Byref:
                // data.type: const Il2CppType* — the pointee/element type.
                return new Il2CppTypePayload.Pointee(dataRaw);

            case Il2CppTypeEnum.Array:
            {
                // data.array: Il2CppArrayType*.
                var etypeVa = image.Read<ulong>(dataRaw + (ulong)offsets.ArrayEtype);
                var rank = image.Read<byte>(dataRaw + (ulong)offsets.ArrayRank);
                return new Il2CppTypePayload.ArrayPayload(etypeVa, rank);
            }

            case Il2CppTypeEnum.GenericInst:
            {
                // data.generic_class: Il2CppGenericClass* -> { type (the open generic type
                // definition's own Il2CppType*), context.class_inst (Il2CppGenericInst*) }.
                var genericTypeDefVa = image.Read<ulong>(dataRaw + (ulong)offsets.GenericClassType);
                var classInstVa = image.Read<ulong>(dataRaw + (ulong)offsets.GenericClassClassInst);

                var argVas = ImmutableArray<ulong>.Empty;
                if (classInstVa != 0)
                {
                    var argc = image.Read<uint>(classInstVa + (ulong)offsets.GenericInstArgc);
                    var argv = image.Read<ulong>(classInstVa + (ulong)offsets.GenericInstArgv);

                    var builder = ImmutableArray.CreateBuilder<ulong>((int)argc);
                    for (var i = 0; i < argc; i++)
                    {
                        builder.Add(image.ReadPointer(argv + ((ulong)i * 8)));
                    }

                    argVas = builder.MoveToImmutable();
                }

                return new Il2CppTypePayload.GenericInstPayload(genericTypeDefVa, argVas);
            }

            case Il2CppTypeEnum.Var:
            case Il2CppTypeEnum.MVar:
                // data.__genericParameterIndex at startup — a plain 32-bit GenericParameterIndex,
                // same "low 32 bits of the union slot" shape as the klassIndex case above.
                return new Il2CppTypePayload.GenericParam((int)(uint)dataRaw);

            default:
                // FNPTR, CMOD_REQD/OPT, INTERNAL, MODIFIER, SENTINEL, PINNED, ENUM, END, and the
                // rare IL2CPP_TYPE_INDEX marker: none of these has a defined, checked union member
                // in this decoder (FNPTR's union slot is documented in the vendor header only as a
                // commented-out `MonoMethodSignature*`, never a real field) — carries no payload.
                return Il2CppTypePayload.None.Instance;
        }
    }
}

/// <summary>ECMA-335 + IL2CPP-internal type tags (<c>il2cpp-blob.h</c>'s <c>Il2CppTypeEnum</c>).
/// Only the values <see cref="Il2CppTypeDecoder"/> gives a real payload to are documented here;
/// every other value is a recognised primitive with <see cref="Il2CppTypePayload.None"/>.</summary>
public enum Il2CppTypeEnum : byte
{
    End = 0x00,
    Void = 0x01,
    Boolean = 0x02,
    Char = 0x03,
    I1 = 0x04,
    U1 = 0x05,
    I2 = 0x06,
    U2 = 0x07,
    I4 = 0x08,
    U4 = 0x09,
    I8 = 0x0a,
    U8 = 0x0b,
    R4 = 0x0c,
    R8 = 0x0d,
    String = 0x0e,

    /// <summary>T* — payload: <see cref="Il2CppTypePayload.Pointee"/>.</summary>
    Ptr = 0x0f,

    /// <summary>ref/out T — payload: <see cref="Il2CppTypePayload.Pointee"/> (same union slot as
    /// <see cref="Ptr"/>; distinguished from a real pointer type by the <c>byref</c> bit, not by
    /// this tag, in real IL2CPP usage — included here because the tag exists in the enum and a
    /// defensive decoder should handle it if it's ever seen set directly).</summary>
    Byref = 0x10,

    /// <summary>payload: <see cref="Il2CppTypePayload.Klass"/>. So does every primitive-shorthand
    /// tag with a real backing <c>Il2CppTypeDefinition</c> (VOID, BOOLEAN, CHAR, I1/U1/I2/U2/I4/U4/
    /// I/U/I8/U8/R4/R8, STRING, OBJECT, TYPEDBYREF) — confirmed empirically, not assumed; see
    /// <see cref="Il2CppTypeDecoder"/>'s <c>DecodePayload</c> remarks for why the runtime itself
    /// (<c>vm/Class.cpp</c>'s <c>FromIl2CppTypeEnum</c>) never reads it back for these, and why this
    /// decoder exposes it anyway.</summary>
    ValueType = 0x11,

    /// <summary>payload: <see cref="Il2CppTypePayload.Klass"/>.</summary>
    Class = 0x12,

    /// <summary>Generic parameter in a generic TYPE definition — payload:
    /// <see cref="Il2CppTypePayload.GenericParam"/>.</summary>
    Var = 0x13,

    /// <summary>A multi-dimensional or non-zero-based array — payload:
    /// <see cref="Il2CppTypePayload.ArrayPayload"/>.</summary>
    Array = 0x14,

    /// <summary>payload: <see cref="Il2CppTypePayload.GenericInstPayload"/>.</summary>
    GenericInst = 0x15,
    TypedByRef = 0x16,
    I = 0x18,
    U = 0x19,
    FnPtr = 0x1b,
    Object = 0x1c,

    /// <summary>A 0-based, single-dimension array (<c>T[]</c>) — payload:
    /// <see cref="Il2CppTypePayload.Pointee"/> (the element type).</summary>
    SzArray = 0x1d,

    /// <summary>Generic parameter in a generic METHOD definition — payload:
    /// <see cref="Il2CppTypePayload.GenericParam"/>.</summary>
    MVar = 0x1e,
    CModReqd = 0x1f,
    CModOpt = 0x20,
    Internal = 0x21,
    Modifier = 0x40,
    Sentinel = 0x41,
    Pinned = 0x45,
    Enum = 0x55,
}

/// <summary>The resolved union payload of one <see cref="DecodedIl2CppType"/> — which case is
/// populated is determined entirely by <see cref="DecodedIl2CppType.Kind"/> (see
/// <see cref="Il2CppTypeEnum"/>'s per-value remarks).</summary>
public abstract record Il2CppTypePayload
{
    /// <summary>CLASS/VALUETYPE: the <c>TypeDefinitionIndex</c> this type names (startup-shape
    /// union: <c>data.__klassIndex</c>, not a runtime <c>Il2CppMetadataTypeHandle</c> pointer).</summary>
    public sealed record Klass(int TypeDefinitionIndex) : Il2CppTypePayload;

    /// <summary>PTR/SZARRAY/BYREF: the pointee/element <c>Il2CppType*</c>'s VA — not recursively
    /// decoded (see this file's remarks).</summary>
    public sealed record Pointee(ulong TypeVa) : Il2CppTypePayload;

    /// <summary>ARRAY: the element type's VA and the array's rank (<c>Il2CppArrayType.etype</c>/
    /// <c>.rank</c>).</summary>
    public sealed record ArrayPayload(ulong ElementTypeVa, byte Rank) : Il2CppTypePayload;

    /// <summary>GENERICINST: the open generic type definition's own <c>Il2CppType*</c> VA
    /// (<c>Il2CppGenericClass.type</c> — itself CLASS/VALUETYPE-kinded, decode again for its
    /// <see cref="Klass"/> payload) plus every type argument's VA, in order
    /// (<c>Il2CppGenericClass.context.class_inst</c>'s <c>type_argv</c>).</summary>
    public sealed record GenericInstPayload(ulong GenericTypeDefVa, ImmutableArray<ulong> ClassInstArgVas) : Il2CppTypePayload;

    /// <summary>VAR/MVAR: the <c>GenericParameterIndex</c> this type names (startup-shape union:
    /// <c>data.__genericParameterIndex</c>).</summary>
    public sealed record GenericParam(int GenericParameterIndex) : Il2CppTypePayload;

    /// <summary>Every primitive kind (VOID, BOOLEAN, I4, STRING, OBJECT, ...) — the union's unused
    /// <c>dummy</c> member.</summary>
    public sealed record None : Il2CppTypePayload
    {
        public static readonly None Instance = new();
    }

    /// <summary>Not a real payload: the placeholder <see cref="Il2CppTypeDecoder.DecodeAll"/> keeps
    /// at <c>types[<paramref name="Index"/>]</c> when that entry could not be decoded, so the array
    /// stays index-aligned. Its <see cref="DecodedIl2CppType.Kind"/> is <c>End</c> and every other
    /// field is zero; none of them describe a real type. A consumer must treat the entry as unknown
    /// (<c>TypeRefResolver</c> turns it into <c>TypeRef.Opaque</c>).</summary>
    public sealed record Undecodable(int Index, string Reason) : Il2CppTypePayload;
}

/// <summary>One decoded <c>Il2CppType</c> entry.</summary>
/// <param name="Va">The VA this was decoded from — <c>metadataRegistration.types[i]</c>'s pointer
/// value, so two distinct <c>TypeIndex</c> values NEVER decode to the same <see cref="Va"/> on a
/// real file (IL2CPP does not deduplicate distinct usage sites the way a naive equality check might
/// assume — see doc 11 §2's <c>TypeRefEntry.FieldAttrs</c> remarks for a related case) — but two
/// entries CAN legitimately share a <see cref="Va"/> when the type-reference registry itself
/// deduplicated identical (kind, klass) shapes, so this is not itself a stable identity.</param>
/// <param name="Kind">The ECMA-335/IL2CPP type tag.</param>
/// <param name="Byref"><c>ref</c>/<c>out</c> (the packed bitfield's <c>byref</c> bit, not the
/// <see cref="Il2CppTypeEnum.Byref"/> tag).</param>
/// <param name="Pinned">Valid only when this type appears in a local-variable signature.</param>
/// <param name="ValueType">True for a struct/enum, false for a reference type — the same bit
/// <see cref="Il2CppTypeBits"/> already exposes for M2's narrower needs.</param>
/// <param name="Attrs">Parameter attributes or field flags, context-dependent on where this
/// <c>Il2CppType</c> is reached from — <see cref="Il2CppTypeBits"/> exposes the same field.</param>
/// <param name="Payload">The resolved union payload — see <see cref="Il2CppTypePayload"/>.</param>
public sealed record DecodedIl2CppType(
    ulong Va, Il2CppTypeEnum Kind, bool Byref, bool Pinned, bool ValueType, ushort Attrs, Il2CppTypePayload Payload);

/// <summary><see cref="Il2CppTypeDecoder.DecodeAll"/>'s result: one entry per <c>types[]</c> slot,
/// index-aligned (a failed slot holds an <see cref="Il2CppTypePayload.Undecodable"/> placeholder),
/// plus any per-entry failure (index + exception message) — see <see cref="Il2CppTypeDecoder.DecodeAll"/>'s
/// remarks for why a failure is collected rather than thrown.</summary>
public sealed record Il2CppTypeDecodeResult(
    ImmutableArray<DecodedIl2CppType> Types, ImmutableArray<(int Index, string Reason)> Failures);
