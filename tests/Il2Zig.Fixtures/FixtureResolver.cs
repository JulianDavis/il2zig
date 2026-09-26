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
        bool exportRegistrationSymbols = false, int genericContainerCount = 0, int? typeIndexWidthOverride = null,
        IReadOnlyList<string>? genericParameterNames = null)
    {
        // --- Pass 1: assign TypeDefinitionIndex to every declared type, in image-then-declaration
        // order, recursing into M3 slice A1(a)'s nested types depth-first as each parent is
        // visited. This order is what makes fieldStart/methodStart monotonic later: types are
        // always processed in this same order when Fields/Methods are laid out. childTypeDefsByParentKey
        // collects each type's DIRECT nested children's TypeDefinitionIndex, in declaration order —
        // used in pass 3 to lay out the nestedTypes table contiguously per parent. ---
        var declared = new List<(ImageSpec Image, TypeSpec Spec, int TypeDefIndex, TypeSpec? DeclaringSpec)>();
        var declaredNameToIndex = new Dictionary<(string, string), int>();
        var childTypeDefsByParentKey = new Dictionary<(string, string), List<int>>();

        void FlattenType(ImageSpec image, TypeSpec spec, TypeSpec? declaringSpec)
        {
            var key = (spec.Namespace, spec.Name);
            var typeDefIndex = declared.Count;
            if (!declaredNameToIndex.TryAdd(key, typeDefIndex))
            {
                throw new InvalidOperationException(
                    $"Type {spec.Namespace}.{spec.Name} is declared more than once.");
            }

            declared.Add((image, spec, typeDefIndex, declaringSpec));
            if (declaringSpec is not null)
            {
                var parentKey = (declaringSpec.Namespace, declaringSpec.Name);
                if (!childTypeDefsByParentKey.TryGetValue(parentKey, out var siblings))
                {
                    childTypeDefsByParentKey[parentKey] = siblings = [];
                }

                siblings.Add(typeDefIndex);
            }

            foreach (var nested in spec.NestedTypes)
            {
                FlattenType(image, nested, spec);
            }
        }

        foreach (var image in imageSpecs)
        {
            foreach (var type in image.Types)
            {
                FlattenType(image, type, null);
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

        foreach (var (_, spec, typeDefIndex, _) in declared)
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

        // --- Pass 2: walk every reference (base type, field types, return types, parameter types,
        // M3 slice A1(a)'s interfaces/declaring type/event types) in declaration order,
        // resolving/discovering as we go. ---
        var parentTypeIndexByTypeDef = new Dictionary<int, int>();
        var declaringTypeIndexByTypeDef = new Dictionary<int, int>();
        var interfaceTypeIndicesByTypeDef = new Dictionary<int, List<int>>();
        foreach (var (_, spec, typeDefIndex, declaringSpec) in declared)
        {
            if (spec.Parent is not null)
            {
                parentTypeIndexByTypeDef[typeDefIndex] = ResolveTypeRef(spec.Parent);
            }

            if (declaringSpec is not null)
            {
                // declaringTypeIndex is a TypeIndex (byval-type-index space), not a
                // TypeDefinitionIndex — the same space byvalTypeIndex/parentIndex live in. The
                // declaring type was seeded into namedToIndex by the loop just above, since
                // `declared` (and hence that seed loop) already includes every nested type.
                declaringTypeIndexByTypeDef[typeDefIndex] = namedToIndex[(declaringSpec.Namespace, declaringSpec.Name)];
            }

            foreach (var iface in spec.Interfaces)
            {
                var ifaceTypeIndex = ResolveTypeRef(iface);
                if (!interfaceTypeIndicesByTypeDef.TryGetValue(typeDefIndex, out var list))
                {
                    interfaceTypeIndicesByTypeDef[typeDefIndex] = list = [];
                }

                list.Add(ifaceTypeIndex);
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

            foreach (var evt in spec.Events)
            {
                ResolveTypeRef(evt.Type);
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
        var writerProperties = new List<WriterProperty>();
        var writerEvents = new List<WriterEvent>();
        var writerNestedTypeIndices = new List<int>();
        var writerInterfaceIndices = new List<int>();

        // M3 slice A1(c): fieldDefaultValues/parameterDefaultValues + the raw blob they index into.
        var writerFieldDefaultValues = new List<WriterFieldDefaultValue>();
        var writerParameterDefaultValues = new List<WriterParameterDefaultValue>();
        var defaultValueDataBlob = new List<byte>();

        int AppendDefaultValueData(byte[] data)
        {
            var offset = defaultValueDataBlob.Count;
            defaultValueDataBlob.AddRange(data);
            return offset;
        }

        var publicFields = new List<FixtureField>();
        var publicMethods = new List<FixtureMethod>();
        var publicTypes = new List<FixtureType>();

        // Declaring image lookup for public FixtureMethod/FixtureType records — built from
        // `declared` directly (rather than re-walking imageSpecs[*].Types) so a nested type
        // (declared inside its parent, never in an ImageSpec.Types list of its own) still resolves
        // to its top-level ancestor's image.
        var imageIndexBySpec = new Dictionary<ImageSpec, int>();
        for (var i = 0; i < imageSpecs.Count; i++)
        {
            imageIndexBySpec[imageSpecs[i]] = i;
        }

        var owningImageByTypeDef = new Dictionary<int, int>();
        foreach (var (image, _, typeDefIndex, _) in declared)
        {
            owningImageByTypeDef[typeDefIndex] = imageIndexBySpec[image];
        }

        foreach (var (image, spec, typeDefIndex, _) in declared)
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

                if (field.DefaultValueBytes is { } fieldDefaultBytes)
                {
                    var dataIndex = AppendDefaultValueData(fieldDefaultBytes);
                    writerFieldDefaultValues.Add(new WriterFieldDefaultValue(fieldIndex, typeIndex, dataIndex));
                }
            }

            var methodStart = writerMethods.Count;
            var methodIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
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

                    if (param.DefaultValueBytes is { } paramDefaultBytes)
                    {
                        var dataIndex = AppendDefaultValueData(paramDefaultBytes);
                        writerParameterDefaultValues.Add(new WriterParameterDefaultValue(paramIndex, paramTypeIndex, dataIndex));
                    }
                }

                var methodToken = MetadataConstants.MakeToken(MetadataConstants.MethodDefTableId, methodIndex + 1);
                writerMethods.Add(new WriterMethod(
                    methodIndex, method.Name, typeDefIndex, returnTypeIndex,
                    parameterStart, method.Params.Count, methodToken, method.IsStatic,
                    GenericContainerIndex: method.IsGeneric ? 0 : MetadataConstants.InvalidIndex));
                publicMethods.Add(new FixtureMethod(
                    methodIndex, method.Name, methodToken, typeDefIndex, imageIndex, method.IsStatic, method.Rva));
                methodIndexByName[method.Name] = methodIndex;
            }

            // M3 slice A1(a): properties/events reference this type's OWN methods, resolved by name
            // now that methodIndexByName is complete. Coordinator review correction: real IL2CPP
            // stores get/set/add/remove/raise RELATIVE to the declaring type's own methodStart
            // (GlobalMetadata.cpp's GetPropertyInfo/GetEventInfo resolve them as
            // klass->methods[propertyDefinition->get], a per-class 0-based array — confirmed at
            // GlobalMetadata.cpp:1218/1237) — never an absolute index into the global methods
            // table. methodIndexByName stores the absolute writerMethods index, so subtract
            // methodStart here to produce the relative value real IL2CPP actually writes.
            int ResolveMethodRef(string? name) => name is null ? MetadataConstants.InvalidIndex : methodIndexByName[name] - methodStart;

            var propertyStart = writerProperties.Count;
            foreach (var prop in spec.Properties)
            {
                var nameToken = MetadataConstants.MakeToken(MetadataConstants.PropertyTableId, writerProperties.Count + 1);
                writerProperties.Add(new WriterProperty(
                    prop.Name, ResolveMethodRef(prop.GetMethodName), ResolveMethodRef(prop.SetMethodName), nameToken));
            }

            var eventStart = writerEvents.Count;
            foreach (var evt in spec.Events)
            {
                var eventTypeIndex = ResolveTypeRef(evt.Type);
                var eventToken = MetadataConstants.MakeToken(MetadataConstants.EventTableId, writerEvents.Count + 1);
                writerEvents.Add(new WriterEvent(
                    evt.Name, eventTypeIndex, ResolveMethodRef(evt.AddMethodName),
                    ResolveMethodRef(evt.RemoveMethodName), ResolveMethodRef(evt.RaiseMethodName), eventToken));
            }

            var nestedTypesStart = writerNestedTypeIndices.Count;
            var nestedChildren = childTypeDefsByParentKey.GetValueOrDefault((spec.Namespace, spec.Name), []);
            writerNestedTypeIndices.AddRange(nestedChildren);

            var interfacesStart = writerInterfaceIndices.Count;
            var ifaceTypeIndices = interfaceTypeIndicesByTypeDef.GetValueOrDefault(typeDefIndex, []);
            writerInterfaceIndices.AddRange(ifaceTypeIndices);

            var byvalTypeIndex = namedToIndex[(spec.Namespace, spec.Name)];
            var parentTypeIndex = parentTypeIndexByTypeDef.GetValueOrDefault(typeDefIndex, MetadataConstants.InvalidIndex);
            var declaringTypeIndex = declaringTypeIndexByTypeDef.GetValueOrDefault(typeDefIndex, MetadataConstants.InvalidIndex);
            var typeToken = MetadataConstants.MakeToken(MetadataConstants.TypeDefTableId, typeDefIndex + 1);
            writerTypes.Add(new WriterType(
                typeDefIndex, spec.Namespace, spec.Name, byvalTypeIndex, parentTypeIndex, declaringTypeIndex,
                fieldStart, spec.Fields.Count, methodStart, spec.Methods.Count,
                propertyStart, spec.Properties.Count, eventStart, spec.Events.Count,
                nestedTypesStart, nestedChildren.Count, interfacesStart, ifaceTypeIndices.Count,
                typeToken, spec.Bitfield, GenericContainerIndex: spec.IsGeneric ? 0 : MetadataConstants.InvalidIndex));
            publicTypes.Add(new FixtureType(
                typeDefIndex, spec.Namespace, spec.Name, imageIndex, IsExternalStub: false,
                typeToken, fieldStart, spec.Fields.Count, methodStart, spec.Methods.Count, byvalTypeIndex));
        }

        // External stub types: zero fields/methods/properties/events/nested/interfaces, no parent,
        // own image appended after every declared image (see the remarks on TypeRefKind.External).
        var externalImageIndex = imageSpecs.Count;
        foreach (var (@namespace, name, typeDefIndex) in externalStubs)
        {
            var byvalTypeIndex = namedToIndex[(@namespace, name)];
            var typeToken = MetadataConstants.MakeToken(MetadataConstants.TypeDefTableId, typeDefIndex + 1);
            var fieldStart = writerFields.Count;
            var methodStart = writerMethods.Count;
            writerTypes.Add(new WriterType(
                typeDefIndex, @namespace, name, byvalTypeIndex, MetadataConstants.InvalidIndex, MetadataConstants.InvalidIndex,
                fieldStart, 0, methodStart, 0,
                writerProperties.Count, 0, writerEvents.Count, 0,
                writerNestedTypeIndices.Count, 0, writerInterfaceIndices.Count, 0,
                typeToken));
            publicTypes.Add(new FixtureType(
                typeDefIndex, @namespace, name, externalImageIndex, IsExternalStub: true,
                typeToken, fieldStart, 0, methodStart, 0, byvalTypeIndex));
        }

        // --- Images/assemblies: declared images first (1:1 with their assembly, doc 04 §6
        // IL2018), then one synthetic external image/assembly if any Ref/Extends went unresolved.
        var writerImages = new List<WriterImage>();
        var writerAssemblies = new List<WriterAssembly>();
        var publicImages = new List<FixtureImage>();

        // M3 slice A1(a): an image's typeCount must include its types' nested descendants too, not
        // just its top-level Types list — declared[] is contiguous per image (FlattenType visits an
        // image's whole type tree, depth-first, before the next image), so a per-image count over
        // `declared` is both correct and still gives a contiguous [typeStart, typeStart+typeCount)
        // range.
        var declaredCountByImageIndex = new int[imageSpecs.Count];
        foreach (var (image, _, _, _) in declared)
        {
            declaredCountByImageIndex[imageIndexBySpec[image]]++;
        }

        var cumulativeTypeStart = 0;
        for (var imageIndex = 0; imageIndex < imageSpecs.Count; imageIndex++)
        {
            var typeCount = declaredCountByImageIndex[imageIndex];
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
            registry.Count, genericContainerCount, typeIndexWidthOverride,
            writerProperties, writerEvents, writerNestedTypeIndices, writerInterfaceIndices,
            genericParameterNames, writerFieldDefaultValues, writerParameterDefaultValues, [.. defaultValueDataBlob]);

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
    int TypeDefIndex, string Namespace, string Name, int ByvalTypeIndex, int ParentTypeIndex, int DeclaringTypeIndex,
    int FieldStart, int FieldCount, int MethodStart, int MethodCount,
    int PropertyStart, int PropertyCount, int EventStart, int EventCount,
    int NestedTypesStart, int NestedTypeCount, int InterfacesStart, int InterfacesCount,
    uint Token, uint Bitfield = TypeSpec.DefaultBitfield, int GenericContainerIndex = -1);

/// <summary>M3 slice A1(a). <c>attrs</c> is always 0 — this DSL has no fluent surface for property
/// attribute bits (not needed to exercise the reader).</summary>
internal sealed record WriterProperty(string Name, int GetMethodIndex, int SetMethodIndex, uint Token);

internal sealed record WriterEvent(
    string Name, int TypeIndex, int AddMethodIndex, int RemoveMethodIndex, int RaiseMethodIndex, uint Token);

/// <summary>M3 slice A1(c). <c>DataIndex</c> is an offset into the fixture's own
/// <c>fieldAndParameterDefaultValueData</c> blob, assigned in first-use order.</summary>
internal sealed record WriterFieldDefaultValue(int FieldIndex, int TypeIndex, int DataIndex);

internal sealed record WriterParameterDefaultValue(int ParameterIndex, int TypeIndex, int DataIndex);

internal sealed record WriterMethod(
    int MethodIndex, string Name, int DeclaringTypeDefIndex, int ReturnTypeIndex,
    int ParameterStart, int ParameterCount, uint Token, bool IsStatic, int GenericContainerIndex = -1);

internal sealed record WriterField(
    int FieldIndex, string Name, int DeclaringTypeDefIndex, int TypeIndex, uint Token);

internal sealed record WriterParam(int ParamIndex, string Name, int TypeIndex, uint Token);

internal sealed record WriterImage(
    int ImageIndex, string Name, int AssemblyIndex, int TypeStart, int TypeCount, uint Token);

internal sealed record WriterAssembly(int AssemblyIndex, int ImageIndex, string Name, uint Token);
