using System.Collections.Immutable;
using Il2Zig.Core.Binary;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// I-2: turns a metadata <c>TypeIndex</c> (or a raw <c>Il2CppType*</c> VA reached from a decoded
/// entry's payload) into a <see cref="TypeRef"/>, memoised so the same <c>Il2CppType</c> is never
/// decoded twice (doc 06 §2 step 2: "walk <c>Il2CppType</c> records, recursively, with a memo").
/// </summary>
/// <remarks>
/// <para>
/// Primitive-shorthand tags (<c>VOID</c>, <c>I4</c>, <c>I</c>, ...) map straight to
/// <see cref="TypeRef.Primitive"/> and never consult the klass payload, even though doc 05 §7.3
/// notes the payload is present and correct for them too — going through it would produce a
/// <see cref="TypeRef.Definition"/> for <c>int</c>, which is wrong (doc 06 §1's design note:
/// "<c>TypeKind.Array</c> is gone... <c>System.String</c> and <c>System.Object</c> are
/// definitions, not primitives" implies the reverse holds for the true primitives too — there is
/// no <see cref="PrimitiveKind"/> for <c>string</c>/<c>object</c>, and no <see cref="TypeRef.Definition"/>
/// for <c>int</c>). <c>STRING</c>/<c>OBJECT</c>/<c>TYPEDBYREF</c> are the one place the two schemes
/// meet: they use the klass payload, resolving to a real <see cref="TypeSymbol"/> with real fields
/// and methods, exactly what a consumer needs for <c>System.String</c>.
/// </para>
/// <para>
/// A pointee/array-element/generic-argument VA is not guaranteed to be one of
/// <c>metadataRegistration.types[]</c>'s own entries (<see cref="Il2CppTypeDecoder"/>'s remarks),
/// but in practice it always is — IL2CPP's registry is flat and complete. This resolver looks the
/// VA up in a dictionary built from the already-decoded <c>types[]</c> array first, and only falls
/// back to a fresh <see cref="Il2CppTypeDecoder.Decode"/> call if that misses, so the common case
/// never re-binds a <c>StructReader</c>.
/// </para>
/// </remarks>
public sealed class TypeRefResolver
{
    private readonly PeImage _image;
    private readonly MetadataFile _metadata;
    private readonly ImmutableArray<DecodedIl2CppType> _typesByIndex;
    private readonly Dictionary<ulong, DecodedIl2CppType> _decodedByVa;
    private readonly IReadOnlyDictionary<int, TypeId> _typeIdByTypeDefIndex;
    private readonly Dictionary<ulong, TypeRef> _refCache = [];
    private readonly DiagnosticBag _bag;

    public TypeRefResolver(
        PeImage image,
        MetadataFile metadata,
        ImmutableArray<DecodedIl2CppType> typesByIndex,
        IReadOnlyDictionary<int, TypeId> typeIdByTypeDefIndex,
        DiagnosticBag bag)
    {
        _image = image;
        _metadata = metadata;
        _typesByIndex = typesByIndex;
        _typeIdByTypeDefIndex = typeIdByTypeDefIndex;
        _bag = bag;

        // Last-wins on a duplicate VA (never observed, but IL2CPP does not promise every types[]
        // entry has a distinct Il2CppType* — see this class's remarks) rather than throwing.
        _decodedByVa = new Dictionary<ulong, DecodedIl2CppType>(typesByIndex.Length);
        foreach (var t in typesByIndex)
        {
            _decodedByVa[t.Va] = t;
        }
    }

    /// <summary>How many <see cref="TypeRef.Opaque"/> results this resolver has produced so far —
    /// published for the builder's summary report.</summary>
    public int OpaqueCount { get; private set; }

