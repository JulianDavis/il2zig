using System.Security.Cryptography;
using System.Text;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// I-9 (doc 06 §7): turns a symbol's stable-id input string into its id — SHA-256, first 8 bytes,
/// lowercase hex — with collision detection that extends BOTH members of a colliding pair to 12
/// bytes. Ids are derived from names and signatures only, never from indices, tokens or RVAs
/// (doc 06 §7's whole point: an id survives a game update that keeps the symbol's signature).
/// </summary>
/// <remarks>
/// <c>hasher</c> is injectable so a test can force a collision at 8 bytes without needing a real
/// SHA-256 preimage attack — see <c>tests/Il2Zig.Tests.Unit/Model/Build/StableIdAssignerTests.cs</c>.
/// The default is <see cref="SHA256.HashData(ReadOnlySpan{byte})"/>.
/// </remarks>
public static class StableIdAssigner
{
    /// <summary>Assigns an id to every input string in <paramref name="inputs"/> (duplicates
    /// collapse to the same id, same as hashing the same bytes twice would). Every input starts at
    /// 8 bytes (16 hex chars); if two or more DISTINCT inputs hash to the same 8-byte prefix, every
    /// one of them is re-assigned a 12-byte (24 hex char) id instead, and one
    /// <see cref="DiagnosticCodes.StableIdCollision"/> is reported per colliding group.</summary>
    public static IReadOnlyDictionary<string, string> Assign(
        IEnumerable<string> inputs, DiagnosticBag bag, Func<string, byte[]>? hasher = null)
    {
        hasher ??= DefaultHash;

        var distinctInputs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            distinctInputs.Add(input);
        }

        var byShortId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var hashByInput = new Dictionary<string, byte[]>(distinctInputs.Count, StringComparer.Ordinal);
        foreach (var input in distinctInputs)
        {
            var hash = hasher(input);
            hashByInput[input] = hash;
            var shortId = ToHex(hash, 8);
            if (!byShortId.TryGetValue(shortId, out var group))
            {
                byShortId[shortId] = group = [];
            }

            group.Add(input);
        }

        var result = new Dictionary<string, string>(distinctInputs.Count, StringComparer.Ordinal);
        foreach (var (shortId, group) in byShortId)
        {
            if (group.Count == 1)
            {
                result[group[0]] = shortId;
                continue;
            }

            bag.Add(Severity.Info, DiagnosticCodes.StableIdCollision,
                $"{group.Count} stable-id inputs collided at 8 bytes ('{shortId}') — extended to 12 bytes",
                context: string.Join(", ", group));
            foreach (var input in group)
            {
                result[input] = ToHex(hashByInput[input], 12);
            }
        }

        return result;
    }

    private static byte[] DefaultHash(string input) => SHA256.HashData(Encoding.UTF8.GetBytes(input));

    private static string ToHex(byte[] hash, int byteCount) =>
        Convert.ToHexStringLower(hash.AsSpan(0, byteCount));
}
