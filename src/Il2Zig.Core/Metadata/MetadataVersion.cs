using System.Globalization;

namespace Il2Zig.Core.Metadata;

/// <summary>
/// The metadata format version read from a file's header — an opaque key, <b>not</b> an
/// arithmetically ordered number (doc 03 §3.1).
/// </summary>
/// <remarks>
/// <para>
/// Unity 6 uses metadata versions 31, 35, 38, 39, 104, 105, 106, 106.1, 107, 108, 110 — a
/// non-contiguous, non-ordinal sequence (docs/appendix/metadata-version-matrix.md §2). <c>106 &lt;
/// 31</c> is true in integer arithmetic and false in Unity's own numbering; <c>35 &gt; 31</c> is
/// true in both, which makes the bug worse, not better, because it half-works. Doc 03 §3.1 is
/// explicit that this class of bug "must be impossible to write" — so this type deliberately does
/// <b>not</b> implement <see cref="IComparable{T}"/> or any <c>&lt;</c>/<c>&gt;</c>/<c>&lt;=</c>/
/// <c>&gt;=</c> operator. Record equality (<c>==</c>/<c>Equals</c>) is fine — that's identity, not
/// ordering. Anything that needs to reason about "is this version before/after that one" must go
/// through <c>Schema.FeatureSet.Has</c>/<c>GetEnum</c> instead (ADR-0002's binding rule).
/// </para>
/// <para>
/// M1 only ever produces <see cref="Minor"/> <c>== null</c> — minor-version inference (doc 04 §5,
/// M-6) is out of scope for this milestone; v39 has no minor variants recorded in the file anyway.
/// </para>
/// </remarks>
public readonly record struct MetadataVersion(int Major, int? Minor)
{
    public override string ToString() => Minor is int minor
        ? $"{Major.ToString(CultureInfo.InvariantCulture)}.{minor.ToString(CultureInfo.InvariantCulture)}"
        : Major.ToString(CultureInfo.InvariantCulture);
}
