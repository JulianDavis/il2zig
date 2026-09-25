using System.Collections.Immutable;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;

namespace Il2Zig.Tests.Unit.Emit.Json;

/// <summary>
/// I-1's round-trip tests need a real structural comparison: records holding
/// <see cref="ImmutableArray{T}"/> get the compiler-generated <c>Equals</c>, but
/// <see cref="ImmutableArray{T}"/> is a struct wrapping an array reference, so its own
/// <c>Equals</c> compares the wrapped array by reference, not element-by-element -- two
/// independently-built <see cref="SymbolModel"/>s with identical content are never
/// <c>record.Equals</c>-equal. This is a small hand-written deep-equality assertion covering every
/// field of every <c>Model/</c> record reachable from a <see cref="SymbolModel"/>, used instead.
/// </summary>
internal static class SymbolModelDeepEqual
{
    public static void AssertEqual(SymbolModel expected, SymbolModel actual)
    {
        AssertProvenanceEqual(expected.Provenance, actual.Provenance);
        AssertSeqEqual(expected.Images, actual.Images, AssertImageEqual);
        AssertSeqEqual(expected.Types, actual.Types, AssertTypeEqual);
        AssertSeqEqual(expected.Methods, actual.Methods, AssertMethodEqual);
        AssertSeqEqual(expected.Fields, actual.Fields, AssertFieldEqual);
        AssertSeqEqual(expected.GenericInstances, actual.GenericInstances, AssertGenericInstanceEqual);
        AssertSeqEqual(expected.Diagnostics, actual.Diagnostics, AssertDiagnosticEqual);
    }

    private static void AssertProvenanceEqual(Provenance e, Provenance a)
    {
        Assert.Equal(e.ToolVersion, a.ToolVersion);
        Assert.Equal(e.BinarySha256, a.BinarySha256);
        Assert.Equal(e.BinaryFileName, a.BinaryFileName);
        Assert.Equal(e.ImageBase, a.ImageBase);
        Assert.Equal(e.MetadataSha256, a.MetadataSha256);
        Assert.Equal(e.MetadataVersion, a.MetadataVersion);
        Assert.Equal(e.SchemaId, a.SchemaId);
        Assert.Equal(e.DiscoveryStrategy, a.DiscoveryStrategy);
        Assert.Equal(e.Confidence, a.Confidence);
        Assert.Equal(e.GeneratedAtUtc, a.GeneratedAtUtc);
        Assert.Equal(e.CommandLine, a.CommandLine);
    }

    private static void AssertImageEqual(ImageSymbol e, ImageSymbol a)
    {
        Assert.Equal(e.Id, a.Id);
        Assert.Equal(e.Name, a.Name);
        Assert.Equal(e.AssemblyName, a.AssemblyName);
        // ImmutableArray<T>.Equals compares the wrapped array by reference (see this type's
        // remarks), and it implements IEquatable<T>, which xUnit's Assert.Equal prefers over
        // element-wise enumeration -- so a naive Assert.Equal(e.Types, a.Types) would spuriously
        // fail (or spuriously pass, for two different-content arrays that are both non-default).
        // .ToArray() sidesteps that: System.Array has no such IEquatable, so xUnit falls back to
        // element-by-element comparison, which is what's actually wanted here.
        Assert.Equal(e.Types.ToArray(), a.Types.ToArray());
        Assert.Equal(e.Token, a.Token);
    }