    /// <summary>Resolves the <c>Il2CppType</c> named by metadata <paramref name="typeIndex"/>
    /// (a field's/parameter's/return's/base-type's <c>typeIndex</c>, or a type definition's
    /// <c>byvalTypeIndex</c>/<c>parentIndex</c>).</summary>
    public TypeRef Resolve(int typeIndex)
    {
        if (typeIndex < 0 || typeIndex >= _typesByIndex.Length)
        {
            return Opaque($"<typeIndex {typeIndex}>", $"typeIndex {typeIndex} is out of range for types[] (Count={_typesByIndex.Length})");
        }

        return ResolveDecoded(_typesByIndex[typeIndex]);
    }

    /// <summary>The decoded <c>Il2CppType</c> at metadata <paramref name="typeIndex"/> — exposed so
    /// the builder can read a field/parameter's own <c>attrs</c>/<c>byref</c> bits (doc 05 §7.3:
    /// field/parameter attributes live on the referenced <c>Il2CppType</c>, not on
    /// <c>Il2CppFieldDefinition</c>/<c>Il2CppParameterDefinition</c>, which carry no flags field of
    /// their own), without decoding it twice. <see langword="null"/> for an out-of-range index and
    /// for an entry <see cref="Il2CppTypeDecoder.DecodeAll"/> could not decode: its placeholder's
    /// zeroed attrs/byref bits are not facts about the field or parameter.</summary>
    public DecodedIl2CppType? DecodeAt(int typeIndex) =>
        typeIndex >= 0 && typeIndex < _typesByIndex.Length && _typesByIndex[typeIndex].Payload is not Il2CppTypePayload.Undecodable
            ? _typesByIndex[typeIndex]
            : null;

    private TypeRef ResolveDecoded(DecodedIl2CppType t)
    {
        if (_refCache.TryGetValue(t.Va, out var cached))
        {
            return cached;
        }

        var result = Build(t);
        _refCache[t.Va] = result;
        return result;
    }

    private TypeRef ResolveAtVa(ulong va)
    {
        if (_decodedByVa.TryGetValue(va, out var decoded))
        {
            return ResolveDecoded(decoded);
        }

        // Fallback: a pointee VA not already present in types[] (not observed in practice — see
        // this class's remarks — but handled rather than assumed).
        try
        {
            return ResolveDecoded(Il2CppTypeDecoder.Decode(_image, va, _metadata.Schema));
        }
        catch (Exception ex)
        {
            return Opaque($"<va 0x{va:X}>", $"failed to decode Il2CppType at 0x{va:X}: {ex.Message}");
        }
    }

    /// <summary>
    /// Wraps <see cref="BuildUnwrapped"/>'s result in <see cref="TypeRef.ByRef"/> when the decoded
    /// entry's packed <c>byref</c> bit is set. This is deliberately NOT the same thing as the rare
    /// <see cref="Il2CppTypeEnum.Byref"/> tag: a <c>ref</c>/<c>out</c> parameter's <c>Il2CppType</c>
    /// keeps its ordinary kind tag (e.g. <c>I4</c> for <c>ref int</c>) with the <c>byref</c> bit set
    /// alongside it — the bit and the tag are orthogonal fields in the packed bitfield (doc 04
    /// §4.1's struct layout), and IL2CPP signals "this is a by-ref parameter" with the bit, not by
    /// switching the tag to <c>BYREF</c>. Symbols.cs's own contract agrees: "For <c>ref</c>/<c>out</c>/
    /// <c>in</c> this is a <see cref="TypeRef.ByRef"/>".
    /// </summary>
    private TypeRef Build(DecodedIl2CppType t)
    {
        if (t.Payload is Il2CppTypePayload.Undecodable u)
        {
            // Il2CppTypeDecoder.DecodeAll's placeholder for a types[] entry it could not read; its
            // kind/attrs/byref bits are zeros, not facts, so nothing past this point may use them.
            return Opaque($"<types[{u.Index}]>", $"types[{u.Index}] could not be decoded: {u.Reason}");
        }

        var inner = BuildUnwrapped(t);
        return t.Byref ? new TypeRef.ByRef(inner) : inner;
    }

