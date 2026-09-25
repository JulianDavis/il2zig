using System.Collections.Immutable;
using System.Reflection;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// I-2/I-3(partial)/I-4/I-5/I-9: turns a <see cref="ResolvedImage"/> plus a caller-supplied
/// <see cref="Provenance"/> into a complete <see cref="SymbolModel"/> (doc 06 §2). Follows the
/// order doc 06 §2 fixes: index everything, resolve type references, (offsets — deferred, see the
/// remarks below), classify methods, compute <see cref="MethodSymbol.RequiresRealMethodInfo"/>,
/// assign stable ids. Naming and filtering are a separate track (<c>Model/Naming/**</c>,
/// <c>Model/Select/**</c>) and are not run here — every <c>FlatName</c>/<c>EmitName</c> is
/// <see langword="null"/> and every <see cref="TypeSymbol.Emit"/> is <see cref="Emission.Full"/>,
/// exactly as <see cref="SymbolModel"/>'s own remarks describe the pre-naming/pre-filtering state.
/// </summary>
/// <remarks>
/// <para>
/// <b>Staged honestly (coordinator direction, M3 slice A2):</b> field layout (offsets,
/// <see cref="TypeSymbol.Layout"/>) and constant-value decoding
/// (<see cref="FieldSymbol.ConstantValue"/>, <see cref="ParamSymbol.DefaultValue"/>) are NOT
/// computed here. Every <see cref="FieldSymbol.Offset"/> is <see langword="null"/>, every
/// <see cref="TypeSymbol.Layout"/> is <see cref="LayoutStatus.Unknown"/>, and every constant/default
/// is <see langword="null"/> — a separate track owns the field-offset calculator
/// (<c>Model/Layout/</c>) and the default-value blob decoder (<c>Resolve/DefaultValueDecoder.cs</c>).
/// <see cref="BuildFieldSymbol"/> and <see cref="BuildParamSymbol"/> are the two single, obvious
/// places that track's wiring plugs into — each has a <c>TODO</c> marking exactly where.
/// </para>
/// <para>
/// <see cref="MethodSymbol.RequiresRealMethodInfo"/> (I-5, doc 06 §5) implements two of its three
/// criteria: generic method/generic declaring type, and RVA sharing (one grouping pass,
/// <see cref="BuildSharedRvaSet"/>). The third — "resolved through
/// <c>unresolvedVirtualCallPointers</c>" — needs data this milestone does not decode; it is
/// deliberately NOT approximated. Getting <see cref="MethodSymbol.RequiresRealMethodInfo"/> wrong
/// in the "false negative" direction is a crash bug in generated code, so leaving a criterion out
/// entirely (documented) is safer than guessing at it.
/// </para>
/// </remarks>
public static class SymbolModelBuilder
{
    public static SymbolModel Build(ResolvedImage resolved, Provenance provenance)
    {
        var bag = new DiagnosticBag();
        var metadata = resolved.Metadata;
        var image = resolved.Binary;
        var schema = metadata.Schema;
        var typeDefs = metadata.TypeDefinitions;
        var n = typeDefs.Length;

        // --- Decode metadataRegistration.types[] once (M-7); every TypeRef resolution below reads
        // from this array or a VA reached from one of its entries. ---
        var decodeResult = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, schema);
        if (decodeResult.Failures.Length > 0)
        {
            bag.Add(Severity.Degraded, DiagnosticCodes.TypeDecodeFailures,
                $"{decodeResult.Failures.Length} of {resolved.TypesCount} types[] entries failed to decode",
                context: string.Join("; ", decodeResult.Failures.Take(5).Select(f => $"[{f.Index}] {f.Reason}")),
                suggestion: "every TypeRef reaching one of these entries degrades to TypeRef.Opaque (IL2200) instead of aborting the build.");
        }

        var decodedTypes = decodeResult.Types;

