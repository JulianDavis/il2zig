using System.Collections.Immutable;
using Il2Zig.Fixtures.Layout;

namespace Il2Zig.Fixtures;

/// <summary>
/// Turns the collection-time specs (<see cref="ImageSpec"/> etc., what the fluent DSL recorded)
/// into a fully laid-out model — every <see cref="TypeRef"/> resolved, every index assigned — and
/// hands that to <see cref="MetadataWriter"/> to produce bytes. This is the one place that
/// implements the design decisions documented on <see cref="TypeRefEntry"/> and
/// <see cref="Fixture"/>: external-reference auto-vivification, and the type-reference registry.
/// </summary>
internal static class FixtureResolver
{
    public static Fixture Resolve(
        string schemaVersion, IReadOnlyList<ImageSpec> imageSpecs, FieldOffsetMode fieldOffsetMode,
        bool exportRegistrationSymbols = false, int genericContainerCount = 0, int? typeIndexWidthOverride = null)
    {
        // --- Pass 1: assign TypeDefinitionIndex to every declared type, in image-then-declaration
        // order. This order is what makes fieldStart/methodStart monotonic later: types are always
        // processed in this same order when Fields/Methods are laid out. ---
        var declared = new List<(ImageSpec Image, TypeSpec Spec, int TypeDefIndex)>();
        var declaredNameToIndex = new Dictionary<(string, string), int>();
        foreach (var image in imageSpecs)
        {
            foreach (var type in image.Types)
            {
                var key = (type.Namespace, type.Name);
                if (!declaredNameToIndex.TryAdd(key, declared.Count))
                {
                    throw new InvalidOperationException(
                        $"Type {type.Namespace}.{type.Name} is declared more than once.");
                }

                declared.Add((image, type, declared.Count));
            }
        }

        var declaredCount = declared.Count;

        // --- Type-reference registry (see TypeRefEntry's remarks for why this exists). Every
        // declared type is pre-seeded with its own "self" entry before the walk below, so a
        // self-reference (doc 11 §2's StaticMethod("get_Local", Ref("Game", "PlayerController"))
        // resolves without creating a duplicate. ---
        var registry = new List<TypeRefEntry>();
        var primToIndex = new Dictionary<Prim, int>();
        var namedToIndex = new Dictionary<(string, string), int>();
        var externalStubs = new List<(string Namespace, string Name, int TypeDefIndex)>();
        var nextTypeDefIndex = declaredCount;

        foreach (var (_, spec, typeDefIndex) in declared)
        {
            var typeIndex = registry.Count;
            registry.Add(new TypeRefEntry(typeIndex, TypeRefKind.Defined, null, spec.Namespace, spec.Name, typeDefIndex));
            namedToIndex[(spec.Namespace, spec.Name)] = typeIndex;
        }

        int ResolveTypeRef(TypeRef typeRef) => typeRef switch
        {
            PrimitiveTypeRef prim => ResolvePrimitive(prim.Prim),
            NamedTypeRef named => ResolveNamed(named),
            _ => throw new NotSupportedException($"Unknown TypeRef kind: {typeRef.GetType()}"),
        };

        // M2: FieldBuilder.StaticField's dedicated, non-deduplicated registry entry — see
        // TypeRefEntry's remarks on FieldAttrs for why static fields can't share the ordinary
        // deduplicated entry a same-typed instance field would resolve to.
        const ushort StaticFieldAttr = 0x0010; // System.Reflection.FieldAttributes.Static

        int ResolveStaticFieldTypeRef(TypeRef typeRef)
        {
            switch (typeRef)
            {
                case PrimitiveTypeRef prim:
                {
                    var typeIndex = registry.Count;
                    registry.Add(new TypeRefEntry(typeIndex, TypeRefKind.Primitive, prim.Prim, null, null, null, StaticFieldAttr));
                    return typeIndex;
                }

                case NamedTypeRef named:
                {
                    // Ensure the underlying type is registered/resolved (possibly auto-vivifying an
                    // external stub) via the ordinary shared path, then clone its resolved shape
                    // into a fresh, non-deduplicated slot carrying the Static attribute.
                    var sharedIndex = ResolveNamed(named);
                    var shared = registry[sharedIndex];
                    var typeIndex = registry.Count;
                    registry.Add(shared with { TypeIndex = typeIndex, FieldAttrs = StaticFieldAttr });
                    return typeIndex;
                }

                default:
                    throw new NotSupportedException($"Unknown TypeRef kind: {typeRef.GetType()}");
            }
        }

        int ResolvePrimitive(Prim prim)
        {
            if (primToIndex.TryGetValue(prim, out var existing))
            {
                return existing;
            }

            var typeIndex = registry.Count;
            registry.Add(new TypeRefEntry(typeIndex, TypeRefKind.Primitive, prim, null, null, null));
            primToIndex[prim] = typeIndex;
            return typeIndex;
        }

        int ResolveNamed(NamedTypeRef named)
        {
            var key = (named.Namespace, named.Name);
            if (namedToIndex.TryGetValue(key, out var existing))
            {
                return existing;
            }

            // Not declared anywhere in this builder -> auto-vivify a minimal external stub
            // TypeDefinition (see TypeRefEntry's remarks). Its TypeDefinitionIndex is assigned now
            // but it isn't placed into Fields/Methods/Images until pass 3, after every reference
            // has been walked and the final external set is known.
            var stubTypeDefIndex = nextTypeDefIndex++;
            externalStubs.Add((named.Namespace, named.Name, stubTypeDefIndex));
            var typeIndex = registry.Count;
            registry.Add(new TypeRefEntry(typeIndex, TypeRefKind.External, null, named.Namespace, named.Name, stubTypeDefIndex));
            namedToIndex[key] = typeIndex;
            return typeIndex;
        }

        // --- Pass 2: walk every reference (base type, field types, return types, parameter types)
        // in declaration order, resolving/discovering as we go. ---
        var parentTypeIndexByTypeDef = new Dictionary<int, int>();
        foreach (var (_, spec, typeDefIndex) in declared)
        {
            if (spec.Parent is not null)
            {
                parentTypeIndexByTypeDef[typeDefIndex] = ResolveTypeRef(spec.Parent);
            }

            foreach (var field in spec.Fields)
            {
                ResolveTypeRef(field.Type);
            }

            foreach (var method in spec.Methods)
            {
                ResolveTypeRef(method.ReturnType);
                foreach (var param in method.Params)
                {
                    ResolveTypeRef(param.Type);
                }
            }
        }

        // --- Pass 3: lay out Fields/Methods/Parameters globally, in TypeDefinitionIndex order
        // (declared types first — already in that order — then external stubs, which contribute
        // zero fields/methods each but must still appear so byval/parent TypeIndex references and
        // per-image type ranges line up). ---
        var writerFields = new List<WriterField>();
        var writerMethods = new List<WriterMethod>();
        var writerParams = new List<WriterParam>();
        var writerTypes = new List<WriterType>();

        var publicFields = new List<FixtureField>();
        var publicMethods = new List<FixtureMethod>();
        var publicTypes = new List<FixtureType>();

        // Declaring image lookup for public FixtureMethod/FixtureType records.
        var owningImageByTypeDef = new Dictionary<int, int>();
        for (var imageIndex = 0; imageIndex < imageSpecs.Count; imageIndex++)
        {
            foreach (var type in imageSpecs[imageIndex].Types)
            {
                owningImageByTypeDef[declaredNameToIndex[(type.Namespace, type.Name)]] = imageIndex;
            }
        }

        foreach (var (image, spec, typeDefIndex) in declared)
        {
            var imageIndex = owningImageByTypeDef[typeDefIndex];
            var fieldStart = writerFields.Count;
            foreach (var field in spec.Fields)
            {
                var fieldIndex = writerFields.Count;
                var typeIndex = field.IsStatic ? ResolveStaticFieldTypeRef(field.Type) : ResolveTypeRef(field.Type);
                var token = MetadataConstants.MakeToken(MetadataConstants.FieldTableId, fieldIndex + 1);
                writerFields.Add(new WriterField(fieldIndex, field.Name, typeDefIndex, typeIndex, token));
                publicFields.Add(new FixtureField(fieldIndex, field.Name, typeDefIndex, field.Offset, field.IsStatic));
            }

            var methodStart = writerMethods.Count;
            foreach (var method in spec.Methods)
            {
                var methodIndex = writerMethods.Count;
                var returnTypeIndex = ResolveTypeRef(method.ReturnType);
                var parameterStart = writerParams.Count;
                foreach (var param in method.Params)
                {
                    var paramIndex = writerParams.Count;
                    var paramTypeIndex = ResolveTypeRef(param.Type);
                    var paramToken = MetadataConstants.MakeToken(MetadataConstants.ParamTableId, paramIndex + 1);
                    writerParams.Add(new WriterParam(paramIndex, param.Name, paramTypeIndex, paramToken));
                }

                var methodToken = MetadataConstants.MakeToken(MetadataConstants.MethodDefTableId, methodIndex + 1);
                writerMethods.Add(new WriterMethod(
                    methodIndex, method.Name, typeDefIndex, returnTypeIndex,
                    parameterStart, method.Params.Count, methodToken, method.IsStatic));
                publicMethods.Add(new FixtureMethod(
                    methodIndex, method.Name, methodToken, typeDefIndex, imageIndex, method.IsStatic, method.Rva));
            }

            var byvalTypeIndex = namedToIndex[(spec.Namespace, spec.Name)];
            var parentTypeIndex = parentTypeIndexByTypeDef.GetValueOrDefault(typeDefIndex, MetadataConstants.InvalidIndex);
            var typeToken = MetadataConstants.MakeToken(MetadataConstants.TypeDefTableId, typeDefIndex + 1);
            writerTypes.Add(new WriterType(
                typeDefIndex, spec.Namespace, spec.Name, byvalTypeIndex, parentTypeIndex,
                fieldStart, spec.Fields.Count, methodStart, spec.Methods.Count, typeToken));
            publicTypes.Add(new FixtureType(
                typeDefIndex, spec.Namespace, spec.Name, imageIndex, IsExternalStub: false,
                typeToken, fieldStart, spec.Fields.Count, methodStart, spec.Methods.Count, byvalTypeIndex));
        }

        // External stub types: zero fields/methods, no parent, own image appended after every
        // declared image (see the remarks on TypeRefKind.External).
        var externalImageIndex = imageSpecs.Count;
        foreach (var (@namespace, name, typeDefIndex) in externalStubs)
        {
            var byvalTypeIndex = namedToIndex[(@namespace, name)];
            var typeToken = MetadataConstants.MakeToken(MetadataConstants.TypeDefTableId, typeDefIndex + 1);
            var fieldStart = writerFields.Count;
            var methodStart = writerMethods.Count;
            writerTypes.Add(new WriterType(
                typeDefIndex, @namespace, name, byvalTypeIndex, MetadataConstants.InvalidIndex,
                fieldStart, 0, methodStart, 0, typeToken));
            publicTypes.Add(new FixtureType(
                typeDefIndex, @namespace, name, externalImageIndex, IsExternalStub: true,
                typeToken, fieldStart, 0, methodStart, 0, byvalTypeIndex));
        }

        // --- Images/assemblies: declared images first (1:1 with their assembly, doc 04 §6
        // IL2018), then one synthetic external image/assembly if any Ref/Extends went unresolved.
        var writerImages = new List<WriterImage>();
        var writerAssemblies = new List<WriterAssembly>();
        var publicImages = new List<FixtureImage>();

        var cumulativeTypeStart = 0;
        for (var imageIndex = 0; imageIndex < imageSpecs.Count; imageIndex++)
        {
            var typeCount = imageSpecs[imageIndex].Types.Count;
            var imageToken = MetadataConstants.ImageToken;
            var assemblyToken = MetadataConstants.MakeToken(MetadataConstants.AssemblyTableId, imageIndex + 1);
            writerImages.Add(new WriterImage(imageIndex, imageSpecs[imageIndex].Name, imageIndex, cumulativeTypeStart, typeCount, imageToken));
            writerAssemblies.Add(new WriterAssembly(imageIndex, imageIndex, imageSpecs[imageIndex].Name, assemblyToken));
            publicImages.Add(new FixtureImage(imageIndex, imageSpecs[imageIndex].Name, imageIndex, cumulativeTypeStart, typeCount, IsSyntheticExternal: false));
            cumulativeTypeStart += typeCount;
        }

        if (externalStubs.Count > 0)
        {
            const string syntheticName = "<forge-external>.dll";
            var imageToken = MetadataConstants.ImageToken;
            var assemblyToken = MetadataConstants.MakeToken(MetadataConstants.AssemblyTableId, externalImageIndex + 1);
            writerImages.Add(new WriterImage(externalImageIndex, syntheticName, externalImageIndex, cumulativeTypeStart, externalStubs.Count, imageToken));
            writerAssemblies.Add(new WriterAssembly(externalImageIndex, externalImageIndex, syntheticName, assemblyToken));
            publicImages.Add(new FixtureImage(externalImageIndex, syntheticName, externalImageIndex, cumulativeTypeStart, externalStubs.Count, IsSyntheticExternal: true));
        }

        var bytes = MetadataWriter.Write(
            writerImages, writerAssemblies, writerTypes, writerMethods, writerFields, writerParams,
            registry.Count, genericContainerCount, typeIndexWidthOverride);

        // T-2: plant matching binary-side data for everything the metadata half just published
        // (publicImages/publicTypes/publicMethods/publicFields/registry) — see TypeRefEntry's and
        // Fixture's remarks for why this seam exists.
        var (peBytes, binary) = PeWriter.Write(publicImages, publicTypes, publicMethods, publicFields, registry, fieldOffsetMode, exportRegistrationSymbols);

        return new Fixture(
            schemaVersion,
            ImmutableArray.Create(bytes),
            [.. publicImages],
            [.. publicTypes],
            [.. publicMethods],
            [.. publicFields],
            [.. registry],
            ImmutableArray.Create(peBytes),
            binary);
    }
}

// --- Writer-ready DTOs -------------------------------------------------------------------------
// Everything MetadataWriter needs to place bytes, including the resolved TypeIndex values that
// the public Fixture surface deliberately does not expose (see TypeRefEntry's remarks — those
// indices are a promise to T-2, not something a fixture's own consumers need to see).

internal sealed record WriterType(
    int TypeDefIndex, string Namespace, string Name, int ByvalTypeIndex, int ParentTypeIndex,
    int FieldStart, int FieldCount, int MethodStart, int MethodCount, uint Token);

internal sealed record WriterMethod(
    int MethodIndex, string Name, int DeclaringTypeDefIndex, int ReturnTypeIndex,
    int ParameterStart, int ParameterCount, uint Token, bool IsStatic);

internal sealed record WriterField(
    int FieldIndex, string Name, int DeclaringTypeDefIndex, int TypeIndex, uint Token);

internal sealed record WriterParam(int ParamIndex, string Name, int TypeIndex, uint Token);

internal sealed record WriterImage(
    int ImageIndex, string Name, int AssemblyIndex, int TypeStart, int TypeCount, uint Token);

internal sealed record WriterAssembly(int AssemblyIndex, int ImageIndex, string Name, uint Token);
