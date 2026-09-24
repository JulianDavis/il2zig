using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Schema;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// Doc 04 §6's hard gates: run after binding, every failure is <see cref="Severity.Error"/> (doc
/// 03 §4.3 — sanity checks are hard gates, not warnings). Every check here has a fixture that
/// trips it and one that passes (M-5's acceptance criterion) — see
/// <c>tests/Il2Zig.Tests.Unit/SanityCheckTests.cs</c>.
/// </summary>
public static class SanityChecks
{
    /// <summary><c>IL2003</c>: no two non-empty sections overlap.</summary>
    public static void CheckSectionsDoNotOverlap(DiagnosticBag bag, IReadOnlyList<HeaderEntry> entries)
    {
        var nonEmpty = entries.Where(e => e.Size > 0).OrderBy(e => e.Offset).ToArray();
        for (var i = 1; i < nonEmpty.Length; i++)
        {
            if (nonEmpty[i].Offset < nonEmpty[i - 1].Offset + nonEmpty[i - 1].Size)
            {
                bag.Add(Severity.Error, DiagnosticCodes.SectionsOverlap,
                    $"sections '{nonEmpty[i - 1].Name}' and '{nonEmpty[i].Name}' overlap",
                    context: $"{nonEmpty[i - 1].Name}=[{nonEmpty[i - 1].Offset},{nonEmpty[i - 1].Offset + nonEmpty[i - 1].Size}) "
                        + $"{nonEmpty[i].Name}=[{nonEmpty[i].Offset},{nonEmpty[i].Offset + nonEmpty[i].Size})",
                    suggestion: "the schema's [header] field order probably doesn't match this file — check against ADR-0007.");
            }
        }
    }

    /// <summary>
    /// <c>IL2010</c> ("the single highest-value check in the entire reader", doc 04 §3 step 6) and
    /// <c>IL2011</c> (ADR-0007's <c>count</c> cross-check, only for
    /// <see cref="HeaderEntryShape.OffsetSizeCount"/> schemas). Returns the table's record count,
    /// or <c>null</c> if the stride check failed and the caller must not read any records.
    /// </summary>
    public static int? CheckTableStride(DiagnosticBag bag, HeaderEntry entry, int structSize, HeaderEntryShape shape)
    {
        if (structSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(structSize), structSize, "struct size must be positive.");
        }

        if (entry.Size % structSize != 0)
        {
            bag.Add(Severity.Error, DiagnosticCodes.TableSizeNotMultipleOfStructSize,
                $"table '{entry.Name}' size {entry.Size} is not a multiple of struct size {structSize}",
                suggestion: "wrong metadata version? re-check --force-version and the schema's struct definitions.");
            return null;
        }

        var computedCount = entry.Size / structSize;