        int? KlassIndexOf(int typeIndex) =>
            typeIndex >= 0 && typeIndex < decodedTypes.Length && decodedTypes[typeIndex].Payload is Il2CppTypePayload.Klass k
                ? k.TypeDefinitionIndex
                : null;

        // --- Step 1: index everything (doc 06 §2 step 1 / doc 03 §6: build reverse indices once). ---
        var imageIndexForTypeDef = BuildImageIndexForTypeDef(metadata);
        var assemblyIndexForImage = BuildAssemblyIndexForImage(metadata);

        var rawNamespace = new string[n];
        var name = new string[n];
        var declaringTypeDefIndex = new int?[n];
        for (var i = 0; i < n; i++)
        {
            var t = typeDefs[i];
            rawNamespace[i] = metadata.GetString(t.NamespaceIndex);
            name[i] = metadata.GetString(t.NameIndex);
            declaringTypeDefIndex[i] = t.DeclaringTypeIndex != -1 ? KlassIndexOf(t.DeclaringTypeIndex) : null;
        }

        var namespaceCache = new string?[n];
        string ResolveNamespace(int i) => namespaceCache[i] ??=
            declaringTypeDefIndex[i] is int p && p != i ? ResolveNamespace(p) : rawNamespace[i];

        var fullNameCache = new string?[n];
        string ResolveFullName(int i) => fullNameCache[i] ??=
            declaringTypeDefIndex[i] is int p && p != i
                ? ResolveFullName(p) + "+" + name[i]
                : string.IsNullOrEmpty(rawNamespace[i]) ? name[i] : rawNamespace[i] + "." + name[i];

        var namespaceOf = new string[n];
        var fullNameOf = new string[n];
        for (var i = 0; i < n; i++)
        {
            namespaceOf[i] = ResolveNamespace(i);
            fullNameOf[i] = ResolveFullName(i);
        }

        var imageNames = new string[metadata.Images.Length];
        for (var i = 0; i < metadata.Images.Length; i++)
        {
            imageNames[i] = metadata.GetString(metadata.Images[i].NameIndex);
        }

        // --- Round 1 of stable ids: images + types. A type's id input embeds its owning image's
        // NAME (not id), so this round has no forward dependency on anything computed later.
        // Inputs are disambiguated per kind first (StableIdInputs' remarks), so every distinct
        // symbol reaches StableIdAssigner with its own input string. ---
        var imageInputs = StableIdInputs.Disambiguate(
            [.. imageNames.Select(StableIdInputs.Image)], "image", i => imageNames[i], bag);

        var rawTypeInputs = new string[n];
        for (var i = 0; i < n; i++)
        {
            var owningImage = imageIndexForTypeDef[i];
            var imageName = owningImage >= 0 ? imageNames[owningImage] : "<unowned>";
            rawTypeInputs[i] = StableIdInputs.Type(imageName, fullNameOf[i]);
        }

        var typeInputs = StableIdInputs.Disambiguate(rawTypeInputs, "type", i => fullNameOf[i], bag);

        var round1 = StableIdAssigner.Assign(imageInputs.Concat(typeInputs), bag);

        var imageIds = new ImageId[metadata.Images.Length];
        for (var i = 0; i < imageIds.Length; i++)
        {
            imageIds[i] = new ImageId(round1[imageInputs[i]]);
        }

        var typeIds = new TypeId[n];
        var typeIdByTypeDefIndex = new Dictionary<int, TypeId>(n);
        var fullNameByTypeId = new Dictionary<TypeId, string>(n);
        for (var i = 0; i < n; i++)
        {
            typeIds[i] = new TypeId(round1[typeInputs[i]]);
            typeIdByTypeDefIndex[i] = typeIds[i];
            fullNameByTypeId[typeIds[i]] = fullNameOf[i];
        }

        // --- Step 2: resolve type references (I-2), memoised. ---
        var typeRefResolver = new TypeRefResolver(image, metadata, decodedTypes, typeIdByTypeDefIndex, bag);
        string CanonicalName(TypeRef r) => CanonicalTypeRefName.Format(r, id => fullNameByTypeId[id]);