    private static void AssertTypeEqual(TypeSymbol e, TypeSymbol a)
    {
        Assert.Equal(e.Id, a.Id);
        Assert.Equal(e.Image, a.Image);
        Assert.Equal(e.Namespace, a.Namespace);
        Assert.Equal(e.Name, a.Name);
        Assert.Equal(e.FullName, a.FullName);
        Assert.Equal(e.FlatName, a.FlatName);
        Assert.Equal(e.DeclaringType, a.DeclaringType);
        AssertTypeRefEqual(e.BaseType, a.BaseType);
        AssertSeqEqual(e.Interfaces, a.Interfaces, AssertTypeRefEqual!);
        Assert.Equal(e.Kind, a.Kind);
        Assert.Equal(e.Flags, a.Flags);
        Assert.Equal(e.Attributes, a.Attributes);
        Assert.Equal(e.InstanceSize, a.InstanceSize);
        Assert.Equal(e.StaticSize, a.StaticSize);
        Assert.Equal(e.Fields.ToArray(), a.Fields.ToArray());
        Assert.Equal(e.Methods.ToArray(), a.Methods.ToArray());
        Assert.Equal(e.NestedTypes.ToArray(), a.NestedTypes.ToArray());
        AssertSeqEqual(e.GenericParameters, a.GenericParameters, AssertGenericParamEqual);
        Assert.Equal(e.Enum?.UnderlyingType, a.Enum?.UnderlyingType);
        Assert.Equal(e.Token, a.Token);
        Assert.Equal(e.Layout, a.Layout);
        Assert.Equal(e.Emit, a.Emit);
    }

    private static void AssertGenericParamEqual(GenericParam e, GenericParam a)
    {
        Assert.Equal(e.Index, a.Index);
        Assert.Equal(e.Name, a.Name);
        Assert.Equal(e.Attributes, a.Attributes);
    }

    private static void AssertFieldEqual(FieldSymbol e, FieldSymbol a)
    {
        Assert.Equal(e.Id, a.Id);
        Assert.Equal(e.DeclaringType, a.DeclaringType);
        Assert.Equal(e.Name, a.Name);
        Assert.Equal(e.EmitName, a.EmitName);
        AssertTypeRefEqual(e.Type, a.Type);
        Assert.Equal(e.Offset, a.Offset);
        Assert.Equal(e.Storage, a.Storage);
        AssertConstantEqual(e.ConstantValue, a.ConstantValue);
        Assert.Equal(e.Attributes, a.Attributes);
        Assert.Equal(e.Token, a.Token);
    }

    private static void AssertMethodEqual(MethodSymbol e, MethodSymbol a)
    {
        Assert.Equal(e.Id, a.Id);
        Assert.Equal(e.DeclaringType, a.DeclaringType);
        Assert.Equal(e.Name, a.Name);
        Assert.Equal(e.EmitName, a.EmitName);
        AssertTypeRefEqual(e.ReturnType, a.ReturnType);
        AssertSeqEqual(e.Parameters, a.Parameters, AssertParamEqual);
        Assert.Equal(e.Kind, a.Kind);
        Assert.Equal(e.Rva, a.Rva);
        Assert.Equal(e.AdjustorThunkRva, a.AdjustorThunkRva);
        Assert.Equal(e.RequiresRealMethodInfo, a.RequiresRealMethodInfo);
        AssertSeqEqual(e.GenericParameters, a.GenericParameters, AssertGenericParamEqual);
        Assert.Equal(e.Attributes, a.Attributes);
        Assert.Equal(e.ImplAttributes, a.ImplAttributes);
        Assert.Equal(e.Token, a.Token);
        Assert.Equal(e.VTableSlot, a.VTableSlot);
    }

    private static void AssertParamEqual(ParamSymbol e, ParamSymbol a)
    {
        Assert.Equal(e.Name, a.Name);
        AssertTypeRefEqual(e.Type, a.Type);
        Assert.Equal(e.Modifier, a.Modifier);
        AssertConstantEqual(e.DefaultValue, a.DefaultValue);
    }

    private static void AssertGenericInstanceEqual(GenericInstanceSymbol e, GenericInstanceSymbol a)
    {
        Assert.Equal(e.Open, a.Open);
        AssertSeqEqual(e.Arguments, a.Arguments, AssertTypeRefEqual!);
        Assert.Equal(e.FlatName, a.FlatName);
    }

    private static void AssertDiagnosticEqual(Diagnostic e, Diagnostic a)
    {
        Assert.Equal(e.Severity, a.Severity);
        Assert.Equal(e.Code, a.Code);
        Assert.Equal(e.Message, a.Message);
        Assert.Equal(e.Context, a.Context);
        Assert.Equal(e.Suggestion, a.Suggestion);
    }

