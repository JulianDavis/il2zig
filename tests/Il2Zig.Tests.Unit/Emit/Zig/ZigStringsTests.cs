using Il2Zig.Core.Emit.Zig;

namespace Il2Zig.Tests.Unit.Emit.Zig;

/// <summary><see cref="ZigStrings"/>: the Zig 0.16 tokenizer rejects raw control characters (tab
/// included) in both comments and string literals, and hostile names carry them (doc 11 §5). Found
/// by the fixtures compile gate's <c>hostile-names</c> fixture.</summary>
public class ZigStringsTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a\\b", "a\\\\b")]
    [InlineData("say \"hi\"", "say \\\"hi\\\"")]
    [InlineData("tab\tsep", "tab\\tsep")]
    [InlineData("line\nbreak\r", "line\\nbreak\\r")]
    [InlineData("bell\u0007", "bell\\u{7}")]
    [InlineData("日本語", "日本語")]
    public void Escape_ProducesAValidStringLiteralBody(string input, string expected)
        => Assert.Equal(expected, ZigStrings.Escape(input));

    [Fact]
    public void Escape_DelNelAndUnicodeLineSeparators()
    {
        // Built from char codes: U+2028/U+2029 written literally would end a C# source line.
        var input = "del" + (char)0x7F + " nel" + (char)0x85 + " ls" + (char)0x2028 + " ps" + (char)0x2029;
        Assert.Equal(@"del\u{7f} nel\u{85} ls\u{2028} ps\u{2029}", ZigStrings.Escape(input));
    }

    [Theory]
    [InlineData("int tab\tseparated", "int tab\\tseparated")]
    [InlineData("two\nlines", "two\\nlines")]
    [InlineData("keeps \"quotes\" and \\ as-is", "keeps \"quotes\" and \\ as-is")]
    public void Comment_EscapesOnlyWhatTheTokenizerRejects(string input, string expected)
        => Assert.Equal(expected, ZigStrings.Comment(input));

    [Fact]
    public void Writer_DocAndPlainComments_AreEscaped()
    {
        var w = new ZigSourceWriter();
        w.Doc("int\tfield");
        w.Comment("a\u0001b");

        Assert.Equal("/// int\\tfield\n// a\\u{1}b\n", w.ToString());
    }
}