        // --- One grouping pass for I-5's RVA-sharing criterion, before building any MethodSymbol. ---
        var sharedRvas = BuildSharedRvaSet(resolved, metadata);

        // --- Steps 3-5 (offsets deferred; classify methods; RequiresRealMethodInfo) + per-type
        // assembly of Interfaces/NestedTypes/GenericParameters, all in metadata order. Every field
        // and method is collected into a flat list in metadata order (type by type, each type's own
        // range in order) together with its stable-id input; round 2 below turns the inputs into
        // ids. Nothing is keyed by input string, so two distinct symbols can never collapse into
        // one. ---
        var typeSymbols = new TypeSymbol[n];
        var pendingFields = new List<PendingField>(metadata.Fields.Length);
        var pendingMethods = new List<PendingMethod>(metadata.Methods.Length);
        var fieldRangeOfType = new (int Start, int Count)[n];
        var methodRangeOfType = new (int Start, int Count)[n];
        var imageBase = image.ImageBase;
        var badVas = new List<(int MethodIndex, ulong Va)>();

        // An enum's typeDefinition.parentIndex is NOT its base type: libil2cpp
        // (GlobalMetadata.cpp, FromTypeDefinition) reads it as the enum's underlying element type
        // and sets the runtime parent to il2cpp_defaults.enum_class. So an enum's BaseType is
        // System.Enum, looked up once here (mscorlib's, if more than one image declares one).
        var systemEnumIndex = FindSystemEnum(fullNameOf, imageIndexForTypeDef, imageNames);
        var enumsWithoutSystemEnum = 0;

