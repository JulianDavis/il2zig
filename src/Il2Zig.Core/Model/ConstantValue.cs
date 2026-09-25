namespace Il2Zig.Core.Model;

/// <summary>
/// A compile-time constant: a literal field's value (C# <c>const</c>, enum members) or a parameter's
/// default. Typed rather than <c>object?</c> so <c>symbols.json</c> round-trips losslessly, including
/// <c>ulong</c> values above <see cref="long.MaxValue"/>.
/// </summary>
public abstract record ConstantValue
{
    private ConstantValue()
    {
    }

    /// <summary>A signed integer (<c>sbyte</c> through <c>long</c>).</summary>
    public sealed record Int(long Value) : ConstantValue;

    /// <summary>An unsigned integer (<c>byte</c> through <c>ulong</c>).</summary>
    public sealed record UInt(ulong Value) : ConstantValue;

    /// <summary>A <c>float</c> or <c>double</c>.</summary>
    public sealed record Float(double Value) : ConstantValue;

    public sealed record Bool(bool Value) : ConstantValue;

    /// <summary>A C# <c>char</c>: one UTF-16 code unit.</summary>
    public sealed record Char(char Value) : ConstantValue;

    public sealed record String(string Value) : ConstantValue;

    /// <summary>The <c>null</c> reference (a reference-typed default parameter value, or a
    /// <c>const string</c> declared <c>null</c>). On a value-type or generic-parameter parameter it
    /// means <c>= default</c>: ECMA-335 encodes that as a null-reference constant, and the metadata
    /// carries no data for it (<c>dataIndex</c> -1).</summary>
    public sealed record Null : ConstantValue;
}
