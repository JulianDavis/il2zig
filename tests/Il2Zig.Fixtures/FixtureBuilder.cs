namespace Il2Zig.Fixtures;

/// <summary>
/// Entry point for the fixture forge's fluent DSL (doc 11 §2). Builds a v39
/// <c>global-metadata.dat</c> in memory; <see cref="Build"/> resolves every type reference,
/// writes the bytes, runs <see cref="FixtureVerifier"/> against them, and throws if the fixture it
/// just produced would fail any hard gate (doc 04 §6) — see the remarks on <see cref="Build"/>.
/// </summary>
public sealed class FixtureBuilder
{
    private readonly List<ImageSpec> _images = [];
    private readonly FieldOffsetMode _fieldOffsetMode;
    private readonly bool _exportRegistrationSymbols;
    private int _genericContainerCount;
    private int? _typeIndexWidthOverride;
    private IReadOnlyList<string>? _genericParameterNames;

    /// <param name="schema">
    /// Must be <c>"v39"</c> — the only version this task (T-1) targets (M0 is a narrow vertical
    /// slice; see doc 12's roadmap). The parameter exists so a second version can be added later
    /// without changing the public API shape, not because M0 supports choosing one.
    /// </param>
    /// <param name="fieldOffsetMode">
    /// Which of the two real-world <c>Il2CppMetadataRegistration.fieldOffsets</c> shapes T-2's PE
    /// writer should plant (doc 05 §6). Defaults to <see cref="FieldOffsetMode.Pointers"/> — the
    /// shape doc 05 §6's own pseudocode initialises its scan to — so every existing call site that
    /// predates this parameter keeps building the same fixture it always did.
    /// </param>
    /// <param name="exportRegistrationSymbols">
    /// M2 addition: plant <c>g_CodeRegistration</c>/<c>g_MetadataRegistration</c> in the export
    /// table (doc 05 §5.1's Strategy A) pointing at the same registration structs the data scan
    /// would otherwise have to find. Defaults to <see langword="false"/> so every fixture that
    /// predates this parameter keeps exercising Strategy B (the data scan), which is the strategy
    /// that matters on a real stripped retail build.
    /// </param>
    public FixtureBuilder(string schema, FieldOffsetMode fieldOffsetMode = FieldOffsetMode.Pointers, bool exportRegistrationSymbols = false)
    {
        if (schema != "v39")
        {
            throw new ArgumentException(
                $"""The fixture forge only supports schema "v39" in M0; got "{schema}".""",
                nameof(schema));
        }

        _fieldOffsetMode = fieldOffsetMode;
        _exportRegistrationSymbols = exportRegistrationSymbols;
    }

    /// <summary>Declares one image (assembly), e.g. <c>"Assembly-CSharp.dll"</c>.</summary>
    public FixtureBuilder Image(string name, Action<ImageBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new ImageSpec(name);
        configure(new ImageBuilder(spec));
        _images.Add(spec);
        return this;
    }

    /// <summary>
    /// ADR-0008 test lever: sets the <c>genericContainers</c> header section's element count. This
    /// DSL has no fluent surface for declaring real generic type/method parameters, so it defaults
    /// to 0 (<c>GenericContainerIndex</c> width 1, since <c>GetIndexSize(0) == 1</c>) — set this to
    /// drive a fixture's <c>GenericContainerIndex</c> width to a specific boundary
    /// (255/256/65535/65536) for ADR-0008's compact-index width tests. <see cref="MetadataWriter"/>
    /// still writes <paramref name="count"/> real, self-consistent
    /// <c>Il2CppGenericContainer</c> records (doc 11 §2: a fixture is ground truth, so the header's
    /// size/count/stride must actually agree, not just claim a count with no bytes behind it) —
    /// this lever controls only how many, not their content, which every record shares (a trivial,
    /// zero-type-argument, unowned container).
    /// </summary>
    public FixtureBuilder WithGenericContainerCount(int count)
    {
        _genericContainerCount = count;
        return this;
    }

