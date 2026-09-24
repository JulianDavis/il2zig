using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;
using Il2Zig.Core.Resolve;
using Il2Zig.Core.Schema;

namespace Il2Zig.Tests.Unit;

/// <summary>
/// M-7's real-game acceptance checks (task brief): decode every entry of
/// <c>metadataRegistration.types[]</c> on Ethyrial's real binary with zero failures, report counts
/// per type enum, bound-check every CLASS/VALUETYPE klassIndex, and confirm the strong
/// self-validating oracle: every typeDefinition's own <c>byvalTypeIndex</c> decodes back to that
/// typedef's own index. Also covers the coordinator's follow-up: the nested-type back-reference
/// check (a nestedTypes entry's <c>declaringTypeIndex</c> — a TypeIndex, unresolvable without the
/// binary — must decode back to the parent).
/// </summary>
public class RealGameTypeDecoderTests
{
    private static readonly string RealBinaryPath = TestPaths.RealEthyrialMetadataPath.Replace(
        @"Ethyrial_Data\il2cpp_data\Metadata\global-metadata.dat", "GameAssembly.dll");

    private static bool RealGameAvailable => File.Exists(RealBinaryPath) && File.Exists(TestPaths.RealEthyrialMetadataPath);

    private static void SkipIfRealGameMissing() =>
        Skip.IfNot(RealGameAvailable, $"'{RealBinaryPath}' / '{TestPaths.RealEthyrialMetadataPath}' not found — Ethyrial: Echoes of Yore is not installed on this machine.");

    private static (MetadataFile Metadata, PeImage Image, ResolvedImage Resolved) LoadReal()
    {
        var schemas = SchemaSet.LoadDirectory(TestPaths.SchemasDirectory).Unwrap();
        var metadata = MetadataReader.Read(File.ReadAllBytes(TestPaths.RealEthyrialMetadataPath), schemas).Unwrap();
        var image = PeImage.Load(RealBinaryPath).Unwrap();
        var resolved = ImageResolver.Resolve(metadata, image).Unwrap();
        return (metadata, image, resolved);
    }

