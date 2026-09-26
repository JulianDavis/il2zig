using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Tests.Unit.Model.Naming;

/// <summary>I-6: doc 06 §3.1's sanitisation/escaping rule, and the keyword/primitive tables
/// transcribed from the pinned Zig 0.16.0 install (<see cref="ZigIdentifiers"/>'s remarks).</summary>
public class ZigIdentifiersTests
{
    [Theory]
    [InlineData("fn")]
    [InlineData("const")]
    [InlineData("struct")]
    [InlineData("error")]
    [InlineData("try")]
    [InlineData("catch")]
    [InlineData("align")]
    [InlineData("test")]
    [InlineData("opaque")]
    [InlineData("pub")]
    public void Keywords_Contains_SampleFromTokenizer(string keyword)
        => Assert.Contains(keyword, (IEnumerable<string>)ZigIdentifiers.Keywords);

    [Fact]
    public void Keywords_HasExactly46Entries()
        => Assert.Equal(46, ZigIdentifiers.Keywords.Count); // lib/std/zig/tokenizer.zig Token.keywords

    [Theory]
    [InlineData("u8")]
    [InlineData("i32")]
    [InlineData("bool")]
    [InlineData("anyopaque")]
    [InlineData("type")]
    [InlineData("void")]
    [InlineData("usize")]
    [InlineData("f32")]
    [InlineData("c_int")]
    public void IsReservedWord_True_ForPrimitives(string name)
        => Assert.True(ZigIdentifiers.IsReservedWord(name));

    [Theory]
    [InlineData("u1")]
    [InlineData("i128")]
    [InlineData("u17")]
    [InlineData("i99999999999999")]
    public void IsPrimitiveIntegerName_MatchesArbitraryWidth(string name)
        => Assert.True(ZigIdentifiers.IsPrimitiveIntegerName(name));

    [Theory]
    [InlineData("haberdasher")]
    [InlineData("_")]
    [InlineData("")]
    [InlineData("ux")]
    [InlineData("8u")]
    public void IsPrimitiveIntegerName_False_ForNonMatches(string name)
        => Assert.False(ZigIdentifiers.IsPrimitiveIntegerName(name));

    [Theory]
    [InlineData("PlayerController")]
    [InlineData("_health")]
    [InlineData("Add__Int32")]
    [InlineData("x9")]
    public void CanEmitBare_True_ForOrdinaryNames(string name)
        => Assert.True(ZigIdentifiers.CanEmitBare(name));

    [Theory]
    [InlineData("fn")]
    [InlineData("u8")]
    [InlineData("_")]
    [InlineData("")]
    [InlineData("9Lives")]
    [InlineData("A B")]
    [InlineData("List`1")]
    [InlineData("<Module>")]
    public void CanEmitBare_False_ForReservedOrIllegalNames(string name)
        => Assert.False(ZigIdentifiers.CanEmitBare(name));

    [Fact]
    public void Format_BareName_UnchangedNoQuoting()
        => Assert.Equal("PlayerController", ZigIdentifiers.Format("PlayerController"));

    [Fact]
    public void Format_Keyword_QuotedVerbatim()
        => Assert.Equal("@\"fn\"", ZigIdentifiers.Format("fn"));

    [Fact]
    public void Format_Backtick_NeedsNoEscape()
        => Assert.Equal("@\"List`1\"", ZigIdentifiers.Format("List`1"));

    [Fact]
    public void Format_Backslash_IsEscaped()
        => Assert.Equal("@\"back\\\\slash\"", ZigIdentifiers.Format(@"back\slash"));

    [Fact]
    public void Format_DoubleQuote_IsEscaped()
        => Assert.Equal("@\"a\\\"b\"", ZigIdentifiers.Format("a\"b"));

    [Fact]
    public void Format_NamespaceModule_QuotedVerbatim()
        => Assert.Equal("@\"<Module>\"", ZigIdentifiers.Format("<Module>"));

    [Fact]
    public void Format_ControlCharacter_FallsBackToUForm_AndWarns()
    {
        var warned = false;
        var result = ZigIdentifiers.Format("bad\u0007name", _ => warned = true);
        Assert.True(warned);
        Assert.StartsWith("u_", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_LoneHighSurrogate_FallsBackToUForm()
    {
        var name = "x" + '\uD800' + "y";
        var result = ZigIdentifiers.Format(name);
        Assert.StartsWith("u_", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_LoneLowSurrogate_FallsBackToUForm()
    {
        var name = "x" + '\uDC00' + "y";
        var result = ZigIdentifiers.Format(name);
        Assert.StartsWith("u_", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_ValidSurrogatePair_DoesNotFallBack()
    {
        // A valid astral-plane character (a proper surrogate pair, not a lone half) is not a
        // fallback case; it is printable Unicode, so it is quoted verbatim like any other
        // non-ASCII name (doc 06 §3.1: "@"..." handles printable Unicode"). It is not a *bare*
        // identifier, since bare identifiers are ASCII-only by Zig's grammar.
        var name = "emoji_🎮_field";
        var result = ZigIdentifiers.Format(name);
        Assert.DoesNotContain("u_", result, StringComparison.Ordinal);
        Assert.Equal("@\"emoji_🎮_field\"", result);
    }

    [Fact]
    public void FallbackForm_OneGroupPerUtf16CodeUnit()
    {
        // 3 code units -> 3 groups of 4 uppercase hex digits.
        var form = ZigIdentifiers.FallbackForm("\u0007A\uD800");
        Assert.Equal("u_0007_0041_D800", form);
    }

    [Theory]
    [InlineData("bool", "bool")] // primitive: reserved bare, fine as a member name — zig fmt unquotes it
    [InlineData("_", "_")]
    [InlineData("u8", "u8")]
    [InlineData("fn", "@\"fn\"")] // keyword: stays quoted
    [InlineData("A B", "@\"A B\"")] // not identifier syntax
    [InlineData("Plain", "Plain")]
    [InlineData("u_0041_0009", "u_0041_0009")]
    public void ForMemberAccess_MatchesZigFmt(string name, string expected)
        => Assert.Equal(expected, ZigIdentifiers.ForMemberAccess(name == "_" ? "@\"_\"" : ZigIdentifiers.Format(name)));

    [Theory]
    [MemberData(nameof(NastyNames))]
    public void Format_NastyNamesCorpus_NeverThrows_AndIsIdempotentShape(string name)
    {
        var first = ZigIdentifiers.Format(name);
        var second = ZigIdentifiers.Format(name);
        Assert.Equal(first, second); // deterministic
        Assert.False(string.IsNullOrEmpty(first));
    }

    public static TheoryData<string> NastyNames() => NastyNamesCorpus.AsTheoryData();
}