    private TypeRef BuildUnwrapped(DecodedIl2CppType t)
    {
        switch (t.Kind)
        {
            case Il2CppTypeEnum.Void: return new TypeRef.Primitive(PrimitiveKind.Void);
            case Il2CppTypeEnum.Boolean: return new TypeRef.Primitive(PrimitiveKind.Bool);
            case Il2CppTypeEnum.Char: return new TypeRef.Primitive(PrimitiveKind.Char);
            case Il2CppTypeEnum.I1: return new TypeRef.Primitive(PrimitiveKind.I8);
            case Il2CppTypeEnum.U1: return new TypeRef.Primitive(PrimitiveKind.U8);
            case Il2CppTypeEnum.I2: return new TypeRef.Primitive(PrimitiveKind.I16);
            case Il2CppTypeEnum.U2: return new TypeRef.Primitive(PrimitiveKind.U16);
            case Il2CppTypeEnum.I4: return new TypeRef.Primitive(PrimitiveKind.I32);
            case Il2CppTypeEnum.U4: return new TypeRef.Primitive(PrimitiveKind.U32);
            case Il2CppTypeEnum.I8: return new TypeRef.Primitive(PrimitiveKind.I64);
            case Il2CppTypeEnum.U8: return new TypeRef.Primitive(PrimitiveKind.U64);
            case Il2CppTypeEnum.R4: return new TypeRef.Primitive(PrimitiveKind.F32);
            case Il2CppTypeEnum.R8: return new TypeRef.Primitive(PrimitiveKind.F64);
            case Il2CppTypeEnum.I: return new TypeRef.Primitive(PrimitiveKind.IntPtr);
            case Il2CppTypeEnum.U: return new TypeRef.Primitive(PrimitiveKind.UIntPtr);

            case Il2CppTypeEnum.String:
            case Il2CppTypeEnum.Object:
            case Il2CppTypeEnum.TypedByRef:
            case Il2CppTypeEnum.Class:
            case Il2CppTypeEnum.ValueType:
                return ResolveKlass(t);

            case Il2CppTypeEnum.Ptr:
                return t.Payload is Il2CppTypePayload.Pointee p
                    ? new TypeRef.Pointer(ResolveAtVa(p.TypeVa))
                    : Opaque($"<PTR va=0x{t.Va:X}>", "PTR type carries no Pointee payload");

            case Il2CppTypeEnum.Byref:
                return t.Payload is Il2CppTypePayload.Pointee pr
                    ? new TypeRef.ByRef(ResolveAtVa(pr.TypeVa))
                    : Opaque($"<BYREF va=0x{t.Va:X}>", "BYREF type carries no Pointee payload");

            case Il2CppTypeEnum.SzArray:
                return t.Payload is Il2CppTypePayload.Pointee pe
                    ? new TypeRef.SzArray(ResolveAtVa(pe.TypeVa))
                    : Opaque($"<SZARRAY va=0x{t.Va:X}>", "SZARRAY type carries no Pointee payload");

            case Il2CppTypeEnum.Array:
                return t.Payload is Il2CppTypePayload.ArrayPayload ap
                    ? new TypeRef.MdArray(ResolveAtVa(ap.ElementTypeVa), ap.Rank)
                    : Opaque($"<ARRAY va=0x{t.Va:X}>", "ARRAY type carries no ArrayPayload");

            case Il2CppTypeEnum.GenericInst:
                return ResolveGenericInst(t);

            case Il2CppTypeEnum.Var:
            case Il2CppTypeEnum.MVar:
                return ResolveGenericParameter(t);

            default:
                return Opaque($"<{t.Kind} va=0x{t.Va:X}>", $"unsupported Il2CppTypeEnum {t.Kind}");
        }
    }