    /// <summary>
    /// ADR-0008 test lever: forces the metadata side's resolved <c>TypeIndex</c> width to
    /// <paramref name="width"/> regardless of what the type-reference registry's own count would
    /// otherwise imply — used only to build a fixture where the metadata's own
    /// <c>infer_from</c>-solved width deliberately disagrees with
    /// <c>GetIndexSize(Il2CppMetadataRegistration.typesCount)</c> on the binary side (T-2's PE
    /// writer always plants the registry's real count there, unaffected by this override), i.e. a
    /// fixture that exercises ADR-0008's stage-3 <c>IL2151</c> check.
    /// </summary>
    public FixtureBuilder WithTypeIndexWidthOverride(int width)
    {
        _typeIndexWidthOverride = width;
        return this;
    }

    /// <summary>
    /// M3 slice A1(b) test lever: makes the LAST <c>genericContainers</c> record (count driven by
    /// <see cref="WithGenericContainerCount"/>, which must include it) a real, non-trivial container
    /// with <paramref name="names"/> as its <c>genericParameters</c> row range — unlike every other
    /// container this DSL writes (always <c>type_argc = 0</c>), so the reader's genericParameters
    /// binding/cross-sum has something real to exercise. Deliberately not wired to any declared
    /// type's own <c>genericContainerIndex</c> — this slice only needs the two tables bound and
    /// cross-summed correctly, not full generic-type support (that's a later track).
    /// </summary>
    public FixtureBuilder WithGenericParameters(params string[] names)
    {
        _genericParameterNames = names;
        return this;
    }

    /// <summary>
    /// Resolves every <see cref="TypeRef"/> reachable from the declared images, lays out and
    /// writes <c>global-metadata.dat</c>, and verifies the result before returning it.
    /// </summary>
    /// <exception cref="FixtureForgeException">
    /// The written bytes failed one or more of <see cref="FixtureVerifier"/>'s checks — i.e. this
    /// builder itself has a bug, since it should be structurally impossible for the fluent DSL to
    /// describe an invalid fixture. Doc 11 §2 requires <c>Build()</c>/<c>WriteTo</c> to "fail
    /// loudly" rather than hand back bytes nobody has confirmed are valid.
    /// </exception>
    public Fixture Build()
    {
        // AsGenericType/AsGenericMethod need container index 0 to actually exist in the
        // genericContainers table for their genericContainerIndex to point at something real.
        var needsContainer = _images.Any(img => img.Types.Any(HasAnyGeneric));
        var genericContainerCount = needsContainer ? Math.Max(_genericContainerCount, 1) : _genericContainerCount;

        var fixture = FixtureResolver.Resolve(
            "v39", _images, _fieldOffsetMode, _exportRegistrationSymbols, genericContainerCount, _typeIndexWidthOverride,
            _genericParameterNames);
        var diagnostics = FixtureVerifier.Verify(fixture.GlobalMetadataBytes.AsSpan());
        if (diagnostics.HasErrors)
        {
            throw new FixtureForgeException(diagnostics);
        }

        return fixture;
    }

    private static bool HasAnyGeneric(TypeSpec type) =>
        type.IsGeneric || type.Methods.Any(m => m.IsGeneric) || type.NestedTypes.Any(HasAnyGeneric);
}

/// <summary>Declares the types inside one <see cref="FixtureBuilder.Image"/>.</summary>
public sealed class ImageBuilder
{
    private readonly ImageSpec _spec;

    internal ImageBuilder(ImageSpec spec) => _spec = spec;

    /// <summary>Declares one type by namespace + name.</summary>
    public ImageBuilder Type(string @namespace, string name, Action<TypeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(@namespace);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new TypeSpec(@namespace, name);
        configure(new TypeBuilder(spec));
        _spec.Types.Add(spec);
        return this;
    }
}

/// <summary>Declares one type's base type, fields and methods.</summary>
public sealed class TypeBuilder
{
    private readonly TypeSpec _spec;

    internal TypeBuilder(TypeSpec spec) => _spec = spec;

    /// <summary>
    /// Sets the base type. If <paramref name="namespace"/>/<paramref name="name"/> names a type
    /// declared elsewhere in the same <see cref="FixtureBuilder"/>, the reference resolves to it;
    /// otherwise it becomes an external reference (see <see cref="TypeRefEntry"/>). Not calling
    /// this leaves the type with no base type (<c>parentIndex == -1</c>), which is a valid — if
    /// unrealistic — fixture, not an error.
    /// </summary>
    public TypeBuilder Extends(string @namespace, string name)
    {
        _spec.Parent = new NamedTypeRef(@namespace, name);
        return this;
    }

