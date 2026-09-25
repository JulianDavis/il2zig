using System.Collections.Immutable;

namespace Il2Zig.Core.Model;

/// <summary>
/// How one symbol points at a type (doc 06 §1.4), including types the filter chose not to emit.
/// Filtering never rewrites these: a <see cref="Definition"/> pointing at a type whose
/// <see cref="TypeSymbol.Emit"/> is <see cref="Emission.None"/> is still a <see cref="Definition"/>,
/// and the emitter degrades it. <see cref="Opaque"/> is only for types the model genuinely could not
/// resolve.
/// </summary>
public abstract record TypeRef
{
    private TypeRef()
    {
    }

    /// <summary>A built-in value type, or <c>void</c>.</summary>
    public sealed record Primitive(PrimitiveKind Kind) : TypeRef;

    /// <summary>A type definition in the model. <c>System.String</c> and <c>System.Object</c> are
    /// definitions, not primitives.</summary>
    public sealed record Definition(TypeId Id) : TypeRef;

    /// <summary>An unmanaged pointer, <c>T*</c>.</summary>
    public sealed record Pointer(TypeRef Pointee) : TypeRef;

    /// <summary>A managed reference, <c>ref</c>/<c>out</c>/<c>in T</c>.</summary>
    public sealed record ByRef(TypeRef Referent) : TypeRef;

    /// <summary>A single-dimensional, zero-based array, <c>T[]</c>.</summary>
    public sealed record SzArray(TypeRef Element) : TypeRef;

    /// <summary>A multi-dimensional array, <c>T[,]</c>.</summary>
    public sealed record MdArray(TypeRef Element, int Rank) : TypeRef;

    /// <summary>A closed or partly open generic instance, <c>List&lt;int&gt;</c>.</summary>
    public sealed record GenericInstance(TypeId Open, ImmutableArray<TypeRef> Arguments) : TypeRef
    {
        public bool Equals(GenericInstance? other) =>
            other is not null && Open == other.Open && Arguments.SequenceEqual(other.Arguments);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Open);
            foreach (var argument in Arguments)
            {
                hash.Add(argument);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>A generic parameter, <c>T</c> (type-level) or <c>TResult</c> (method-level).</summary>
    public sealed record GenericParameter(int Index, bool IsMethodParameter, string Name) : TypeRef;

    /// <summary>A type the model could not resolve (doc 03 §4.2). <paramref name="Reason"/> ends up
    /// in a doc comment: <c>/// (opaque: …) original: System.Reflection.MethodBase</c>.</summary>
    public sealed record Opaque(string OriginalName, string Reason) : TypeRef;
}

/// <summary>The built-in types a <see cref="TypeRef.Primitive"/> can name.</summary>
public enum PrimitiveKind
{
    Void,
    Bool,

    /// <summary>C# <c>char</c>: a UTF-16 code unit.</summary>
    Char,
    I8,
    U8,
    I16,
    U16,
    I32,
    U32,
    I64,
    U64,
    F32,
    F64,

    /// <summary><c>System.IntPtr</c> / <c>nint</c>.</summary>
    IntPtr,

    /// <summary><c>System.UIntPtr</c> / <c>nuint</c>.</summary>
    UIntPtr,
}
