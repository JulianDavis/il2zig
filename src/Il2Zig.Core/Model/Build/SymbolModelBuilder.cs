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
        // NAME (not id), so this round has no forward dependency on anything computed later. ---
        var imageInputs = new string[metadata.Images.Length];
        for (var i = 0; i < imageInputs.Length; i++)
        {
            imageInputs[i] = "I|" + imageNames[i];
        }

        var typeInputs = new string[n];
        for (var i = 0; i < n; i++)
        {
            var owningImage = imageIndexForTypeDef[i];
            var imageName = owningImage >= 0 ? imageNames[owningImage] : "<unowned>";
            typeInputs[i] = "T|" + imageName + "|" + fullNameOf[i];
        }

        var round1 = StableIdAssigner.Assign(imageInputs.Concat(typeInputs), bag);

        var imageIds = new ImageId[metadata.Images.Length];
        for (var i = 0; i < imageIds.Length; i++)
        {
            imageIds[i] = new ImageId(round1[imageInputs[i]]);
        }

        var typeIds = new TypeId[n];
        for (var i = 0; i < n; i++)
        {
            typeIds[i] = new TypeId(round1[typeInputs[i]]);
        }

        var typeIdByTypeDefIndex = new Dictionary<int, TypeId>(n);
        for (var i = 0; i < n; i++)
        {
            typeIdByTypeDefIndex[i] = typeIds[i];
        }

        var typeInfoByTypeId = new Dictionary<TypeId, (string FullName, string Name)>(n);
        for (var i = 0; i < n; i++)
        {
            typeInfoByTypeId[typeIds[i]] = (fullNameOf[i], name[i]);
        }

        // --- Step 2: resolve type references (I-2), memoised. ---
        var typeRefResolver = new TypeRefResolver(image, metadata, decodedTypes, typeIdByTypeDefIndex, bag);
        string CanonicalName(TypeRef r) => CanonicalTypeRefName.Format(r, id => typeInfoByTypeId[id]);

        // --- One grouping pass for I-5's RVA-sharing criterion, before building any MethodSymbol. ---
        var sharedRvas = BuildSharedRvaSet(resolved, metadata);

        // --- Steps 3-5 (offsets deferred; classify methods; RequiresRealMethodInfo) + per-type
        // assembly of Fields/Methods/NestedTypes/Interfaces/GenericParameters, all in metadata
        // order. Method/field stable-id INPUT strings are collected here (round 2 needs every
        // TypeId finalised first, which round 1 above already did) but not yet turned into ids. ---
        var typeSymbols = new TypeSymbol?[n];
        var fieldsByType = new ImmutableArray<FieldSymbol>[n];
        var methodsByType = new ImmutableArray<MethodSymbol>[n];
        var fieldInputs = new List<string>();
        var methodInputs = new List<string>();
        var allFields = new List<(int TypeDefIndex, Il2CppFieldDefinition Row, TypeRef Type, DecodedIl2CppType? Decoded, string Input)>();
        var allMethods = new List<(int TypeDefIndex, Il2CppMethodDefinition Row, int GlobalIndex, TypeRef ReturnType, ImmutableArray<ParamSymbol> Params, string Input)>();

        for (var i = 0; i < n; i++)
        {
            var t = typeDefs[i];

            var baseTypeRef = t.ParentIndex == -1 ? null : typeRefResolver.Resolve(t.ParentIndex);
            var parentTypeDefIndex = t.ParentIndex == -1 ? (int?)null : KlassIndexOf(t.ParentIndex);
            var parentFullName = parentTypeDefIndex is int pi ? fullNameOf[pi] : null;
            var attrs = (TypeAttributes)t.Flags;

            var kind = ClassifyTypeKind(attrs, parentFullName, fullNameOf[i]);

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
            var fields = ImmutableArray.CreateBuilder<FieldId>(t.FieldCount);
            for (var j = 0; j < t.FieldCount; j++)
            {
                var f = metadata.Fields[t.FieldStart + j];
                var fieldType = typeRefResolver.Resolve(f.TypeIndex);
                var fieldDecoded = typeRefResolver.DecodeAt(f.TypeIndex);
                var fieldName = metadata.GetString(f.NameIndex);
                var input = "F|" + typeIds[i] + "|" + fieldName;
                fieldInputs.Add(input);
                allFields.Add((i, f, fieldType, fieldDecoded, input));
                fields.Add(default); // placeholder; replaced after round 2 assigns ids.
            }

            // --- Methods: doc 06 §1.3. ---
            var accessorKinds = MethodClassifier.BuildAccessorKindsByRelativeIndex(metadata, t);
            var methods = ImmutableArray.CreateBuilder<MethodId>(t.MethodCount);
            for (var j = 0; j < t.MethodCount; j++)
            {
                var globalIndex = t.MethodStart + j;
                var m = metadata.Methods[globalIndex];
                var methodName = metadata.GetString(m.NameIndex);
                var returnType = typeRefResolver.Resolve(m.ReturnType);

                var @params = ImmutableArray.CreateBuilder<ParamSymbol>(m.ParameterCount);
                for (var p = 0; p < m.ParameterCount; p++)
                {
                    @params.Add(BuildParamSymbol(metadata, typeRefResolver, m.ParameterStart + p));
                }

                var paramList = @params.MoveToImmutable();
                var input = "M|" + typeIds[i] + "|" + methodName + "|" + CanonicalName(returnType) + "|"
                    + string.Join(",", paramList.Select(p => CanonicalName(p.Type)));
                methodInputs.Add(input);
                allMethods.Add((i, m, globalIndex, returnType, paramList, input));
                methods.Add(default); // placeholder; replaced after round 2.
            }

            EnumInfo? enumInfo = null;
            if (kind == TypeKind.Enum)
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
                Fields: fields.MoveToImmutable(), // placeholders — patched below.
                Methods: methods.MoveToImmutable(), // placeholders — patched below.
                NestedTypes: nestedTypes.MoveToImmutable(),
                GenericParameters: genericParams,
                Enum: enumInfo,
                Token: t.Token,
                Layout: LayoutStatus.Unknown, // TODO(track B / A3): Model/Layout/ fills this in.
                Emit: Emission.Full);
        }

        // --- Round 2 of stable ids: fields + methods, now that every TypeId is final. ---
        var round2 = StableIdAssigner.Assign(fieldInputs.Concat(methodInputs), bag);

        var fieldSymbolByInput = new Dictionary<string, FieldSymbol>(allFields.Count);
        var fieldsByTypeBuilders = new Dictionary<int, ImmutableArray<FieldId>.Builder>();
        foreach (var (typeDefIndex, row, fieldType, decoded, input) in allFields)
        {
            var fieldId = new FieldId(round2[input]);
            var symbol = BuildFieldSymbol(metadata, typeIds[typeDefIndex], fieldId, row, fieldType, decoded);
            fieldSymbolByInput[input] = symbol;
            if (!fieldsByTypeBuilders.TryGetValue(typeDefIndex, out var b))
            {
                fieldsByTypeBuilders[typeDefIndex] = b = ImmutableArray.CreateBuilder<FieldId>();
            }

            b.Add(fieldId);
        }

        var methodSymbolByInput = new Dictionary<string, MethodSymbol>(allMethods.Count);
        var methodsByTypeBuilders = new Dictionary<int, ImmutableArray<MethodId>.Builder>();
        foreach (var (typeDefIndex, row, globalIndex, returnType, paramList, input) in allMethods)
        {
            var methodId = new MethodId(round2[input]);
            var kindKey = typeDefIndex;
            var relativeIndex = globalIndex - typeDefs[typeDefIndex].MethodStart;
            var accessorKinds = MethodClassifier.BuildAccessorKindsByRelativeIndex(metadata, typeDefs[typeDefIndex]);
            var methodKind = MethodClassifier.Classify(metadata.GetString(row.NameIndex), (MethodAttributes)row.Flags, relativeIndex, accessorKinds);
            var rva = resolved.GetMethodVa(globalIndex);
            var requiresRealMethodInfo = row.GenericContainerIndex != -1
                || typeDefs[typeDefIndex].GenericContainerIndex != -1
                || (rva is ulong rvaValue && sharedRvas.Contains(rvaValue));

            var symbol = new MethodSymbol(
                Id: methodId,
                DeclaringType: typeIds[typeDefIndex],
                Name: metadata.GetString(row.NameIndex),
                EmitName: null,
                ReturnType: returnType,
                Parameters: paramList,
                Kind: methodKind,
                Rva: rva.HasValue ? (uint)rva.Value : null,
                AdjustorThunkRva: null,
                RequiresRealMethodInfo: requiresRealMethodInfo,
                GenericParameters: BuildGenericParams(metadata, row.GenericContainerIndex),
                Attributes: (MethodAttributes)row.Flags,
                ImplAttributes: (MethodImplAttributes)row.Iflags,
                Token: row.Token,
                VTableSlot: row.Slot == ushort.MaxValue ? -1 : row.Slot);

            methodSymbolByInput[input] = symbol;
            if (!methodsByTypeBuilders.TryGetValue(typeDefIndex, out var b))
            {
                methodsByTypeBuilders[typeDefIndex] = b = ImmutableArray.CreateBuilder<MethodId>();
            }

            b.Add(methodId);
        }

        // Patch each TypeSymbol's Fields/Methods arrays (built as placeholders above, in metadata
        // order — ImmutableArray.CreateBuilder preserves insertion order, so the builders above are
        // already in the right order; no re-sort needed).
        var finalTypes = ImmutableArray.CreateBuilder<TypeSymbol>(n);
        for (var i = 0; i < n; i++)
        {
            var t = typeSymbols[i]!;
            var finalFields = fieldsByTypeBuilders.TryGetValue(i, out var fb) ? fb.ToImmutable() : ImmutableArray<FieldId>.Empty;
            var finalMethods = methodsByTypeBuilders.TryGetValue(i, out var mb) ? mb.ToImmutable() : ImmutableArray<MethodId>.Empty;
            finalTypes.Add(t with { Fields = finalFields, Methods = finalMethods });
        }

        var allFieldSymbols = ImmutableArray.CreateBuilder<FieldSymbol>(allFields.Count);
        foreach (var (_, _, _, _, input) in allFields)
        {
            allFieldSymbols.Add(fieldSymbolByInput[input]);
        }

        var allMethodSymbols = ImmutableArray.CreateBuilder<MethodSymbol>(allMethods.Count);
        foreach (var (_, _, _, _, _, input) in allMethods)
        {
            allMethodSymbols.Add(methodSymbolByInput[input]);
        }

        var imageSymbols = ImmutableArray.CreateBuilder<ImageSymbol>(metadata.Images.Length);
        for (var i = 0; i < metadata.Images.Length; i++)
        {
            var types = ImmutableArray.CreateBuilder<TypeId>();
            for (var t = 0; t < n; t++)
            {
                if (imageIndexForTypeDef[t] == i)
                {
                    types.Add(typeIds[t]);
                }
            }

            var img = metadata.Images[i];
            var assemblyName = assemblyIndexForImage.TryGetValue(i, out var asmIndex)
                ? metadata.GetString(metadata.Assemblies[asmIndex].Name.NameIndex)
                : imageNames[i];
            imageSymbols.Add(new ImageSymbol(imageIds[i], imageNames[i], assemblyName, types.ToImmutable(), img.Token));
        }

        return new SymbolModel(
            provenance,
            imageSymbols.ToImmutable(),
            finalTypes.ToImmutable(),
            allMethodSymbols.ToImmutable(),
            allFieldSymbols.ToImmutable(),
            ImmutableArray<GenericInstanceSymbol>.Empty, // M5 (B-9), always empty before then.
            [.. bag]);
    }

    private static TypeKind ClassifyTypeKind(TypeAttributes attrs, string? parentFullName, string ownFullName)
    {
        if ((attrs & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
        {
            return TypeKind.Interface;
        }

        if (parentFullName == "System.Enum")
        {
            return TypeKind.Enum;
        }

        if (parentFullName == "System.ValueType" && ownFullName != "System.Enum")
        {
            return TypeKind.Struct;
        }

        if (parentFullName == "System.MulticastDelegate")
        {
            return TypeKind.Delegate;
        }

        return TypeKind.Class;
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
        MetadataFile metadata, TypeId declaringType, FieldId id, Il2CppFieldDefinition row, TypeRef type, DecodedIl2CppType? decoded)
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
            id, declaringType, metadata.GetString(row.NameIndex), EmitName: null, type,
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