        if (shape == HeaderEntryShape.OffsetSizeCount && entry.Count != computedCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.TableCountMismatch,
                $"table '{entry.Name}': size/structSize = {computedCount}, but the file's own header count is {entry.Count}",
                context: $"size={entry.Size} structSize={structSize}",
                suggestion: "the schema's struct size for this table is wrong by a factor that happens to divide evenly — "
                    + "re-derive it against the vendor header (ADR-0007).");
        }

        return computedCount;
    }

    /// <summary><c>IL2012</c>: Σ <c>typeDef.method_count</c> == <c>methods.Count</c>.</summary>
    public static void CheckMethodCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int methodsCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.MethodCount;
        }

        if (sum != methodsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.MethodCountCrossSumMismatch,
                $"Σ typeDefinitions[*].method_count ({sum}) != methods.Count ({methodsCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppTypeDefinition's field layout.");
        }
    }

    /// <summary><c>IL2013</c>: Σ <c>typeDef.field_count</c> == <c>fields.Count</c>.</summary>
    public static void CheckFieldCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int fieldsCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.FieldCount;
        }

        if (sum != fieldsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.FieldCountCrossSumMismatch,
                $"Σ typeDefinitions[*].field_count ({sum}) != fields.Count ({fieldsCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppTypeDefinition's field layout.");
        }
    }

    /// <summary><c>IL2014</c>: Σ <c>method.parameterCount</c> == <c>parameters.Count</c>.</summary>
    public static void CheckParameterCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppMethodDefinition> methods, int parametersCount)
    {
        long sum = 0;
        foreach (var m in methods)
        {
            sum += m.ParameterCount;
        }

        if (sum != parametersCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.ParameterCountCrossSumMismatch,
                $"Σ methods[*].parameterCount ({sum}) != parameters.Count ({parametersCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppMethodDefinition's field layout.");
        }
    }

    /// <summary><c>IL2015</c>: Σ <c>image.typeCount</c> == <c>typeDefinitions.Count</c>.</summary>
    public static void CheckTypeCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppImageDefinition> images, int typeDefinitionsCount)
    {
        long sum = 0;
        foreach (var img in images)
        {
            sum += img.TypeCount;
        }

        if (sum != typeDefinitionsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.TypeCountCrossSumMismatch,
                $"Σ images[*].typeCount ({sum}) != typeDefinitions.Count ({typeDefinitionsCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppImageDefinition's field layout.");
        }
    }

    /// <summary><c>IL2016</c>: every <c>StringIndex &lt; stringBlob.Length</c>. Reports at most
    /// once per throttle window per table to avoid flooding on a badly-misread file — see the
    /// remarks on the throttle constant.</summary>
    public static void CheckStringIndex(DiagnosticBag bag, string table, int recordIndex, string field, int value, int stringBlobLength)
    {
        if (value < 0 || value >= stringBlobLength)
        {
            bag.Add(Severity.Error, DiagnosticCodes.StringIndexOutOfRange,
                $"{table}[{recordIndex}].{field} = {value} is out of range for the string blob (length {stringBlobLength})",
                suggestion: "the schema's field layout is probably wrong for this table — check offsets against ADR-0007/the vendor header.");
        }
    }

    /// <summary>
    /// <c>IL2017</c>: every <c>TypeIndex &lt; types.Count</c> or <c>== -1</c>. M1 (metadata-only)
    /// has no binary-side <c>Il2CppMetadataRegistration.types</c> array to bound-check against
    /// (doc 04 §4: the <c>types</c> array lives entirely on the binary side) — this asserts only
    /// the weaker "sentinel or non-negative" property, the same limitation
    /// <c>Il2Zig.Fixtures.FixtureVerifier</c> documents for the same reason. The full bounds check
    /// is a binary-analysis milestone's job (doc 05).
    /// </summary>
    public static void CheckTypeIndexSentinelOrNonNegative(DiagnosticBag bag, string table, int recordIndex, string field, int value)
    {
        if (value < -1)
        {
            bag.Add(Severity.Error, DiagnosticCodes.TypeIndexOutOfRange,
                $"{table}[{recordIndex}].{field} = {value} is neither -1 (no value) nor a non-negative index",
                suggestion: "a TypeIndex must be -1 or >= 0 — this file or schema is corrupt.");
        }
    }

    /// <summary><c>IL2018</c>: <c>images.Count == assemblies.Count</c> (v24+).</summary>
    public static void CheckImageAssemblyCount(DiagnosticBag bag, int imagesCount, int assembliesCount)
    {
        if (imagesCount != assembliesCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.ImageAssemblyCountMismatch,
                $"images.Count ({imagesCount}) != assemblies.Count ({assembliesCount})",
                suggestion: "every IL2CPP image is exactly one assembly's one module (v24+) — a mismatch means a wrong schema or a truncated file.");
        }
    }

    /// <summary><c>IL2019</c>: every token's rid must be &gt;= 1.</summary>
    public static void CheckToken(DiagnosticBag bag, string table, int recordIndex, uint token)
    {
        var rid = token & 0x00FF_FFFFu;
        if (rid < 1)
        {
            bag.Add(Severity.Error, DiagnosticCodes.TokenRidInvalid,
                $"{table}[{recordIndex}].token = 0x{token:X8} has rid {rid} < 1",
                suggestion: "a token's rid is 1-based; rid 0 with a real table id is corrupt data or a misread field offset.");
        }
    }

    // --- M3 slice A1(a): nestedTypes, interfaces, properties, events. ---

    /// <summary><c>IL2021</c>: Σ <c>typeDef.property_count</c> == <c>properties.Count</c>.</summary>
    public static void CheckPropertyCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int propertiesCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.PropertyCount;
        }

        if (sum != propertiesCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.PropertyCountCrossSumMismatch,
                $"Σ typeDefinitions[*].property_count ({sum}) != properties.Count ({propertiesCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppPropertyDefinition's field layout.");
        }
    }

    /// <summary><c>IL2022</c>: Σ <c>typeDef.event_count</c> == <c>events.Count</c>.</summary>
    public static void CheckEventCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int eventsCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.EventCount;
        }

        if (sum != eventsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.EventCountCrossSumMismatch,
                $"Σ typeDefinitions[*].event_count ({sum}) != events.Count ({eventsCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppEventDefinition's field layout.");
        }
    }

    /// <summary><c>IL2023</c>: Σ <c>typeDef.nested_type_count</c> == <c>nestedTypes.Count</c>.</summary>
    public static void CheckNestedTypeCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int nestedTypesCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.NestedTypeCount;
        }

        if (sum != nestedTypesCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.NestedTypeCountCrossSumMismatch,
                $"Σ typeDefinitions[*].nested_type_count ({sum}) != nestedTypes.Count ({nestedTypesCount})",
                suggestion: "a wrong schema almost always fails this; re-check the nestedTypes array's element width — it is always a fixed i32, never ADR-0008 compact.");
        }
    }

    /// <summary><c>IL2024</c>: Σ <c>typeDef.interfaces_count</c> == <c>interfaces.Count</c>.</summary>
    public static void CheckInterfacesCountCrossSum(DiagnosticBag bag, ImmutableArray<Il2CppTypeDefinition> types, int interfacesCount)
    {
        long sum = 0;
        foreach (var t in types)
        {
            sum += t.InterfacesCount;
        }

        if (sum != interfacesCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.InterfacesCountCrossSumMismatch,
                $"Σ typeDefinitions[*].interfaces_count ({sum}) != interfaces.Count ({interfacesCount})",
                suggestion: "a wrong schema almost always fails this; re-check the interfaces array's compact TypeIndex width.");
        }
    }

    /// <summary>
    /// <c>IL2025</c>: a <c>MethodIndex</c> field (property get/set, event add/remove/raise) is
    /// <c>-1</c> (no accessor) or a valid index into its DECLARING TYPE's own method range —
    /// <paramref name="declaringTypeMethodCount"/>, never the global <c>methods</c> table's count.
    /// Confirmed against <c>GlobalMetadata.cpp</c>'s <c>GetPropertyInfo</c>/<c>GetEventInfo</c>,
    /// both of which resolve these fields as <c>klass-&gt;methods[propertyDefinition-&gt;get]</c> —
    /// a per-class array indexed from 0, not <c>methods[...]</c>. Bounding against the global
    /// method count instead would accept almost any small mis-laid value (as long as it happened to
    /// be < SOME type's method count somewhere in the file), so it must be checked per declaring
    /// type — see <see cref="Metadata.MetadataReader"/>'s <c>ValidateNewTables</c>, which is what
    /// actually resolves "declaring type" per property/event before calling this.
    /// </summary>
    public static void CheckMethodIndexSentinelOrBound(DiagnosticBag bag, string table, int recordIndex, string field, int value, int declaringTypeMethodCount)
    {
        if (value != -1 && (value < 0 || value >= declaringTypeMethodCount))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MethodIndexOutOfRange,
                $"{table}[{recordIndex}].{field} = {value} is neither -1 (no accessor) nor a valid index "
                    + $"relative to its declaring type's own methodStart (that type's MethodCount={declaringTypeMethodCount})",
                suggestion: "get/set/add/remove/raise are relative to the declaring type's methodStart (klass->methods[...] in "
                    + "GlobalMetadata.cpp), not an absolute index into the methods table — check propertyStart/eventStart pairing.");
        }
    }

    /// <summary><c>IL2026</c>: a <c>nestedTypes[*].value</c> entry is a valid, non-negative index
    /// into <c>typeDefinitions</c> — unlike a <c>TypeIndex</c>, there is no -1 sentinel here; every
    /// slot in the array names a real nested type.</summary>
    public static void CheckNestedTypeIndexBound(DiagnosticBag bag, int recordIndex, int value, int typeDefinitionsCount)
    {
        if (value < 0 || value >= typeDefinitionsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.NestedTypeIndexOutOfRange,
                $"nestedTypes[{recordIndex}].value = {value} is out of range for typeDefinitions (Count={typeDefinitionsCount})",
                suggestion: "nestedTypes has no -1 sentinel (doc 04 §6) — a negative or out-of-range entry means the schema's field width for this array is wrong.");
        }
    }

    // --- M3 slice A1(b): genericContainers, genericParameters. ---

    /// <summary><c>IL2027</c>: Σ <c>genericContainers[*].type_argc</c> == <c>genericParameters.Count</c>
    /// — every container's own parameters occupy a contiguous run starting at its own
    /// <c>genericParameterStart</c>, so their total must equal the table's count.</summary>
    public static void CheckGenericParameterCountCrossSum(
        DiagnosticBag bag, ImmutableArray<Il2CppGenericContainer> genericContainers, int genericParametersCount)
    {
        long sum = 0;
        foreach (var c in genericContainers)
        {
            sum += c.TypeArgc;
        }

        if (sum != genericParametersCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.GenericParameterCountCrossSumMismatch,
                $"Σ genericContainers[*].type_argc ({sum}) != genericParameters.Count ({genericParametersCount})",
                suggestion: "a wrong schema almost always fails this; re-check Il2CppGenericContainer's field layout (it is NEVER ADR-0008 compact).");
        }
    }

    /// <summary><c>IL2031</c>: a <c>genericParameters[*].ownerIndex</c> is a valid index into
    /// <c>genericContainers</c> — no -1 sentinel (every generic parameter has an owner).</summary>
    public static void CheckGenericParameterOwnerIndexBound(DiagnosticBag bag, int recordIndex, int value, int genericContainersCount)
    {
        if (value < 0 || value >= genericContainersCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.GenericParameterOwnerIndexOutOfRange,
                $"genericParameters[{recordIndex}].ownerIndex = {value} is out of range for genericContainers (Count={genericContainersCount})",
                suggestion: "every generic parameter belongs to a container — a negative or out-of-range owner means the schema's compact GenericContainerIndex width is wrong.");
        }
    }

    // --- M3 slice A1(c): fieldDefaultValues, parameterDefaultValues, and the raw blob. ---

    /// <summary><c>IL2028</c>: a <c>fieldDefaultValues[*].fieldIndex</c> is a valid index into
    /// <c>fields</c> — no -1 sentinel (every row exists because that field has a default value).</summary>
    public static void CheckFieldDefaultValueFieldIndexBound(DiagnosticBag bag, int recordIndex, int value, int fieldsCount)
    {
        if (value < 0 || value >= fieldsCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.FieldDefaultValueFieldIndexOutOfRange,
                $"fieldDefaultValues[{recordIndex}].fieldIndex = {value} is out of range for fields (Count={fieldsCount})",
                suggestion: "fieldIndex is never -1 — a negative or out-of-range value means the schema's field layout for this table is wrong.");
        }
    }

    /// <summary><c>IL2029</c>: a <c>parameterDefaultValues[*].parameterIndex</c> is a valid index
    /// into <c>parameters</c> — no -1 sentinel, same reasoning as <see cref="CheckFieldDefaultValueFieldIndexBound"/>.</summary>
    public static void CheckParameterDefaultValueParameterIndexBound(DiagnosticBag bag, int recordIndex, int value, int parametersCount)
    {
        if (value < 0 || value >= parametersCount)
        {
            bag.Add(Severity.Error, DiagnosticCodes.ParameterDefaultValueParameterIndexOutOfRange,
                $"parameterDefaultValues[{recordIndex}].parameterIndex = {value} is out of range for parameters (Count={parametersCount})",
                suggestion: "parameterIndex is never -1 — a negative or out-of-range value means the schema's compact ParameterIndex width is wrong.");
        }
    }

    /// <summary><c>IL2030</c>: a <c>*DefaultValues[*].dataIndex</c> is <c>-1</c>
    /// (<c>kDefaultValueIndexNull</c> — "no default value data", a real, legitimate value, unlike
    /// <c>nestedTypes</c>' array which has no sentinel at all) or a valid offset into the raw
    /// <c>fieldAndParameterDefaultValueData</c> blob.</summary>
    public static void CheckDefaultValueDataIndexBound(DiagnosticBag bag, string table, int recordIndex, int value, int blobLength)
    {
        if (value != -1 && (value < 0 || value >= blobLength))
        {
            bag.Add(Severity.Error, DiagnosticCodes.DefaultValueDataIndexOutOfRange,
                $"{table}[{recordIndex}].dataIndex = {value} is neither -1 (kDefaultValueIndexNull) nor a valid offset "
                    + $"into fieldAndParameterDefaultValueData (length={blobLength})",
                suggestion: "the schema's field layout for this table is probably wrong — check offsets against MetadataDeserialization.cpp.");
        }
    }
}
