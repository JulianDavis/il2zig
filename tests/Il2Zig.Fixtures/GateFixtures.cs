using static Il2Zig.Fixtures.FixtureRefs;

namespace Il2Zig.Fixtures;

/// <summary>
/// The fixtures <c>scripts/compile-gate.ps1 -Fixtures</c> runs the real <c>il2zig generate</c> over
/// (doc 11 §3: "for each fixture and sample game"). Each one is written out as a game directory by
/// <c>tests/Il2Zig.FixtureForge</c>, generated into a project, and put through <c>zig fmt --check
/// gen</c>, a zero-warning <c>zig build</c> and <c>zig build verify</c>.
/// </summary>
/// <remarks>
/// The set is small on purpose: each fixture exists to push one family of emitter paths through the
/// real compiler (doc 11 §3), not to re-test what the unit tests already pin down. <c>hostile-names</c>
/// is the non-negotiable one — doc 11 §3 requires identifier escaping to be exercised through the
/// real compiler, not just a unit test.
/// </remarks>
public static class GateFixtures
{
    /// <summary>Every gate fixture by directory name. <paramref name="hostileNames"/> is doc 11 §5's
    /// corpus (<c>tests/data/nasty-names.txt</c>), passed in rather than read here so this library
    /// never has to locate the repository on disk.</summary>
    public static IReadOnlyList<(string Name, Func<Fixture> Build)> All(IReadOnlyList<string> hostileNames) =>
    [
        ("basic", Basic),
        ("shapes", Shapes),
        ("hostile-names", () => HostileNames(hostileNames)),
    ];

    /// <summary>One class with instance and static fields and methods, and a property. The static
    /// has no storage offset (the forge writes <c>static_fields_size</c> 0), which exercises the
    /// degraded-statics path.</summary>
    public static Fixture Basic() => new FixtureBuilder(schema: "v39")
        .Image("mscorlib.dll", Corlib)
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "Player", t => t
                .Extends("System", "Object")
                .Field("hp", Prim.Int32, offset: 0x10)
                .Field("speed", Prim.Single, offset: 0x14)
                .Field("name", Prim.String, offset: 0x18)
                .StaticField("count", Prim.Int32, offset: 0x0)
                .Method("Hit", Prim.Void, rva: 0x1000, m => m.Param("damage", Prim.Int32))
                .Method("get_Hp", Prim.Int32, rva: 0x1010)
                .Method("Rename", Prim.Boolean, rva: 0x1020, m => m.Param("newName", Prim.String))
                .StaticMethod("Spawn", Ref("Game", "Player"), rva: 0x1030, m => m
                    .Param("x", Prim.Single)
                    .Param("y", Prim.Double))
                .Property("Hp", getMethodName: "get_Hp")))
        .Build();

    /// <summary>Structs, enums, inheritance, nesting, interfaces, cross-type references and
    /// generic definitions (which must degrade to <c>NoCode</c>, not a broken wrapper).</summary>
    /// <remarks>The forge's <c>PeWriter</c> sizes a type as "last field offset + 8", so the struct is
    /// two doubles: 16 bytes, which that rule gets exactly right. A three-float struct would come out
    /// 20 bytes and overlap whatever follows it.</remarks>
    public static Fixture Shapes() => new FixtureBuilder(schema: "v39")
        .Image("mscorlib.dll", Corlib)
        .Image("Assembly-CSharp.dll", img => img
            .Type("Game", "Vec2", t => t
                .AsStruct()
                .Field("x", Prim.Double, offset: 0x10)
                .Field("y", Prim.Double, offset: 0x18)
                .Method("Dot", Prim.Double, rva: 0x1000, m => m.Param("other", Ref("Game", "Vec2")))
                .StaticMethod("Lerp", Ref("Game", "Vec2"), rva: 0x1010, m => m
                    .Param("a", Ref("Game", "Vec2"))
                    .Param("b", Ref("Game", "Vec2"))
                    .Param("t", Prim.Single)))
            .Type("Game", "Team", t => t
                .AsEnum(Prim.Int32)
                .Field("value__", Prim.Int32, offset: 0x10))
            .Type("Game", "Entity", t => t
                .Extends("System", "Object")
                .Implements("Game", "IDamageable")
                .Field("position", Ref("Game", "Vec2"), offset: 0x10)
                .Field("team", Ref("Game", "Team"), offset: 0x20)
                .Field("target", Ref("Game", "Entity"), offset: 0x28)
                .Field("handle", Prim.IntPtr, offset: 0x30)
                .Method("MoveTo", Prim.Void, rva: 0x1020, m => m.Param("where", Ref("Game", "Vec2")))
                .Method("GetTeam", Ref("Game", "Team"), rva: 0x1030)
                .Method("Generic", Prim.Void, rva: 0x1040, m => m.AsGenericMethod())
                .NestedType("", "State", n => n
                    .AsEnum(Prim.Byte)
                    .Field("value__", Prim.Byte, offset: 0x10)))
            .Type("Game", "Enemy", t => t
                .Extends("Game", "Entity")
                .Field("aggro", Prim.Single, offset: 0x38)
                .Field("loot", Prim.Object, offset: 0x40)
                .Method("Attack", Prim.Void, rva: 0x1050, m => m
                    .Param("victim", Ref("Game", "Entity"))
                    .Param("amount", Prim.Int64)
                    .Param("crit", Prim.Boolean))
                .StaticMethod("Count", Prim.UInt32, rva: 0x1060))
            .Type("Game", "Box`1", t => t
                .Extends("System", "Object")
                .AsGenericType()
                .Method("Get", Prim.Object, rva: 0x1070)))
        .Build();

    /// <summary>The corlib types every real build has and the model resolves bases against:
    /// without <c>System.Enum</c> every enum's base is unresolved and it is emitted opaque.</summary>
    private static void Corlib(ImageBuilder img) => img
        .Type("System", "Object", _ => { })
        .Type("System", "ValueType", t => t.Extends("System", "Object"))
        .Type("System", "Enum", t => t.Extends("System", "ValueType"));

    /// <summary>Doc 11 §5's corpus as type, field, method and parameter names — every escaping and
    /// collision rule, through the real compiler.</summary>
    public static Fixture HostileNames(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var distinct = names.Distinct(StringComparer.Ordinal).ToList();

        return new FixtureBuilder(schema: "v39")
            .Image("mscorlib.dll", Corlib)
            .Image("Assembly-CSharp.dll", img =>
            {
                var rva = 0x1000;
                foreach (var name in distinct)
                {
                    var self = name;
                    var methodRva = rva;
                    rva += 0x10;
                    img.Type("Hostile", self, t => t
                        .Extends("System", "Object")
                        .Field("value", Prim.Int32, offset: 0x10)
                        .Method("Run", Prim.Void, rva: methodRva, m => m.Param(self, Ref("Hostile", self))));
                }

                img.Type("Hostile", "Holder", t =>
                {
                    t.Extends("System", "Object");
                    var offset = 0x10;
                    foreach (var name in distinct)
                    {
                        t.Field(name, Prim.Int32, offset);
                        offset += 4;
                        t.Method(name, Prim.Int32, rva, m => m.Param(name, Prim.Int32));
                        rva += 0x10;
                    }
                });
            })
            .Build();
    }
}
