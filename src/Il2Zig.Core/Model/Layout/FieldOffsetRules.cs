using System.Reflection;

namespace Il2Zig.Core.Model.Layout;

/// <summary>
/// The fixed facts behind doc 06 §4's offset adjustment. Header-adjusting happens in exactly one
/// place, <see cref="FieldLayoutCalculator"/>; these are its constants and its storage classifier.
/// </summary>
public static class FieldOffsetRules
{
    /// <summary><c>sizeof(Il2CppObject)</c> — <c>{ klass, monitor }</c>, two pointers. x64 only
    /// (ADR-0005). Every instance field offset in <c>fieldOffsets</c>, a value type's included,
    /// counts from the start of this header (S-2).</summary>
    public const int ObjectHeaderSize = 16;

    /// <summary>
    /// libil2cpp's <c>THREAD_LOCAL_STATIC_MASK</c> (<c>il2cpp-class-internals.h</c>): a thread-static
    /// field's <c>fieldOffsets</c> entry is <c>0x80000000 | offsetInThreadStaticBlock</c>, i.e.
    /// negative as an <c>int32</c>. <c>MetadataCache::GetFieldOffsetFromIndexLocked</c> tests
    /// <c>offset &lt; 0</c>, records <c>offset &amp; ~mask</c> privately, and stores
    /// <c>THREAD_STATIC_FIELD_OFFSET</c> (-1) in the runtime <c>FieldInfo</c>. So <c>-1</c> is the
    /// <b>runtime</b> sentinel; in the binary, any negative value is. Ethyrial has
    /// <c>0x80000000</c>, <c>0x80000008</c>, <c>0x80000010</c>, <c>0x80000018</c>, and
    /// <c>0xFFFFFFFF</c> only on open generic type definitions.
    /// </summary>
    public const uint ThreadStaticMask = 0x80000000;

    /// <summary>True when a static field's raw <c>fieldOffsets</c> entry marks it thread-static
    /// (the sign bit — see <see cref="ThreadStaticMask"/>).</summary>
    public static bool IsThreadStaticSentinel(int rawOffset) => rawOffset < 0;

    /// <summary>
    /// Where a field lives: <see cref="FieldStorage.Literal"/> for <c>const</c>/enum members (no
    /// storage, whatever <c>fieldOffsets</c> says — Ethyrial reports 0 for all 19,637 of them);
    /// <see cref="FieldStorage.ThreadStatic"/> for a static whose raw offset carries the sentinel bit;
    /// <see cref="FieldStorage.Static"/> for any other static; <see cref="FieldStorage.Instance"/>
    /// otherwise. Mirrors libil2cpp's <c>Field::IsThreadStatic</c>/<c>IsNormalStatic</c>, which test
    /// Literal before the offset.
    /// </summary>
    public static FieldStorage ClassifyStorage(FieldAttributes attributes, int? rawOffset)
    {
        if ((attributes & FieldAttributes.Literal) != 0)
        {
            return FieldStorage.Literal;
        }

        if ((attributes & FieldAttributes.Static) != 0)
        {
            return rawOffset is int raw && IsThreadStaticSentinel(raw) ? FieldStorage.ThreadStatic : FieldStorage.Static;
        }

        return FieldStorage.Instance;
    }
}