    [SkippableFact]
    public void DecodeAll_RealEthyrialTypes_ZeroFailures_AndCountMatchesRedux()
    {
        SkipIfRealGameMissing();
        var (_, image, resolved) = LoadReal();
        try
        {
            Assert.Equal(72_983, resolved.TypesCount);

            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);

            Assert.Empty(result.Failures);
            Assert.Equal(resolved.TypesCount, result.Types.Length);

            var byKind = result.Types.GroupBy(t => t.Kind).ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine("Il2CppType counts per kind:");
            foreach (var (kind, count) in byKind.OrderByDescending(kv => kv.Value))
            {
                Console.WriteLine($"  {kind,-14} {count,7:N0}");
            }

            // Every real game has at least these kinds present in bulk.
            Assert.True(byKind.GetValueOrDefault(Il2CppTypeEnum.Class) > 0);
            Assert.True(byKind.GetValueOrDefault(Il2CppTypeEnum.ValueType) > 0);
            Assert.True(byKind.GetValueOrDefault(Il2CppTypeEnum.SzArray) > 0);
        }
        finally
        {
            image.Dispose();
        }
    }

    [SkippableFact]
    public void DecodeAll_RealEthyrialTypes_EveryClassOrValueTypeKlassIndexInBounds()
    {
        SkipIfRealGameMissing();
        var (metadata, image, resolved) = LoadReal();
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);
            Assert.Empty(result.Failures);

            var checkedCount = 0;
            foreach (var t in result.Types)
            {
                if (t.Kind is Il2CppTypeEnum.Class or Il2CppTypeEnum.ValueType)
                {
                    var klass = Assert.IsType<Il2CppTypePayload.Klass>(t.Payload);
                    Assert.True(klass.TypeDefinitionIndex >= 0 && klass.TypeDefinitionIndex < metadata.TypeDefinitions.Length,
                        $"klassIndex {klass.TypeDefinitionIndex} out of range for typeDefinitions (Count={metadata.TypeDefinitions.Length})");
                    checkedCount++;
                }
            }

            Assert.True(checkedCount > 20_000, $"expected > 20,000 CLASS/VALUETYPE entries, got {checkedCount}");
        }
        finally
        {
            image.Dispose();
        }
    }

    /// <summary>The strong self-validating oracle (coordinator's brief): every typeDefinition's own
    /// <c>byvalTypeIndex</c> — an index into <c>types[]</c> — decodes to an entry carrying a
    /// <see cref="Il2CppTypePayload.Klass"/> payload whose <c>TypeDefinitionIndex</c> is that SAME
    /// typedef's own index. Most types decode CLASS/VALUETYPE, but ~20 BCL types (System.String,
    /// System.Int32, System.Boolean, ...) decode to their own ECMA primitive-shorthand tag instead
    /// (confirmed against Ethyrial and documented on <see cref="Il2CppTypeEnum.ValueType"/>) — real,
    /// correct IL2CPP behaviour, not a decoder bug, so this checks for a <c>Klass</c> payload
    /// regardless of which tag produced it. A wrong TypeIndex width, a wrong Il2CppType offset, or a
    /// wrong klassIndex extraction would make this fail almost everywhere, not for a handful of
    /// edge cases.</summary>
    [SkippableFact]
    public void DecodeAll_RealEthyrialTypes_EveryTypeDefinitionsByvalTypeIndexRoundTrips()
    {
        SkipIfRealGameMissing();
        var (metadata, image, resolved) = LoadReal();
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);
            Assert.Empty(result.Failures);

            var mismatches = new List<string>();
            for (var typeDefIndex = 0; typeDefIndex < metadata.TypeDefinitions.Length; typeDefIndex++)
            {
                var t = metadata.TypeDefinitions[typeDefIndex];
                if (t.ByvalTypeIndex < 0 || t.ByvalTypeIndex >= result.Types.Length)
                {
                    mismatches.Add($"typeDef[{typeDefIndex}].byvalTypeIndex {t.ByvalTypeIndex} out of range for types[] (Count={result.Types.Length})");
                    continue;
                }

                var decoded = result.Types[t.ByvalTypeIndex];
                if (decoded.Payload is not Il2CppTypePayload.Klass klass)
                {
                    mismatches.Add($"typeDef[{typeDefIndex}] ({metadata.GetString(t.NameIndex)}): types[{t.ByvalTypeIndex}].Kind = {decoded.Kind} carries no Klass payload");
                    continue;
                }

                if (klass.TypeDefinitionIndex != typeDefIndex)
                {
                    mismatches.Add($"typeDef[{typeDefIndex}] ({metadata.GetString(t.NameIndex)}): types[{t.ByvalTypeIndex}] klassIndex = {klass.TypeDefinitionIndex}, expected {typeDefIndex}");
                }
            }

            Assert.True(mismatches.Count == 0,
                $"{mismatches.Count}/{metadata.TypeDefinitions.Length} typeDefinitions[*].byvalTypeIndex round-trip failures:\n"
                    + string.Join('\n', mismatches.Take(20)));
        }
        finally
        {
            image.Dispose();
        }
    }

    /// <summary>Coordinator follow-up: the nested-type back-reference check, now that the binary is
    /// available to resolve a <c>TypeIndex</c>. Every <c>nestedTypes</c> entry under a parent T
    /// names a typedef whose own <c>declaringTypeIndex</c> (a TypeIndex) decodes back to T.</summary>
    [SkippableFact]
    public void DecodeAll_RealEthyrialTypes_EveryNestedTypesEntryDeclaringTypeIndexResolvesToItsParent()
    {
        SkipIfRealGameMissing();
        var (metadata, image, resolved) = LoadReal();
        try
        {
            var result = Il2CppTypeDecoder.DecodeAll(image, resolved.TypesVa, resolved.TypesCount, resolved.Schema);
            Assert.Empty(result.Failures);

            var mismatches = new List<string>();
            var checkedCount = 0;
            for (var parentIndex = 0; parentIndex < metadata.TypeDefinitions.Length; parentIndex++)
            {
                var parent = metadata.TypeDefinitions[parentIndex];
                for (var i = 0; i < parent.NestedTypeCount; i++)
                {
                    var childTypeDefIndex = metadata.NestedTypes[parent.NestedTypesStart + i];
                    var child = metadata.TypeDefinitions[childTypeDefIndex];
                    checkedCount++;

                    if (child.DeclaringTypeIndex < 0 || child.DeclaringTypeIndex >= result.Types.Length)
                    {
                        mismatches.Add($"child typeDef[{childTypeDefIndex}] ({metadata.GetString(child.NameIndex)}): "
                            + $"declaringTypeIndex {child.DeclaringTypeIndex} out of range for types[]");
                        continue;
                    }

                    var decoded = result.Types[child.DeclaringTypeIndex];
                    if (decoded.Payload is not Il2CppTypePayload.Klass klass)
                    {
                        mismatches.Add($"child typeDef[{childTypeDefIndex}] ({metadata.GetString(child.NameIndex)}): "
                            + $"types[declaringTypeIndex].Kind = {decoded.Kind} carries no Klass payload");
                        continue;
                    }

                    if (klass.TypeDefinitionIndex != parentIndex)
                    {
                        mismatches.Add($"child typeDef[{childTypeDefIndex}] ({metadata.GetString(child.NameIndex)}): "
                            + $"declaringTypeIndex resolves to typeDef[{klass.TypeDefinitionIndex}], expected parent typeDef[{parentIndex}] ({metadata.GetString(parent.NameIndex)})");
                    }
                }
            }

            Assert.True(checkedCount > 5_000, $"expected > 5,000 nested-type back-references, checked {checkedCount}");
            Assert.True(mismatches.Count == 0,
                $"{mismatches.Count}/{checkedCount} nested-type back-reference mismatches:\n" + string.Join('\n', mismatches.Take(20)));
        }
        finally
        {
            image.Dispose();
        }
    }
}