    /// <summary>
    /// M3 slice A2 test lever: makes this type a value type the way IL2CPP marks one — libil2cpp's
    /// <c>kBitIsValueType</c> (bit 0 of <c>Il2CppTypeDefinition.bitfield</c>) — with
    /// <c>System.ValueType</c> as its base.
    /// </summary>
    public TypeBuilder AsStruct()
    {
        _spec.Parent = new NamedTypeRef("System", "ValueType");
        _spec.Bitfield |= 0x1;
        return this;
    }

    /// <summary>
    /// M3 slice A2 test lever: makes this type an enum the way IL2CPP encodes one —
    /// <c>kBitIsValueType</c> and <c>kBitIsEnum</c> (bits 0 and 1 of the bitfield) set, and
    /// <c>parentIndex</c> naming the <b>underlying</b> type, not <c>System.Enum</c> (libil2cpp's
    /// GlobalMetadata.cpp reads it as the element class and substitutes <c>enum_class</c> as the
    /// runtime parent). Declare the <c>value__</c> field yourself, as a real enum has one.
    /// </summary>
    public TypeBuilder AsEnum(Prim underlying)
    {
        _spec.Parent = new PrimitiveTypeRef(underlying);
        _spec.Bitfield |= 0x3;
        return this;
    }

    /// <summary>I-5 test lever (doc 06 §5): marks this type as a generic type definition — see
    /// <see cref="MethodBuilder.AsGenericMethod"/>'s remarks (same mechanism, same shared
    /// container).</summary>
    public TypeBuilder AsGenericType()
    {
        _spec.IsGeneric = true;
        return this;
    }