        for (var i = 0; i < n; i++)
        {
            var t = typeDefs[i];
            var attrs = (TypeAttributes)t.Flags;
            var isEnum = (t.Bitfield & BitfieldIsEnum) != 0;

            TypeRef? baseTypeRef;
            TypeRef? enumUnderlying = null;
            string? parentFullName;
            if (isEnum)
            {
                enumUnderlying = t.ParentIndex == -1 ? null : typeRefResolver.Resolve(t.ParentIndex);
                parentFullName = "System.Enum";
                if (systemEnumIndex >= 0)
                {
                    baseTypeRef = new TypeRef.Definition(typeIds[systemEnumIndex]);
                }
                else
                {
                    enumsWithoutSystemEnum++;
                    baseTypeRef = new TypeRef.Opaque("System.Enum", "no System.Enum type definition in the metadata");
                }
            }
            else
            {
                baseTypeRef = t.ParentIndex == -1 ? null : typeRefResolver.Resolve(t.ParentIndex);
                var parentTypeDefIndex = t.ParentIndex == -1 ? (int?)null : KlassIndexOf(t.ParentIndex);
                parentFullName = parentTypeDefIndex is int pi ? fullNameOf[pi] : null;
            }

            var kind = ClassifyTypeKind(attrs, t.Bitfield, parentFullName);

            var interfaces = ImmutableArray.CreateBuilder<TypeRef>(t.InterfacesCount);
            for (var j = 0; j < t.InterfacesCount; j++)
            {
                interfaces.Add(typeRefResolver.Resolve(metadata.Interfaces[t.InterfacesStart + j]));
            }

            var nestedTypes = ImmutableArray.CreateBuilder<TypeId>(t.NestedTypeCount);
            for (var j = 0; j < t.NestedTypeCount; j++)
            {
                nestedTypes.Add(typeIdByTypeDefIndex[metadata.NestedTypes[t.NestedTypesStart + j]]);
            }

            var genericParams = BuildGenericParams(metadata, t.GenericContainerIndex);

            var flags = TypeFlags.None;
            if ((attrs & TypeAttributes.Abstract) != 0)
            {
                flags |= TypeFlags.Abstract;
            }

            if ((attrs & TypeAttributes.Sealed) != 0)
            {
                flags |= TypeFlags.Sealed;
            }

            if ((flags & (TypeFlags.Abstract | TypeFlags.Sealed)) == (TypeFlags.Abstract | TypeFlags.Sealed))
            {
                flags |= TypeFlags.Static;
            }

            if (t.GenericContainerIndex != -1)
            {
                flags |= TypeFlags.Generic;
            }

            if (declaringTypeDefIndex[i] is not null)
            {
                flags |= TypeFlags.Nested;
            }

            if (name[i].Contains('<', StringComparison.Ordinal))
            {
                flags |= TypeFlags.CompilerGenerated;
            }

            // --- Fields: doc 06 §1.2. Offset/ConstantValue are staged null — see this class's
            // remarks and BuildFieldSymbol's TODO. ---
            fieldRangeOfType[i] = (pendingFields.Count, t.FieldCount);
            for (var j = 0; j < t.FieldCount; j++)
            {
                var f = metadata.Fields[t.FieldStart + j];
                var fieldName = metadata.GetString(f.NameIndex);
                pendingFields.Add(new PendingField(
                    i, f, fieldName, typeRefResolver.Resolve(f.TypeIndex), typeRefResolver.DecodeAt(f.TypeIndex),
                    StableIdInputs.Field(typeIds[i], fieldName)));
            }

            // --- Methods: doc 06 §1.3. The property/event accessor lookup is built once per type
            // (MethodClassifier's own contract), and each method is classified right here. ---
            var accessorKinds = MethodClassifier.BuildAccessorKindsByRelativeIndex(metadata, t);
            var declaringTypeIsGeneric = t.GenericContainerIndex != -1;
            methodRangeOfType[i] = (pendingMethods.Count, t.MethodCount);
            for (var j = 0; j < t.MethodCount; j++)
            {
                var globalIndex = t.MethodStart + j;
                var m = metadata.Methods[globalIndex];
                var methodName = metadata.GetString(m.NameIndex);
                var methodAttrs = (MethodAttributes)m.Flags;
                var returnType = typeRefResolver.Resolve(m.ReturnType);

                var @params = ImmutableArray.CreateBuilder<ParamSymbol>(m.ParameterCount);
                for (var p = 0; p < m.ParameterCount; p++)
                {
                    @params.Add(BuildParamSymbol(metadata, typeRefResolver, m.ParameterStart + p));
                }

                var paramList = @params.MoveToImmutable();
                var methodGenericParams = BuildGenericParams(metadata, m.GenericContainerIndex);

                var va = resolved.GetMethodVa(globalIndex);
                uint? rva = null;
                if (va is ulong vaValue)
                {
                    if (TryVaToRva(vaValue, imageBase, out var r))
                    {
                        rva = r;
                    }
                    else
                    {
                        badVas.Add((globalIndex, vaValue));
                    }
                }

                var requiresRealMethodInfo = m.GenericContainerIndex != -1
                    || declaringTypeIsGeneric
                    || (va is ulong sharedVa && sharedRvas.Contains(sharedVa));

                var symbol = new MethodSymbol(
                    Id: default, // assigned in round 2 below.
                    DeclaringType: typeIds[i],
                    Name: methodName,
                    EmitName: null,
                    ReturnType: returnType,
                    Parameters: paramList,
                    Kind: MethodClassifier.Classify(methodName, methodAttrs, j, accessorKinds),
                    Rva: rva,
                    AdjustorThunkRva: null,
                    RequiresRealMethodInfo: requiresRealMethodInfo,
                    GenericParameters: methodGenericParams,
                    Attributes: methodAttrs,
                    ImplAttributes: (MethodImplAttributes)m.Iflags,
                    Token: m.Token,
                    VTableSlot: m.Slot == ushort.MaxValue ? -1 : m.Slot);

                var input = StableIdInputs.Method(
                    typeIds[i], methodName, methodGenericParams.Length,
                    CanonicalName(returnType), paramList.Select(p => CanonicalName(p.Type)));
                pendingMethods.Add(new PendingMethod(symbol, input));
            }

            // The underlying type is the enum's parentIndex (see systemEnumIndex above); the
            // instance field value__ carries the same type and is the fallback.
            EnumInfo? enumInfo = enumUnderlying is TypeRef.Primitive underlying ? new EnumInfo(underlying.Kind) : null;
            if (kind == TypeKind.Enum && enumInfo is null)
            {
                for (var j = 0; j < t.FieldCount; j++)
                {
                    var f = metadata.Fields[t.FieldStart + j];
                    if (metadata.GetString(f.NameIndex) != "value__")
                    {
                        continue;
                    }

                    if (typeRefResolver.Resolve(f.TypeIndex) is TypeRef.Primitive prim)
                    {
                        enumInfo = new EnumInfo(prim.Kind);
                    }

                    break;
                }
            }

            typeSymbols[i] = new TypeSymbol(
                Id: typeIds[i],
                Image: imageIndexForTypeDef[i] >= 0 ? imageIds[imageIndexForTypeDef[i]] : default,
                Namespace: namespaceOf[i],
                Name: name[i],
                FullName: fullNameOf[i],
                FlatName: null,
                DeclaringType: declaringTypeDefIndex[i] is int dp ? typeIdByTypeDefIndex[dp] : null,
                BaseType: baseTypeRef,
                Interfaces: interfaces.MoveToImmutable(),
                Kind: kind,
                Flags: flags,
                Attributes: attrs,
                InstanceSize: resolved.GetTypeSize(i),
                StaticSize: resolved.GetStaticFieldsSize(i),
                Fields: [], // filled in after round 2 assigns field ids.
                Methods: [], // filled in after round 2 assigns method ids.
                NestedTypes: nestedTypes.MoveToImmutable(),
                GenericParameters: genericParams,
                Enum: enumInfo,
                Token: t.Token,
                Layout: LayoutStatus.Unknown, // TODO(track B / A3): Model/Layout/ fills this in.
                Emit: Emission.Full);
        }

