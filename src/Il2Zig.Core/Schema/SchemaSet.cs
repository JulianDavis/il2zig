using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Schema;

/// <summary>
/// Every schema loaded from a directory (typically <c>schemas/</c>), keyed by major metadata
/// version (doc 04 §3 step 3: "every schema whose major version matches"). M1 targets v39 only, so
/// there is exactly one entry and no minor-version disambiguation (doc 04 §5, M-6) is implemented —
/// that's explicitly out of scope for this milestone.
/// </summary>
public sealed class SchemaSet
{
    private readonly ImmutableDictionary<int, ImmutableArray<VersionSchema>> _byMajor;

    private SchemaSet(ImmutableDictionary<int, ImmutableArray<VersionSchema>> byMajor) => _byMajor = byMajor;

    /// <summary>
    /// Loads every <c>*.toml</c> file directly inside <paramref name="directory"/>. A malformed
    /// file contributes its diagnostics to the result and is excluded from the set — one bad
    /// schema file must not prevent every other schema from loading.
    /// </summary>
    public static Result<SchemaSet> LoadDirectory(string directory)
    {
        var bag = new DiagnosticBag();
        var byMajor = ImmutableDictionary.CreateBuilder<int, ImmutableArray<VersionSchema>>();

        if (!Directory.Exists(directory))
        {
            bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                $"schema directory '{directory}' does not exist.", suggestion: "check the --schemas path, or run from the repo root.");
            return Result.Failure<SchemaSet>(bag);
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.toml", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal))
        {
            var text = File.ReadAllText(file);
            var result = SchemaLoader.Load(text, file);
            bag.AddRange(result.Diagnostics);
            if (result.Value is not { } schema)
            {
                continue;
            }

            if (!TryParseMajor(schema.Meta.Version, out var major))
            {
                bag.Add(Severity.Error, DiagnosticCodes.MalformedSchema,
                    $"""schema '{file}' has [meta] version = "{schema.Meta.Version}", which doesn't parse as a major(.minor) version.""",
                    context: file);
                continue;
            }

            byMajor[major] = byMajor.TryGetValue(major, out var existing) ? existing.Add(schema) : [schema];
        }

        return Result.Success(new SchemaSet(byMajor.ToImmutable()), bag);
    }

    /// <summary>
    /// The schema for a metadata major version read from a file's header, or <c>null</c> if no
    /// schema covers it (doc 04 §6, <c>IL2004</c>). M1 supports exactly one schema per major
    /// version (v39); if more than one is ever loaded for the same major, minor-version inference
    /// (doc 04 §5, M-6, out of scope for M1) would be needed to pick one — this throws in that
    /// case rather than silently guessing (doc 03 §4.3).
    /// </summary>
    public VersionSchema? Find(int majorVersion)
    {
        if (!_byMajor.TryGetValue(majorVersion, out var candidates) || candidates.Length == 0)
        {
            return null;
        }

        if (candidates.Length > 1)
        {
            throw new NotSupportedException(
                $"metadata version {majorVersion} has {candidates.Length} candidate schemas; minor-version "
                + "inference (doc 04 §5) is not implemented in M1.");
        }

        return candidates[0];
    }

    private static bool TryParseMajor(string version, out int major)
    {
        var dot = version.IndexOf('.', StringComparison.Ordinal);
        var majorPart = dot < 0 ? version : version[..dot];
        return int.TryParse(majorPart, NumberStyles.None, CultureInfo.InvariantCulture, out major);
    }
}
