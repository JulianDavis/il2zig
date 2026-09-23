namespace Il2Zig.Fixtures.Layout;

/// <summary>
/// ADR-0008's <c>GetIndexSize</c> rule, re-typed independently for <see cref="MetadataWriter"/> —
/// deliberately its own copy, not a reference to <c>Il2Zig.Core.Metadata.CompactIndexResolver</c>.
/// The forge already re-types every other layout fact independently of the reader (see the remarks
/// on <c>FixtureVerifier</c> and <c>Layout/BinaryStructs.cs</c>); doing the same for the one rule
/// that decides compact-index widths is what makes "the forge says width W and the reader agrees"
/// worth anything — if both sides called the same function, a bug in it would verify itself.
/// </summary>
internal static class CompactIndexSizing
{
    /// <summary>1 byte if <paramref name="elementCount"/> &lt;= 255, 2 if &lt;= 65535, else 4 —
    /// Unity's own rule (<c>MetadataDeserialization.cpp</c>'s <c>GetIndexSize</c>), transcribed
    /// here from the same source the reader's copy was, not from the reader's code.</summary>
    public static int GetIndexSize(int elementCount)
    {
        if (elementCount <= 255)
        {
            return 1;
        }

        if (elementCount <= 65535)
        {
            return 2;
        }

        return 4;
    }

    /// <summary>The all-ones sentinel for a given compact width, matching Unity's
    /// <c>ReadIndex&lt;T&gt;</c>/serializer convention (0xFF/0xFFFF/0xFFFFFFFF means "no value").</summary>
    public static uint AllOnes(int width) => width switch
    {
        1 => 0xFFu,
        2 => 0xFFFFu,
        4 => 0xFFFFFFFFu,
        _ => throw new ArgumentOutOfRangeException(nameof(width), width, "compact index width must be 1, 2 or 4."),
    };
}