    /// <summary>Declares an instance field. <paramref name="offset"/> is binary-side data (doc 03
    /// §3.3 <c>GetFieldOffset</c>) — never written into <c>global-metadata.dat</c>, only carried
    /// in the returned <see cref="Fixture"/> for T-2's benefit.</summary>
    public TypeBuilder Field(string name, TypeRef type, int offset)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        _spec.Fields.Add(new FieldSpec(name, type, offset, IsStatic: false));
        return this;
    }

    /// <summary>
    /// Declares a static field (M2 addition, doc 05 §5.4 check 5 fixture coverage). Plants
    /// <c>FieldAttributes.Static</c> on this field's own, non-deduplicated <c>Il2CppType</c> entry
    /// (see <see cref="TypeRefEntry"/>'s remarks on <c>FieldAttrs</c>) so a consumer that decodes
    /// field attributes sees it as static — and, per real IL2CPP, has no per-instance storage
    /// offset. <paramref name="offset"/> is still written into the fixture's binary-side
    /// <c>fieldOffsets</c> array (T-2 always plants one entry per field, matching real IL2CPP's
    /// array shape), but nothing in this project's checks should ever read it as an instance offset
    /// — the value is deliberately unrealistic (a static's real storage lives in a per-type/per-
    /// image statics blob this forge doesn't model) to make sure a consumer that wrongly reads it
    /// anyway triggers a visible failure rather than an accidental pass.
    /// </summary>
    public TypeBuilder StaticField(string name, TypeRef type, int offset)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        _spec.Fields.Add(new FieldSpec(name, type, offset, IsStatic: true));
        return this;
    }

    /// <summary>
    /// M3 slice A1(c) test lever: an ordinary instance field that ALSO gets a
    /// <c>fieldDefaultValues</c> row, with <paramref name="defaultValueBytes"/> appended verbatim to
    /// the fixture's <c>fieldAndParameterDefaultValueData</c> blob — enough to exercise the new
    /// table's binding/cross-sum/bound checks on real, non-empty data. This slice does not decode
    /// the bytes (that's item 8), so any byte content is accepted; a caller wanting a realistic
    /// compressed-int-encoded constant should encode it the way libil2cpp's <c>BlobReader</c> does.
    /// </summary>
    public TypeBuilder ConstField(string name, TypeRef type, byte[] defaultValueBytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(defaultValueBytes);
        _spec.Fields.Add(new FieldSpec(name, type, Offset: 0, IsStatic: true, DefaultValueBytes: defaultValueBytes));
        return this;
    }

    /// <summary>Declares an instance method. <paramref name="rva"/> is binary-side data (doc
    /// 04 §4's v24.2 note — method code is found via <c>codeGenModules</c>, not stored in
    /// <c>global-metadata.dat</c>) — carried in the returned <see cref="Fixture"/> only.</summary>
    public TypeBuilder Method(string name, TypeRef returnType, int rva, Action<MethodBuilder>? configure = null)
        => AddMethod(name, returnType, rva, isStatic: false, configure);

    /// <summary>Declares a static method. See <see cref="Method"/> for what <paramref name="rva"/> means.</summary>
    public TypeBuilder StaticMethod(string name, TypeRef returnType, int rva, Action<MethodBuilder>? configure = null)
        => AddMethod(name, returnType, rva, isStatic: true, configure);

    private TypeBuilder AddMethod(string name, TypeRef returnType, int rva, bool isStatic, Action<MethodBuilder>? configure)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(returnType);
        var spec = new MethodSpec(name, returnType, rva, isStatic);
        configure?.Invoke(new MethodBuilder(spec));
        _spec.Methods.Add(spec);
        return this;
    }

    /// <summary>
    /// M3 slice A1(a). Declares a property (an <c>Il2CppPropertyDefinition</c> row). One of
    /// <paramref name="getMethodName"/>/<paramref name="setMethodName"/> may be <see langword="null"/>
    /// (a property with only a getter or only a setter), but at least one must name a method already
    /// declared on this same type via <see cref="Method"/>/<see cref="StaticMethod"/> — resolved to
    /// that method's <c>MethodIndex</c> once every method on the type has been laid out.
    /// </summary>
    public TypeBuilder Property(string name, string? getMethodName = null, string? setMethodName = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (getMethodName is null && setMethodName is null)
        {
            throw new ArgumentException("A property needs at least one of getMethodName/setMethodName.", nameof(getMethodName));
        }

        _spec.Properties.Add(new PropertySpec(name, getMethodName, setMethodName));
        return this;
    }

    /// <summary>
    /// M3 slice A1(a). Declares an event (an <c>Il2CppEventDefinition</c> row). All three accessor
    /// names must name methods already declared on this same type.
    /// </summary>
    public TypeBuilder Event(string name, TypeRef type, string addMethodName, string removeMethodName, string raiseMethodName)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(addMethodName);
        ArgumentNullException.ThrowIfNull(removeMethodName);
        ArgumentNullException.ThrowIfNull(raiseMethodName);
        _spec.Events.Add(new EventSpec(name, type, addMethodName, removeMethodName, raiseMethodName));
        return this;
    }

    /// <summary>
    /// M3 slice A1(a). Declares a nested type: a whole new type, resolved and laid out exactly like
    /// a top-level <see cref="ImageBuilder.Type"/>, except its <c>declaringTypeIndex</c> is set to
    /// this type's own <c>TypeIndex</c> and its <c>TypeDefinitionIndex</c> is appended to this
    /// type's <c>nestedTypes</c> row range. Nesting can be arbitrarily deep.
    /// </summary>
    public TypeBuilder NestedType(string @namespace, string name, Action<TypeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(@namespace);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new TypeSpec(@namespace, name);
        configure(new TypeBuilder(spec));
        _spec.NestedTypes.Add(spec);
        return this;
    }

    /// <summary>M3 slice A1(a). Declares one implemented interface. Resolves like
    /// <see cref="Extends"/> (declared-or-external), appended to this type's <c>interfaces</c> row
    /// range in call order.</summary>
    public TypeBuilder Implements(string @namespace, string name)
    {
        ArgumentNullException.ThrowIfNull(@namespace);
        ArgumentNullException.ThrowIfNull(name);
        _spec.Interfaces.Add(new NamedTypeRef(@namespace, name));
        return this;
    }
}

/// <summary>Declares one method's parameters, in order.</summary>
public sealed class MethodBuilder
{
    private readonly MethodSpec _spec;

    internal MethodBuilder(MethodSpec spec) => _spec = spec;