        if (enumsWithoutSystemEnum > 0)
        {
            bag.Add(Severity.Degraded, DiagnosticCodes.OpaqueTypeRef,
                $"could not resolve a type reference: {enumsWithoutSystemEnum} enum(s) need System.Enum as their base type, "
                + "but no type definition is named System.Enum",
                context: "System.Enum",
                suggestion: "every IL2CPP build ships mscorlib's System.Enum; if it is missing, the metadata is truncated or not a Unity IL2CPP build.");
        }

        if (badVas.Count > 0)
        {
            bag.Add(Severity.Degraded, DiagnosticCodes.MethodVaOutsideImage,
                $"{badVas.Count} method code address(es) are below the image base (0x{imageBase:X}) or more than 4 GiB above it; "
                + "those methods get Rva = null instead of a truncated address",
                context: string.Join("; ", badVas.Take(5).Select(b => $"methods[{b.MethodIndex}] VA=0x{b.Va:X}")),
                suggestion: "the codeGenModules method-pointer table is probably misread for this binary (packed, relocated, or a stale "
                    + "Il2CppCodeGenModule layout in the schema) — compare a few addresses against another dumper before trusting any RVA.");
        }

        // --- Round 2 of stable ids: fields + methods, now that every TypeId is final. ---
        var fieldInputs = StableIdInputs.Disambiguate(
            [.. pendingFields.Select(f => f.Input)], "field",
            k => fullNameOf[pendingFields[k].TypeDefIndex] + "::" + pendingFields[k].Name, bag);
        var methodInputs = StableIdInputs.Disambiguate(
            [.. pendingMethods.Select(m => m.Input)], "method",
            k => fullNameByTypeId[pendingMethods[k].Symbol.DeclaringType] + "::" + pendingMethods[k].Symbol.Name, bag);

        var round2 = StableIdAssigner.Assign(fieldInputs.Concat(methodInputs), bag);

