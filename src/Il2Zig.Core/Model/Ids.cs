namespace Il2Zig.Core.Model;

// Stable ids (doc 06 §7). Each is a lowercase hex string: 16 characters (the first 8 bytes of a
// SHA-256 over the symbol's name and signature), or 24 characters (12 bytes) for the members of a
// pair that collided at 8 bytes. Derived from names and signatures only, never from indices, tokens
// or RVAs, so a symbol keeps its id across game builds. Compare and sort with ordinal string order;
// that order is the "stable-id order" doc 06 §3.5 uses to break naming ties.

/// <summary>Stable id of an <see cref="ImageSymbol"/>: <c>sha256("I|" + image.Name)</c>.</summary>
public readonly record struct ImageId(string Value)
{
    public override string ToString() => Value;
}

/// <summary>Stable id of a <see cref="TypeSymbol"/>: <c>sha256("T|" + image.Name + "|" + type.FullName)</c>.</summary>
public readonly record struct TypeId(string Value)
{
    public override string ToString() => Value;
}

/// <summary>Stable id of a <see cref="MethodSymbol"/>: <c>sha256("M|" + TypeId + "|" + name + "|"
/// + genericArity + "|" + returnTypeFullName + "|" + paramTypeFullNames joined by ",")</c>. The exact
/// formulas live in <see cref="Build.StableIdInputs"/>, including how duplicate inputs among distinct
/// symbols are disambiguated.</summary>
public readonly record struct MethodId(string Value)
{
    public override string ToString() => Value;
}

/// <summary>Stable id of a <see cref="FieldSymbol"/>: <c>sha256("F|" + TypeId + "|" + field.Name)</c>.</summary>
public readonly record struct FieldId(string Value)
{
    public override string ToString() => Value;
}
