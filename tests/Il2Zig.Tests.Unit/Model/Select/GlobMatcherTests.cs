using Il2Zig.Core.Model.Select;

namespace Il2Zig.Tests.Unit.Model.Select;

/// <summary>I-8: the glob semantics <see cref="GlobMatcher"/>'s remarks document precisely.</summary>
public class GlobMatcherTests
{
    [Theory]
    [InlineData("Game.Systems.Inventory.ItemStack", "Game.*", true)] // '*' spans '.'
    [InlineData("Game.Item", "Game.*", true)]
    [InlineData("Game", "Game.*", false)] // requires at least the dot onward (zero-or-more still needs the literal '.')
    [InlineData("UnityEngine.CoreModule", "UnityEngine.*", true)]
    [InlineData("UnityEngine", "UnityEngine.*", false)]
    public void Star_SpansDots(string value, string pattern, bool expected)
        => Assert.Equal(expected, GlobMatcher.IsMatch(value, pattern));

    [Theory]
    [InlineData("Game.<>c", "*.<>c*", true)]
    [InlineData("Game.<>c__DisplayClass0_0", "*.<>c*", true)]
    // '+' is the nested-type separator (doc 06's FullName format), not '.' -- a nested <>c does
    // NOT match "*.<>c*" (it would need its own pattern, e.g. "*+<>c*"). Documents the boundary
    // rather than asserting something the glob doesn't claim to do.
    [InlineData("Game.Foo+<>c", "*.<>c*", false)]
    [InlineData("Game.Foo+<>c", "*+<>c*", true)]
    [InlineData("Game.<>c__DisplayClass0_0", "*__DisplayClass*", true)]
    [InlineData("Game.Item", "*__DisplayClass*", false)]
    public void DefaultExcludes_MatchCompilerGeneratedNames(string value, string pattern, bool expected)
        => Assert.Equal(expected, GlobMatcher.IsMatch(value, pattern));

    // Fix #2 (coordinator review): SelectOptions.DefaultExcludes was "*.<>c*", which (per the
    // theory above) never matches a real compiler-generated closure, because those are always
    // nested and doc 06's FullName joins a nested type with '+', not '.'. The default excluded
    // nothing on real code. Fixed to "*<>c*" (no leading '.').
    [Theory]
    [InlineData("Game.Foo+<>c", true)]
    [InlineData("Game.Foo+<>c__DisplayClass0_0", true)]
    [InlineData("Game.<>c", true)] // a top-level <>c (rare, but the pattern shouldn't require nesting)
    [InlineData("Game.<>c__DisplayClass12_0", true)]
    [InlineData("<Module>", false)]
    [InlineData("Game.Foo", false)]
    [InlineData("Game.Player_Controller", false)]
    public void SelectOptions_DefaultExcludes_MatchesRealNestedCompilerGeneratedNames(string fullName, bool expected)
        => Assert.Equal(expected, GlobMatcher.MatchesAny(fullName, SelectOptions.DefaultExcludes));

    [Fact]
    public void QuestionMark_MatchesExactlyOneCharacter()
    {
        Assert.True(GlobMatcher.IsMatch("Item1", "Item?"));
        Assert.False(GlobMatcher.IsMatch("Item10", "Item?"));
        Assert.False(GlobMatcher.IsMatch("Item", "Item?"));
    }

    [Fact]
    public void Matching_IsCaseSensitive()
    {
        Assert.True(GlobMatcher.IsMatch("Game.Item", "Game.Item"));
        Assert.False(GlobMatcher.IsMatch("Game.item", "Game.Item"));
        Assert.False(GlobMatcher.IsMatch("game.Item", "Game.*"));
    }

    [Fact]
    public void Matching_IsWholeStringAnchored()
    {
        Assert.False(GlobMatcher.IsMatch("XGame.Item", "Game.*"));
        Assert.False(GlobMatcher.IsMatch("Game.ItemX.Sub", "Game.Item"));
        Assert.True(GlobMatcher.IsMatch("Game.Item", "*Item"));
    }

    [Fact]
    public void ExactLiteral_NoWildcards_MatchesOnlyItself()
    {
        Assert.True(GlobMatcher.IsMatch("UnityEngine.GameObject", "UnityEngine.GameObject"));
        Assert.False(GlobMatcher.IsMatch("UnityEngine.GameObjectX", "UnityEngine.GameObject"));
    }

    [Fact]
    public void MatchesAny_TrueIfAnyPatternMatches()
    {
        Assert.True(GlobMatcher.MatchesAny("Game.Item", ["UnityEngine.*", "Game.*"]));
        Assert.False(GlobMatcher.MatchesAny("Game.Item", ["UnityEngine.*", "System.*"]));
    }

    [Fact]
    public void RegexMetacharacters_AreTreatedLiterally()
    {
        // '+' (nested-type separator) and '`' (generic arity) must not be interpreted as regex.
        Assert.True(GlobMatcher.IsMatch("Game.Outer+Inner", "Game.Outer+Inner"));
        Assert.True(GlobMatcher.IsMatch("List`1", "List`1"));
        Assert.False(GlobMatcher.IsMatch("List1", "List`1"));
    }
}
