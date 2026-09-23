namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// CRC-32 (IEEE 802.3 / zlib polynomial <c>0xEDB88320</c> reflected form) — the "plain" CRC-32
/// everyone means when they just say "CRC-32" (gzip, PNG, zlib, and — per coordinator review of
/// this track — the high 32 bits of a Zig package fingerprint; see
/// <see cref="ZigFingerprint"/>). Hand-written, table-driven: the BCL has no public CRC-32 API
/// (<c>System.IO.Hashing.Crc32</c> is a separate NuGet package, not part of the framework), and a
/// 256-entry table is small enough that pulling in a dependency for it isn't worth it.
/// </summary>
public static class Crc32
{
    private const uint Polynomial = 0xEDB88320;

    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? Polynomial ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>CRC-32 of a string's UTF-8 bytes — what <see cref="ZigFingerprint"/> hashes a package name with.</summary>
    public static uint Compute(string text) => Compute(System.Text.Encoding.UTF8.GetBytes(text));
}