        var allFieldSymbols = ImmutableArray.CreateBuilder<FieldSymbol>(pendingFields.Count);
        for (var k = 0; k < pendingFields.Count; k++)
        {
            var pf = pendingFields[k];
            allFieldSymbols.Add(BuildFieldSymbol(
                typeIds[pf.TypeDefIndex], new FieldId(round2[fieldInputs[k]]), pf.Row, pf.Name, pf.Type, pf.Decoded));
        }

        var allMethodSymbols = ImmutableArray.CreateBuilder<MethodSymbol>(pendingMethods.Count);
        for (var k = 0; k < pendingMethods.Count; k++)
        {
            allMethodSymbols.Add(pendingMethods[k].Symbol with { Id = new MethodId(round2[methodInputs[k]]) });
        }

        // Each type's Fields/Methods are its own contiguous range of the flat lists above (they
        // were appended type by type, in metadata order).
        var finalTypes = ImmutableArray.CreateBuilder<TypeSymbol>(n);
        for (var i = 0; i < n; i++)
        {
            var (fieldStart, fieldCount) = fieldRangeOfType[i];
            var (methodStart, methodCount) = methodRangeOfType[i];
            var fieldIds = ImmutableArray.CreateBuilder<FieldId>(fieldCount);
            for (var k = 0; k < fieldCount; k++)
            {
                fieldIds.Add(allFieldSymbols[fieldStart + k].Id);
            }

            var methodIds = ImmutableArray.CreateBuilder<MethodId>(methodCount);
            for (var k = 0; k < methodCount; k++)
            {
                methodIds.Add(allMethodSymbols[methodStart + k].Id);
            }

            finalTypes.Add(typeSymbols[i] with { Fields = fieldIds.MoveToImmutable(), Methods = methodIds.MoveToImmutable() });
        }

        var imageSymbols = ImmutableArray.CreateBuilder<ImageSymbol>(metadata.Images.Length);
        for (var i = 0; i < metadata.Images.Length; i++)
        {
            // The image's own typeStart/typeCount range, clipped exactly as
            // BuildImageIndexForTypeDef clipped it, keeping only the types that range actually
            // assigned to this image (so ImageSymbol.Types and TypeSymbol.Image always agree).
            var img = metadata.Images[i];
            var start = Math.Max(img.TypeStart, 0);
            var end = Math.Min(img.TypeStart + (int)img.TypeCount, n);
            var types = ImmutableArray.CreateBuilder<TypeId>(Math.Max(end - start, 0));
            for (var t = start; t < end; t++)
            {
                if (imageIndexForTypeDef[t] == i)
                {
                    types.Add(typeIds[t]);
                }
            }

            var assemblyName = assemblyIndexForImage.TryGetValue(i, out var asmIndex)
                ? metadata.GetString(metadata.Assemblies[asmIndex].Name.NameIndex)
                : imageNames[i];
            imageSymbols.Add(new ImageSymbol(imageIds[i], imageNames[i], assemblyName, types.ToImmutable(), img.Token));
        }