    private static void AssertTypeRefEqual(TypeRef? e, TypeRef? a)
    {
        if (e is null || a is null)
        {
            Assert.Equal(e is null, a is null);
            return;
        }

        Assert.Equal(e.GetType(), a.GetType());
        switch (e, a)
        {
            case (TypeRef.Primitive ep, TypeRef.Primitive ap):
                Assert.Equal(ep.Kind, ap.Kind);
                break;
            case (TypeRef.Definition ed, TypeRef.Definition ad):
                Assert.Equal(ed.Id, ad.Id);
                break;
            case (TypeRef.Pointer ep, TypeRef.Pointer ap):
                AssertTypeRefEqual(ep.Pointee, ap.Pointee);
                break;
            case (TypeRef.ByRef eb, TypeRef.ByRef ab):
                AssertTypeRefEqual(eb.Referent, ab.Referent);
                break;
            case (TypeRef.SzArray ea, TypeRef.SzArray aa):
                AssertTypeRefEqual(ea.Element, aa.Element);
                break;
            case (TypeRef.MdArray ea, TypeRef.MdArray aa):
                AssertTypeRefEqual(ea.Element, aa.Element);
                Assert.Equal(ea.Rank, aa.Rank);
                break;
            case (TypeRef.GenericInstance eg, TypeRef.GenericInstance ag):
                Assert.Equal(eg.Open, ag.Open);
                AssertSeqEqual(eg.Arguments, ag.Arguments, AssertTypeRefEqual!);
                break;
            case (TypeRef.GenericParameter eg, TypeRef.GenericParameter ag):
                Assert.Equal(eg.Index, ag.Index);
                Assert.Equal(eg.IsMethodParameter, ag.IsMethodParameter);
                Assert.Equal(eg.Name, ag.Name);
                break;
            case (TypeRef.Opaque eo, TypeRef.Opaque ao):
                Assert.Equal(eo.OriginalName, ao.OriginalName);
                Assert.Equal(eo.Reason, ao.Reason);
                break;
            default:
                throw new InvalidOperationException($"unhandled TypeRef pair {e.GetType()}/{a.GetType()}");
        }
    }

    private static void AssertConstantEqual(ConstantValue? e, ConstantValue? a)
    {
        if (e is null || a is null)
        {
            Assert.Equal(e is null, a is null);
            return;
        }

        Assert.Equal(e.GetType(), a.GetType());
        switch (e, a)
        {
            case (ConstantValue.Int ei, ConstantValue.Int ai):
                Assert.Equal(ei.Value, ai.Value);
                break;
            case (ConstantValue.UInt eu, ConstantValue.UInt au):
                Assert.Equal(eu.Value, au.Value);
                break;
            case (ConstantValue.Float ef, ConstantValue.Float af):
                Assert.Equal(BitConverter.DoubleToInt64Bits(ef.Value), BitConverter.DoubleToInt64Bits(af.Value)); // bit-exact: NaN, -0.0
                break;
            case (ConstantValue.Bool eb, ConstantValue.Bool ab):
                Assert.Equal(eb.Value, ab.Value);
                break;
            case (ConstantValue.Char ec, ConstantValue.Char ac):
                Assert.Equal(ec.Value, ac.Value);
                break;
            case (ConstantValue.String es, ConstantValue.String @as):
                Assert.Equal(es.Value, @as.Value);
                break;
            case (ConstantValue.Null, ConstantValue.Null):
                break;
            default:
                throw new InvalidOperationException($"unhandled ConstantValue pair {e.GetType()}/{a.GetType()}");
        }
    }

    private static void AssertSeqEqual<T>(ImmutableArray<T> e, ImmutableArray<T> a, Action<T, T> assertItemEqual)
    {
        Assert.Equal(e.Length, a.Length);
        for (var i = 0; i < e.Length; i++)
        {
            assertItemEqual(e[i], a[i]);
        }
    }
}