    public MethodBuilder Param(string name, TypeRef type)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        _spec.Params.Add(new ParamSpec(name, type));
        return this;
    }

    /// <summary>M3 slice A1(c) test lever: a parameter with a <c>parameterDefaultValues</c> row —
    /// see <see cref="TypeBuilder.ConstField"/>'s remarks (same blob, same "raw bytes only" scope).</summary>
    public MethodBuilder ParamWithDefault(string name, TypeRef type, byte[] defaultValueBytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(defaultValueBytes);
        _spec.Params.Add(new ParamSpec(name, type, defaultValueBytes));
        return this;
    }

    /// <summary>
    /// I-5 test lever (doc 06 §5): marks this method as a generic method definition —
    /// <c>Il2CppMethodDefinition.genericContainerIndex</c> gets a real, valid index instead of
    /// <c>MetadataConstants.InvalidIndex</c> — without needing the full generic-parameter DSL
    /// (<see cref="FixtureBuilder.WithGenericParameters"/> is for the unrelated ADR-0008 binding
    /// slice). All generic methods/types in one fixture share container index 0; nothing this
    /// forge checks needs distinct containers, only "has one, or doesn't."
    /// <see cref="FixtureBuilder.Build"/> auto-raises <c>WithGenericContainerCount</c> to at least 1
    /// when any type or method in the fixture calls this or <see cref="TypeBuilder.AsGenericType"/>.
    /// </summary>
    public MethodBuilder AsGenericMethod()
    {
        _spec.IsGeneric = true;
        return this;
    }
}

// --- Collection-time specs -------------------------------------------------------------------
// Plain mutable records of what the fluent DSL declared, before FixtureResolver turns them into a
// laid-out Fixture. Internal: callers only ever see FixtureBuilder/ImageBuilder/TypeBuilder/
// MethodBuilder and the resolved Fixture/FixtureImage/FixtureType/... surface.

internal sealed class ImageSpec(string name)
{
    public string Name { get; } = name;
    public List<TypeSpec> Types { get; } = [];
}

internal sealed class TypeSpec(string @namespace, string name)
{
    /// <summary>The most common real-world <c>Il2CppTypeDefinition.bitfield</c> (see
    /// <c>Il2CppTypeDefinitionRecord</c>'s remarks): a reference type, default packing.</summary>
    public const uint DefaultBitfield = 0x00000C00;

    public string Namespace { get; } = @namespace;
    public string Name { get; } = name;
    public TypeRef? Parent { get; set; }
    public uint Bitfield { get; set; } = DefaultBitfield;
    public bool IsGeneric { get; set; }
    public List<FieldSpec> Fields { get; } = [];
    public List<MethodSpec> Methods { get; } = [];

    // M3 slice A1(a).
    public List<PropertySpec> Properties { get; } = [];
    public List<EventSpec> Events { get; } = [];
    public List<TypeSpec> NestedTypes { get; } = [];
    public List<NamedTypeRef> Interfaces { get; } = [];
}

internal sealed record PropertySpec(string Name, string? GetMethodName, string? SetMethodName);

internal sealed record EventSpec(string Name, TypeRef Type, string AddMethodName, string RemoveMethodName, string RaiseMethodName);

internal sealed record FieldSpec(string Name, TypeRef Type, int Offset, bool IsStatic = false, byte[]? DefaultValueBytes = null);

internal sealed class MethodSpec(string name, TypeRef returnType, int rva, bool isStatic)
{
    public string Name { get; } = name;
    public TypeRef ReturnType { get; } = returnType;
    public int Rva { get; } = rva;
    public bool IsStatic { get; } = isStatic;
    public bool IsGeneric { get; set; }
    public List<ParamSpec> Params { get; } = [];
}

internal sealed record ParamSpec(string Name, TypeRef Type, byte[]? DefaultValueBytes = null);

/// <summary>Thrown by <see cref="FixtureBuilder.Build"/> when the fixture it just produced fails
/// <see cref="FixtureVerifier"/> — see the remarks there.</summary>
public sealed class FixtureForgeException : Exception
{
    internal FixtureForgeException(Il2Zig.Core.Diagnostics.DiagnosticBag diagnostics)
        : base(FormatMessage(diagnostics)) => Diagnostics = diagnostics;

    public Il2Zig.Core.Diagnostics.DiagnosticBag Diagnostics { get; }

    private static string FormatMessage(Il2Zig.Core.Diagnostics.DiagnosticBag diagnostics)
    {
        var lines = diagnostics
            .Where(d => d.Severity == Il2Zig.Core.Diagnostics.Severity.Error)
            .Select(d => d.ToString());
        return "FixtureBuilder produced an invalid fixture:\n" + string.Join('\n', lines);
    }
}