        return new SymbolModel(
            provenance,
            imageSymbols.ToImmutable(),
            finalTypes.MoveToImmutable(),
            allMethodSymbols.MoveToImmutable(),
            allFieldSymbols.MoveToImmutable(),
            ImmutableArray<GenericInstanceSymbol>.Empty, // M5 (B-9), always empty before then.
            [.. bag]);
    }

    /// <summary>
    /// <see cref="MethodSymbol.Rva"/> is relative to the image base: <c>va - imageBase</c>, and only
    /// when that is non-negative and fits in 32 bits. Returns <see langword="false"/> otherwise —
    /// never a truncated value (the builder reports those as
    /// <see cref="DiagnosticCodes.MethodVaOutsideImage"/>).
    /// </summary>
    public static bool TryVaToRva(ulong va, ulong imageBase, out uint rva)
    {
        if (va < imageBase || va - imageBase > uint.MaxValue)
        {
            rva = 0;
            return false;
        }

        rva = (uint)(va - imageBase);
        return true;
    }

    private readonly record struct PendingField(
        int TypeDefIndex, Il2CppFieldDefinition Row, string Name, TypeRef Type, DecodedIl2CppType? Decoded, string Input);

    private readonly record struct PendingMethod(MethodSymbol Symbol, string Input);

    /// <summary><c>Il2CppTypeDefinition.bitfield</c> bits, as libil2cpp's GlobalMetadata.cpp numbers
    /// them (<c>kBitIsValueType = 1</c>, <c>kBitIsEnum = 2</c>; bit n is <c>1 &lt;&lt; (n - 1)</c>).</summary>
    private const uint BitfieldIsValueType = 1u << 0;
    private const uint BitfieldIsEnum = 1u << 1;

    /// <summary>
    /// Enum and struct come from the type definition's own bitfield — the same bits libil2cpp reads
    /// for <c>Il2CppClass.enumtype</c>/<c>valuetype</c> — not from the parent's name: an enum's
    /// <c>parentIndex</c> names its underlying integer type, not <c>System.Enum</c>, so a
    /// parent-name test classifies every enum as a class.
    /// </summary>
    private static TypeKind ClassifyTypeKind(TypeAttributes attrs, uint bitfield, string? parentFullName)
    {
        if ((attrs & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
        {
            return TypeKind.Interface;
        }

        if ((bitfield & BitfieldIsEnum) != 0)
        {
            return TypeKind.Enum;
        }

        if ((bitfield & BitfieldIsValueType) != 0)
        {
            return TypeKind.Struct;
        }

        if (parentFullName == "System.MulticastDelegate")
        {
            return TypeKind.Delegate;
        }

        return TypeKind.Class;
    }

    /// <summary>The type-definition index of <c>System.Enum</c>: mscorlib's if present, else the first
    /// one in metadata order, else -1.</summary>
    private static int FindSystemEnum(string[] fullNameOf, int[] imageIndexForTypeDef, string[] imageNames)
    {
        var first = -1;
        for (var i = 0; i < fullNameOf.Length; i++)
        {
            if (fullNameOf[i] != "System.Enum")
            {
                continue;
            }

            var img = imageIndexForTypeDef[i];
            if (img >= 0 && imageNames[img] == "mscorlib.dll")
            {
                return i;
            }

            if (first < 0)
            {
                first = i;
            }
        }

        return first;
    }

    private static ImmutableArray<GenericParam> BuildGenericParams(MetadataFile metadata, int genericContainerIndex)
    {
        if (genericContainerIndex < 0 || genericContainerIndex >= metadata.GenericContainers.Length)
        {
            return ImmutableArray<GenericParam>.Empty;
        }

        var c = metadata.GenericContainers[genericContainerIndex];
        if (c.TypeArgc <= 0 || c.GenericParameterStart < 0)
        {
            return ImmutableArray<GenericParam>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<GenericParam>(c.TypeArgc);
        for (var j = 0; j < c.TypeArgc; j++)
        {
            var index = c.GenericParameterStart + j;
            if (index < 0 || index >= metadata.GenericParameters.Length)
            {
                break;
            }

            var gp = metadata.GenericParameters[index];
            builder.Add(new GenericParam(gp.Num, metadata.GetString(gp.NameIndex), (GenericParameterAttributes)gp.Flags));
        }

        return builder.ToImmutable();
    }

    /// <summary>Field construction — the single obvious place track B's <c>Model/Layout/</c> and
    /// default-value-decoding work plug in.</summary>
    private static FieldSymbol BuildFieldSymbol(
        TypeId declaringType, FieldId id, Il2CppFieldDefinition row, string name, TypeRef type, DecodedIl2CppType? decoded)
    {
        // Field attributes live on the field's OWN Il2CppType.attrs, not on Il2CppFieldDefinition
        // (which carries no flags field at all) — same convention Il2CppTypeBits already used for
        // M2's field-offset validation (doc 05 §7.3).
        var attrs = decoded is { } d ? (FieldAttributes)d.Attrs : default;
        var storage = (attrs & FieldAttributes.Literal) != 0 ? FieldStorage.Literal
            : (attrs & FieldAttributes.Static) != 0 ? FieldStorage.Static
            : FieldStorage.Instance;

        // TODO(track B / A3): Model/Layout/ resolves the real per-instance/per-static byte offset
        // (header-adjusted, doc 06 §4) and may upgrade FieldStorage.Static to .ThreadStatic on the
        // -1 offset sentinel; Resolve/DefaultValueDecoder.cs decodes ConstantValue for a Literal
        // field from fieldDefaultValues/DefaultValueData. Both stay null/Static here on purpose —
        // see this file's class-level remarks.
        return new FieldSymbol(
            id, declaringType, name, EmitName: null, type,
            Offset: null, storage, ConstantValue: null, attrs, row.Token);
    }

    /// <summary>Parameter construction — the other place track B's default-value decoding plugs in
    /// (<see cref="ParamSymbol.DefaultValue"/>).</summary>
    private static ParamSymbol BuildParamSymbol(MetadataFile metadata, TypeRefResolver resolver, int parameterIndex)
    {
        var p = metadata.Parameters[parameterIndex];
        var type = resolver.Resolve(p.TypeIndex);
        var decoded = resolver.DecodeAt(p.TypeIndex);

        var modifier = ParamModifier.None;
        if (decoded is { Byref: true } d)
        {
            var paramAttrs = (ParameterAttributes)d.Attrs;
            modifier = (paramAttrs & ParameterAttributes.Out) != 0 ? ParamModifier.Out
                : (paramAttrs & ParameterAttributes.In) != 0 ? ParamModifier.In
                : ParamModifier.Ref;
        }

        // TODO(track B / A3): Resolve/DefaultValueDecoder.cs decodes DefaultValue from
        // parameterDefaultValues/DefaultValueData when this parameter has a default. Stays null
        // here on purpose — see this file's class-level remarks.
        return new ParamSymbol(metadata.GetString(p.NameIndex), type, modifier, DefaultValue: null);
    }

    /// <summary>I-5's RVA-sharing criterion: one pass over every method with code, grouping by RVA
    /// — an RVA claimed by more than one method DEFINITION means the compiled body is shared
    /// generic code (doc 06 §5).</summary>
    private static HashSet<ulong> BuildSharedRvaSet(ResolvedImage resolved, MetadataFile metadata)
    {
        var countByRva = new Dictionary<ulong, int>();
        for (var i = 0; i < metadata.Methods.Length; i++)
        {
            if (resolved.GetMethodVa(i) is ulong rva)
            {
                countByRva[rva] = countByRva.GetValueOrDefault(rva) + 1;
            }
        }

        var shared = new HashSet<ulong>();
        foreach (var (rva, count) in countByRva)
        {
            if (count > 1)
            {
                shared.Add(rva);
            }
        }

        return shared;
    }

    private static int[] BuildImageIndexForTypeDef(MetadataFile metadata)
    {
        var result = new int[metadata.TypeDefinitions.Length];
        Array.Fill(result, -1);
        for (var imageIndex = 0; imageIndex < metadata.Images.Length; imageIndex++)
        {
            var img = metadata.Images[imageIndex];
            var start = img.TypeStart;
            var end = start + (int)img.TypeCount;
            for (var t = Math.Max(start, 0); t < Math.Min(end, result.Length); t++)
            {
                result[t] = imageIndex;
            }
        }

        return result;
    }

    private static Dictionary<int, int> BuildAssemblyIndexForImage(MetadataFile metadata)
    {
        var result = new Dictionary<int, int>(metadata.Assemblies.Length);
        for (var a = 0; a < metadata.Assemblies.Length; a++)
        {
            result[metadata.Assemblies[a].ImageIndex] = a;
        }

        return result;
    }
}