    private TypeRef ResolveKlass(DecodedIl2CppType t)
    {
        if (t.Payload is not Il2CppTypePayload.Klass klass)
        {
            return Opaque($"<{t.Kind} va=0x{t.Va:X}>", $"{t.Kind} type carries no Klass payload");
        }

        if (klass.TypeDefinitionIndex < 0 || klass.TypeDefinitionIndex >= _metadata.TypeDefinitions.Length)
        {
            return Opaque($"<{t.Kind} klassIndex={klass.TypeDefinitionIndex}>",
                $"klassIndex {klass.TypeDefinitionIndex} is out of range for typeDefinitions (Count={_metadata.TypeDefinitions.Length})");
        }

        if (!_typeIdByTypeDefIndex.TryGetValue(klass.TypeDefinitionIndex, out var typeId))
        {
            return Opaque($"<{t.Kind} klassIndex={klass.TypeDefinitionIndex}>",
                $"typeDef[{klass.TypeDefinitionIndex}] has no assigned TypeId (should be unreachable)");
        }

        return new TypeRef.Definition(typeId);
    }

    private TypeRef ResolveGenericInst(DecodedIl2CppType t)
    {
        if (t.Payload is not Il2CppTypePayload.GenericInstPayload gi)
        {
            return Opaque($"<GENERICINST va=0x{t.Va:X}>", "GENERICINST type carries no GenericInstPayload");
        }

        if (!_decodedByVa.TryGetValue(gi.GenericTypeDefVa, out var openDecoded))
        {
            try
            {
                openDecoded = Il2CppTypeDecoder.Decode(_image, gi.GenericTypeDefVa, _metadata.Schema);
            }
            catch (Exception ex)
            {
                return Opaque($"<GENERICINST va=0x{t.Va:X}>", $"failed to decode open generic type definition: {ex.Message}");
            }
        }

        if (openDecoded.Payload is not Il2CppTypePayload.Klass openKlass
            || !_typeIdByTypeDefIndex.TryGetValue(openKlass.TypeDefinitionIndex, out var openId))
        {
            return Opaque($"<GENERICINST va=0x{t.Va:X}>", "GENERICINST's open type definition did not resolve to a klass");
        }

        var args = ImmutableArray.CreateBuilder<TypeRef>(gi.ClassInstArgVas.Length);
        foreach (var argVa in gi.ClassInstArgVas)
        {
            args.Add(ResolveAtVa(argVa));
        }

        return new TypeRef.GenericInstance(openId, args.MoveToImmutable());
    }

    private TypeRef ResolveGenericParameter(DecodedIl2CppType t)
    {
        if (t.Payload is not Il2CppTypePayload.GenericParam gp)
        {
            return Opaque($"<{t.Kind} va=0x{t.Va:X}>", $"{t.Kind} type carries no GenericParam payload");
        }

        if (gp.GenericParameterIndex < 0 || gp.GenericParameterIndex >= _metadata.GenericParameters.Length)
        {
            return Opaque($"<{t.Kind} gpIndex={gp.GenericParameterIndex}>",
                $"genericParameterIndex {gp.GenericParameterIndex} is out of range for genericParameters (Count={_metadata.GenericParameters.Length})");
        }

        var row = _metadata.GenericParameters[gp.GenericParameterIndex];
        var name = _metadata.GetString(row.NameIndex);
        return new TypeRef.GenericParameter(row.Num, t.Kind == Il2CppTypeEnum.MVar, name);
    }

    private TypeRef.Opaque Opaque(string originalName, string reason)
    {
        OpaqueCount++;
        _bag.Add(Severity.Degraded, DiagnosticCodes.OpaqueTypeRef,
            $"could not resolve a type reference: {reason}",
            context: originalName,
            suggestion: "this type reference will be emitted as an opaque pointer with a doc comment naming the original — "
                + "if this is unexpected, check whether the binary is packed/obfuscated or the schema's native struct layouts are stale for this build of Unity.");
        return new TypeRef.Opaque(originalName, reason);
    }
}
