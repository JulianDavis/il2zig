using System.Security.Cryptography;
using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Build;

namespace Il2Zig.Tests.Unit.Model.Build;

/// <summary>I-9 (doc 06 §7): the id input formulas, their disambiguation, and
/// <see cref="StableIdAssigner"/>'s collision extension, as pure functions.</summary>
public class StableIdTests
{
    private static readonly TypeId T = new("0011223344556677");

    [Fact]
    public void MethodInput_IncludesGenericArity_SoFooAndFooOfTDiffer()
    {
        // Ethyrial has six such pairs (e.g. BaseVerticalCollectionView.CreateVirtualizationController()
        // and CreateVirtualizationController<T>()); before arity was in the input they shared an id.
        var plain = StableIdInputs.Method(T, "Foo", 0, "System.Void", []);
        var generic = StableIdInputs.Method(T, "Foo", 1, "System.Void", []);

        Assert.NotEqual(plain, generic);
        Assert.Equal("M|0011223344556677|Foo|0|System.Void|", plain);
        Assert.Equal("M|0011223344556677|Foo|1|System.Void|System.Int32,System.String[]",
            StableIdInputs.Method(T, "Foo", 1, "System.Void", ["System.Int32", "System.String[]"]));
    }

    [Fact]
    public void OtherInputs_MatchDoc06Section7()
    {
        Assert.Equal("I|Game.dll", StableIdInputs.Image("Game.dll"));
        Assert.Equal("T|Game.dll|Game.Outer+Inner", StableIdInputs.Type("Game.dll", "Game.Outer+Inner"));
        Assert.Equal("F|0011223344556677|health", StableIdInputs.Field(T, "health"));
    }

    [Fact]
    public void CanonicalName_GenericInstance_UsesTheOpenTypesFullName()
    {
        var listA = new TypeId("aaaaaaaaaaaaaaaa");
        var listB = new TypeId("bbbbbbbbbbbbbbbb");
        var names = new Dictionary<TypeId, string> { [listA] = "A.List`1", [listB] = "B.List`1" };
        var i32 = new TypeRef.Primitive(PrimitiveKind.I32);

        var a = CanonicalTypeRefName.Format(new TypeRef.GenericInstance(listA, [i32]), id => names[id]);
        var b = CanonicalTypeRefName.Format(new TypeRef.GenericInstance(listB, [i32]), id => names[id]);

        Assert.Equal("A.List`1<System.Int32>", a);
        Assert.Equal("B.List`1<System.Int32>", b);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void CanonicalName_EveryCase()
    {
        var game = new TypeId("cccccccccccccccc");
        string Name(TypeId id) => id == game ? "Game.Item" : throw new KeyNotFoundException();
        var item = new TypeRef.Definition(game);

        Assert.Equal("Game.Item", CanonicalTypeRefName.Format(item, Name));
        Assert.Equal("Game.Item[]", CanonicalTypeRefName.Format(new TypeRef.SzArray(item), Name));
        Assert.Equal("Game.Item[,]", CanonicalTypeRefName.Format(new TypeRef.MdArray(item, 2), Name));
        Assert.Equal("Game.Item*", CanonicalTypeRefName.Format(new TypeRef.Pointer(item), Name));
        Assert.Equal("Game.Item&", CanonicalTypeRefName.Format(new TypeRef.ByRef(item), Name));
        Assert.Equal("!0", CanonicalTypeRefName.Format(new TypeRef.GenericParameter(0, false, "T"), Name));
        Assert.Equal("!!1", CanonicalTypeRefName.Format(new TypeRef.GenericParameter(1, true, "U"), Name));
        Assert.Equal("<x>", CanonicalTypeRefName.Format(new TypeRef.Opaque("<x>", "why"), Name));
    }

    [Fact]
    public void Disambiguate_KeepsFirst_SuffixesLaterDuplicates_AndSkipsTakenSuffixes()
    {
        var bag = new DiagnosticBag();
        string[] inputs = ["a", "b", "a", "a|#2", "a", "b"];

        var result = StableIdInputs.Disambiguate(inputs, "thing", i => "sym" + i, bag);

        // "a|#2" is a real input, so the second duplicate "a" skips to "#3"; the third to "#4".
        string[] expected = ["a", "b", "a|#3", "a|#2", "a|#4", "b|#2"];
        Assert.Equal(expected, result);
        Assert.Equal(result.Length, result.Distinct(StringComparer.Ordinal).Count());

        var d = Assert.Single(bag);
        Assert.Equal(DiagnosticCodes.DuplicateStableIdInput, d.Code);
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.StartsWith("3 thing(s)", d.Message);
        Assert.Equal("sym2; sym4; sym5", d.Context);
    }

    [Fact]
    public void Disambiguate_NoDuplicates_IsIdentity_AndSilent()
    {
        var bag = new DiagnosticBag();
        string[] inputs = ["a", "b", "c"];

        Assert.Equal(inputs, StableIdInputs.Disambiguate(inputs, "thing", i => "", bag));
        Assert.Empty(bag);
    }

    [Fact]
    public void Assign_EightByteCollision_ExtendsBothTo12Bytes_AndReportsIL2201()
    {
        // A hasher whose first 8 bytes are identical for "x" and "y" but whose later bytes differ.
        static byte[] Hasher(string s)
        {
            var real = SHA256.HashData(Encoding.UTF8.GetBytes(s));
            if (s is "x" or "y")
            {
                Array.Clear(real, 0, 8);
            }

            return real;
        }

        var bag = new DiagnosticBag();
        var ids = StableIdAssigner.Assign(["x", "y", "z"], bag, Hasher);

        Assert.Equal(24, ids["x"].Length);
        Assert.Equal(24, ids["y"].Length);
        Assert.Equal(16, ids["z"].Length);
        Assert.NotEqual(ids["x"], ids["y"]);
        Assert.StartsWith("0000000000000000", ids["x"]);

        var d = Assert.Single(bag);
        Assert.Equal(DiagnosticCodes.StableIdCollision, d.Code);
        Assert.Equal(Severity.Info, d.Severity);
    }

    [Fact]
    public void Assign_Default_IsFirst8BytesOfSha256_LowercaseHex()
    {
        var ids = StableIdAssigner.Assign(["T|Game.dll|Game.Player"], new DiagnosticBag());
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("T|Game.dll|Game.Player")).AsSpan(0, 8));
        Assert.Equal(expected, ids["T|Game.dll|Game.Player"]);
    }
}
