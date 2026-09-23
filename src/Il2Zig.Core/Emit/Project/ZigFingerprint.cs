using System.Security.Cryptography;

namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Computes a <c>build.zig.zon</c> <c>fingerprint</c> Zig 0.16 actually accepts (doc 08 §3).
///
/// <b>Formula, confirmed by coordinator review against three real fingerprints this repo's own
/// `zig build` generated</b> (for <c>MyMod</c>, <c>il2zig_runtime</c>, and <c>zhook</c> — see
/// <c>ZigFingerprintTests</c> for all three as literal test vectors):
///
/// <code>fingerprint = (u64(crc32(name)) &lt;&lt; 32) | id</code>
///
/// where <c>crc32</c> is plain CRC-32 (IEEE 802.3 / zlib polynomial — <see cref="Crc32"/>) of the
/// package name's UTF-8 bytes, and <c>id</c> is a caller-chosen (or, if absent, randomly
/// generated) 32-bit value that must not be <c>0</c> or <c>0xFFFFFFFF</c> — both reserved by Zig.
///
/// The validation rule itself lives in the Zig compiler's own <c>src/Package.zig</c>, which the
/// release does not ship as source (confirmed by grepping every <c>.zig</c> file under the pinned
/// 0.16.0 release's <c>lib/std</c> and <c>lib/compiler</c> for <c>fingerprint</c> — nothing
/// relevant) — that's why an earlier version of this resolver ran the compiler and parsed its
/// error text instead of computing the value directly. That approach worked but was needlessly
/// brittle (parsing compiler stderr) and forced a Zig install to be present just to scaffold a
/// project. This is the real, pure-C# formula instead.
/// </summary>
public static class ZigFingerprint
{
    /// <summary>Reserved by Zig — an id of exactly this value is invalid.</summary>
    public const uint ReservedIdZero = 0;

    /// <summary>Reserved by Zig — an id of exactly this value (all bits set) is invalid.</summary>
    public const uint ReservedIdAllOnes = 0xFFFFFFFF;

    /// <summary>True if <paramref name="id"/> is in Zig's accepted range (anything except the two reserved values).</summary>
    public static bool IsValidId(uint id) => id != ReservedIdZero && id != ReservedIdAllOnes;

    /// <summary>
    /// Computes the fingerprint for <paramref name="packageName"/>. When <paramref name="id"/> is
    /// omitted, generates a cryptographically random one in the valid range — doc 08 §3's own
    /// design already anticipates persisting whatever id gets chosen ("recorded in il2zig.toml so
    /// regeneration never changes it"), so callers that care about a stable fingerprint across
    /// regenerations must pass the previously-recorded id back in rather than relying on the
    /// default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> was explicitly supplied as one of the two reserved values.</exception>
    public static ulong Compute(string packageName, uint? id = null)
    {
        uint resolvedId;
        if (id is { } supplied)
        {
            if (!IsValidId(supplied))
            {
                throw new ArgumentOutOfRangeException(nameof(id), supplied,
                    "a Zig package fingerprint id must not be 0 or 0xFFFFFFFF — both are reserved");
            }

            resolvedId = supplied;
        }
        else
        {
            resolvedId = GenerateRandomId();
        }

        var crc = Crc32.Compute(packageName);
        return ((ulong)crc << 32) | resolvedId;
    }

    private static uint GenerateRandomId()
    {
        Span<byte> buffer = stackalloc byte[4];
        uint id;
        do
        {
            RandomNumberGenerator.Fill(buffer);
            id = BitConverter.ToUInt32(buffer);
        } while (!IsValidId(id)); // the two reserved values are 2 outcomes out of 2^32 — this loop runs once, essentially always

        return id;
    }
}
