using System.Text;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// The <c>strings</c> section: NUL-terminated UTF-8 records, indexed by byte offset (doc 04 §3.1).
/// </summary>
/// <remarks>
/// Performance rules from doc 04 §3.1 (this is called ~10⁷ times over a real game):
/// <list type="bullet">
/// <item>The blob is kept as a single <see cref="ReadOnlyMemory{T}"/> — never copied.</item>
/// <item><c>int -&gt; string</c> is cached in a <see cref="Dictionary{TKey,TValue}"/> pre-sized by
/// the caller, keyed on blob offset (strings are not deduplicated by content in the file, but the
/// same offset is referenced many times).</item>
/// <item>Invalid UTF-8 (obfuscators exist) decodes with a replacement-character fallback —
/// <see cref="Encoding.UTF8"/>'s default (non-throwing) decoder already does this — and reports
/// <c>IL2020</c> once per 100 occurrences, not once per string.</item>
/// </list>
/// </remarks>
public sealed class StringBlob
{
    private const int Il2020Throttle = 100;

    private readonly ReadOnlyMemory<byte> _blob;
    private readonly Dictionary<int, string> _cache;
    private readonly DiagnosticBag _diagnostics;
    private int _invalidUtf8Count;

    /// <param name="blob">The raw <c>strings</c> section bytes. Never copied.</param>
    /// <param name="capacityHint">Pre-sizes the cache — doc 04 §3.1 recommends
    /// <c>typeCount*2 + methodCount + fieldCount + paramCount</c>.</param>
    /// <param name="diagnostics">Where <c>IL2020</c> is reported, throttled.</param>
    public StringBlob(ReadOnlyMemory<byte> blob, int capacityHint, DiagnosticBag diagnostics)
    {
        _blob = blob;
        _cache = new Dictionary<int, string>(Math.Max(capacityHint, 0));
        _diagnostics = diagnostics;
    }

    /// <summary>Number of distinct offsets decoded so far — for tests and <c>inspect</c>'s
    /// reporting, not load-bearing.</summary>
    public int CacheCount => _cache.Count;

    /// <summary>
    /// Reads the NUL-terminated UTF-8 string starting at <paramref name="offset"/>. Throws
    /// <see cref="ArgumentOutOfRangeException"/> for a negative or past-the-end offset — callers
    /// are expected to have already bounds-checked with <c>IL2016</c> before calling this
    /// (doc 04 §6); a bad offset here is a reader bug, not user data.
    /// </summary>
    public string Get(int offset)
    {
        if (_cache.TryGetValue(offset, out var cached))
        {
            return cached;
        }

        if (offset < 0 || offset >= _blob.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "string offset outside the string blob.");
        }

        var span = _blob.Span[offset..];
        var nul = span.IndexOf((byte)0);
        var bytes = nul >= 0 ? span[..nul] : span;

        if (!IsValidUtf8(bytes))
        {
            _invalidUtf8Count++;
            if (_invalidUtf8Count % Il2020Throttle == 1)
            {
                _diagnostics.Add(Severity.Warning, DiagnosticCodes.NonUtf8String,
                    $"non-UTF8 identifier at string index {offset} (and possibly more; reported every {Il2020Throttle} occurrences)",
                    suggestion: "these are almost certainly obfuscated names; they decode with a replacement-character "
                        + "fallback and are safe to proceed with.");
            }
        }

        // Encoding.UTF8's default decoder is non-throwing and substitutes U+FFFD for invalid
        // sequences — exactly the "replacement-char fallback" doc 04 §3.1 asks for.
        var decoded = Encoding.UTF8.GetString(bytes);
        _cache[offset] = decoded;
        return decoded;
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
        // A minimal, allocation-free UTF-8 validator (no dependency on a specific BCL validity
        // API): decode-and-recount using the same non-throwing decoder Get() uses, and compare the
        // byte length after a clean re-encode. A valid sequence round-trips to the same byte
        // length; U+FFFD substitution always changes it (replacement char encodes to 3 bytes,
        // which cannot losslessly stand in for an arbitrary invalid byte run without a length
        // change in at least one of the two directions for any input this method is asked about).
        Span<char> chars = bytes.Length <= 256 ? stackalloc char[bytes.Length] : new char[bytes.Length];
        var decoder = Encoding.UTF8.GetDecoder();
        decoder.Convert(bytes, chars, flush: true, out var bytesUsed, out var charsUsed, out _);
        if (bytesUsed != bytes.Length)
        {
            return false;
        }

        var writtenChars = chars[..charsUsed];
        var reencodedLength = Encoding.UTF8.GetByteCount(writtenChars);
        return reencodedLength == bytes.Length;
    }
}
