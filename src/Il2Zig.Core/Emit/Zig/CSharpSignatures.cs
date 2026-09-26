using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-3 (doc 07 §8): reconstructs C# source spelling for doc comments — the line a user reads on hover.
/// This is the highest-visibility code in the emitter; get it exactly right.
/// </summary>
/// <remarks>
/// Notes on choices not spelled out verbatim in doc 07:
/// <list type="bullet">
/// <item><b>Property accessors print as the property</b> (<c>public float Health { get; }</c> /
/// <c>{ set; }</c>), not as the raw <c>get_Health()</c> method — the emitted Zig member keeps the
/// real <c>get_Health</c> name (doc 07 §5.5), but the doc-comment signature line is meant to read
/// like source, and a bare accessor method is not how anyone would write or read this in C#.</item>
/// <item><b>Interface members</b> print without an access modifier (C# interface members have none)
/// and without <c>abstract</c>/<c>virtual</c> (implicit in an interface); <c>static</c> is kept
/// (C# 8+ static interface members are real).</item>
/// <item><b>Event accessors</b> (<c>add_</c>/<c>remove_</c>) print as ordinary methods — doc 07 does
/// not ask for an event-declaration reconstruction and the metadata does not carry the event's
/// declared type here, so guessing would violate "wrong is worse than missing".</item>
/// </list>
/// </remarks>
public static class CSharpSignatures
{
    private static readonly Dictionary<string, string> BinaryOperators = new(StringComparer.Ordinal)
    {
        ["op_Addition"] = "+",
        ["op_Subtraction"] = "-",
        ["op_Multiply"] = "*",
        ["op_Division"] = "/",
        ["op_Modulus"] = "%",
        ["op_BitwiseAnd"] = "&",
        ["op_BitwiseOr"] = "|",
        ["op_ExclusiveOr"] = "^",
        ["op_LeftShift"] = "<<",
        ["op_RightShift"] = ">>",
        ["op_Equality"] = "==",
        ["op_Inequality"] = "!=",
        ["op_LessThan"] = "<",
        ["op_GreaterThan"] = ">",
        ["op_LessThanOrEqual"] = "<=",
        ["op_GreaterThanOrEqual"] = ">=",
    };

    private static readonly Dictionary<string, string> UnaryOperators = new(StringComparer.Ordinal)
    {
        ["op_UnaryNegation"] = "-",
        ["op_UnaryPlus"] = "+",
        ["op_LogicalNot"] = "!",
        ["op_OnesComplement"] = "~",
        ["op_Increment"] = "++",
        ["op_Decrement"] = "--",
        ["op_True"] = "true",
        ["op_False"] = "false",
    };

    /// <summary><c>public class PlayerController : MonoBehaviour, IDamageable</c></summary>
    public static string OfType(TypeSymbol type, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(ctx);

        var sb = new StringBuilder();
        AppendTypeModifiers(sb, type);

        sb.Append(type.Kind switch
        {
            TypeKind.Class => "class ",
            TypeKind.Struct => "struct ",
            TypeKind.Interface => "interface ",
            TypeKind.Enum => "enum ",
            TypeKind.Delegate => "delegate ",
            _ => "class ",
        });

        if (type.Kind == TypeKind.Delegate)
        {
            var invoke = FindInvoke(type, ctx);
            if (invoke is not null)
            {
                sb.Append(TypeName(invoke.ReturnType, ctx));
                sb.Append(' ');
                sb.Append(SimpleTypeName(type));
                AppendGenericParams(sb, type, ctx);
                AppendParameterList(sb, invoke.Parameters, ctx);
                return sb.ToString();
            }

            // No Invoke found (should not happen for a real delegate type) — name only.
            sb.Append(SimpleTypeName(type));
            AppendGenericParams(sb, type, ctx);
            sb.Append("(...)");
            return sb.ToString();
        }

        sb.Append(SimpleTypeName(type));
        AppendGenericParams(sb, type, ctx);

        if (type.Kind == TypeKind.Enum)
        {
            if (type.Enum is { } e && e.UnderlyingType != PrimitiveKind.I32)
            {
                sb.Append(" : ").Append(PrimitiveKeyword(e.UnderlyingType));
            }

            return sb.ToString();
        }

        var bases = new List<string>();
        if (type.BaseType is { } bt && !(bt is TypeRef.Definition d && IsSystemObjectOrValueType(d.Id, ctx)))
        {
            bases.Add(TypeName(bt, ctx));
        }

        foreach (var iface in type.Interfaces)
        {
            bases.Add(TypeName(iface, ctx));
        }

        if (bases.Count > 0)
        {
            sb.Append(" : ").Append(string.Join(", ", bases));
        }

        return sb.ToString();
    }

    /// <summary><c>public float health</c></summary>
    public static string OfField(FieldSymbol field, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(ctx);

        var sb = new StringBuilder();
        if (FieldVisibility(field.Attributes & FieldAttributes.FieldAccessMask) is { Length: > 0 } fv)
        {
            sb.Append(fv).Append(' ');
        }

        if ((field.Attributes & FieldAttributes.Literal) != 0)
        {
            sb.Append("const ");
        }
        else
        {
            if ((field.Attributes & FieldAttributes.Static) != 0)
            {
                sb.Append("static ");
            }

            if ((field.Attributes & FieldAttributes.InitOnly) != 0)
            {
                sb.Append("readonly ");
            }
        }

        sb.Append(TypeName(field.Type, ctx)).Append(' ').Append(field.Name);

        if (field.ConstantValue is { } cv)
        {
            sb.Append(" = ").Append(FormatConstant(cv, field.Type, ctx));
        }

        return sb.ToString();
    }

    /// <summary><c>public void TakeDamage(float amount)</c></summary>
    public static string OfMethod(MethodSymbol method, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(ctx);

        var declaringType = ctx.TryType(method.DeclaringType);
        var isInterface = declaringType?.Kind == TypeKind.Interface;

        if (method.Kind is MethodKind.Getter or MethodKind.Setter)
        {
            return OfPropertyAccessor(method, ctx, isInterface);
        }

        if (method.Kind == MethodKind.StaticConstructor)
        {
            // C# forbids any access modifier on a static constructor, so this is the one case that
            // never goes through AppendMethodModifiers.
            return "static " + (declaringType is null ? method.Name : SimpleTypeName(declaringType)) + "()";
        }

        // Coordinator review (M4 track B, 94d27f6), item 2c: an explicit interface implementation
        // (`void IDisposable.Dispose()`) is private, final, newslot and virtual in metadata, and its
        // Name is the compiler-synthesised "Namespace.Interface.Member" form — never a valid C#
        // identifier on its own (it contains dots). C# source shows no access modifier at all for
        // these, only the interface-qualified member name.
        var (explicitIface, explicitMember) = SplitExplicitInterfaceMember(method.Name);
        var isExplicitImpl = !isInterface && explicitIface is not null
            && method.Kind is not (MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Operator);

        var sb = new StringBuilder();
        if (isExplicitImpl)
        {
            // no modifier at all
        }
        else if (!isInterface)
        {
            AppendMethodModifiers(sb, method, declaringType, ctx);
        }
        else if ((method.Attributes & MethodAttributes.Static) != 0)
        {
            sb.Append("static ");
        }

        // Golden-test finding (coordinator review item 3): a method whose signature mentions a
        // pointer type anywhere (parameter, by-ref parameter, or return type) requires the `unsafe`
        // modifier in real C# source — the metadata carries no explicit "is this unsafe" bit, so
        // this is derived structurally, the same way "new"/explicit-impl are.
        if (IsUnsafeSignature(method))
        {
            sb.Append("unsafe ");
        }

        if (method.Kind == MethodKind.Constructor)
        {
            sb.Append(declaringType is null ? method.Name : SimpleTypeName(declaringType));
            AppendParameterList(sb, method.Parameters, ctx);
            return sb.ToString();
        }

        if (method.Kind == MethodKind.Operator && method.Name is "op_Implicit" or "op_Explicit")
        {
            sb.Append(method.Name == "op_Implicit" ? "implicit " : "explicit ").Append("operator ");
            sb.Append(TypeName(method.ReturnType, ctx));
            AppendParameterList(sb, method.Parameters, ctx);
            return sb.ToString();
        }

        if (method.Kind == MethodKind.Operator && method.Parameters.Length is 1 or 2)
        {
            var token = method.Parameters.Length == 1 && UnaryOperators.TryGetValue(method.Name, out var u)
                ? u
                : BinaryOperators.GetValueOrDefault(method.Name);

            if (token is not null)
            {
                sb.Append(TypeName(method.ReturnType, ctx)).Append(" operator ").Append(token);
                AppendParameterList(sb, method.Parameters, ctx);
                return sb.ToString();
            }
        }

        sb.Append(TypeName(method.ReturnType, ctx)).Append(' ');
        if (isExplicitImpl)
        {
            sb.Append(explicitIface).Append('.').Append(explicitMember);
        }
        else
        {
            sb.Append(method.Name);
        }

        AppendGenericParams(sb, method.GenericParameters);
        AppendParameterList(sb, method.Parameters, ctx);
        return sb.ToString();
    }

    /// <summary>
    /// Splits a compiler-synthesised explicit-interface-implementation method name
    /// (<c>"System.IDisposable.Dispose"</c>) into the interface's short name (<c>"IDisposable"</c> —
    /// the last dot-separated segment before the member) and the member name (<c>"Dispose"</c>).
    /// Returns <see langword="null"/> for the interface half when <paramref name="rawName"/> has no
    /// dot — every ordinary C# member name (including operators, property/event accessors, and
    /// <c>.ctor</c>/<c>.cctor</c>, which are handled before this is ever consulted).
    /// </summary>
    /// <remarks>
    /// Heuristic, not a model lookup: this only has the raw dotted string to work with, not the
    /// declaring type's resolved <c>Interfaces</c> list, so a namespace that itself contains a `.`-free
    /// segment structure ambiguous with a nested-interface name could misparse. Good enough for a doc
    /// comment (never affects codegen correctness) and matches doc 07 §8's own worked example.
    /// </remarks>
    private static (string? Interface, string Member) SplitExplicitInterfaceMember(string rawName)
    {
        var lastDot = rawName.LastIndexOf('.');
        if (lastDot < 0)
        {
            return (null, rawName);
        }

        var member = rawName[(lastDot + 1)..];
        var beforeLastDot = rawName[..lastDot];
        var secondLastDot = beforeLastDot.LastIndexOf('.');
        var ifaceSimple = secondLastDot < 0 ? beforeLastDot : beforeLastDot[(secondLastDot + 1)..];
        return (ifaceSimple, member);
    }

    /// <summary>A type as C# spells it at a use site: <c>List&lt;int&gt;</c>, <c>ref int</c>, <c>string[]</c>.</summary>
    public static string TypeName(TypeRef type, EmitContext ctx)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(ctx);

        switch (type)
        {
            case TypeRef.Primitive p:
                return PrimitiveKeyword(p.Kind);

            case TypeRef.Definition d:
            {
                if (ctx.TryType(d.Id) is not { } t)
                {
                    return "?";
                }

                // System.String, System.Object and System.Decimal are TypeRef.Definitions, not
                // TypeRef.Primitives (doc 06 §1.4 -- decimal has no dedicated IL opcode/primitive
                // kind, it is an ordinary struct), but all three still get their C# keyword alias
                // like any other primitive (golden-test finding, coordinator review item 3: Redux's
                // IConvertible.ToDecimal prints "decimal", not "Decimal").
                if (EmitContext.IsSystemString(t))
                {
                    return "string";
                }

                if (EmitContext.IsSystemObject(t))
                {
                    return "object";
                }

                if (IsSystemDecimal(t))
                {
                    return "decimal";
                }

                return QualifiedTypeName(t, ctx);
            }

            case TypeRef.Pointer ptr:
                return TypeName(ptr.Pointee, ctx) + "*";

            case TypeRef.ByRef byRef:
                return "ref " + TypeName(byRef.Referent, ctx);

            case TypeRef.SzArray arr:
                return TypeName(arr.Element, ctx) + "[]";

            case TypeRef.MdArray md:
                return TypeName(md.Element, ctx) + "[" + new string(',', Math.Max(md.Rank - 1, 1)) + "]";

            case TypeRef.GenericInstance gi:
            {
                if (ctx.TryType(gi.Open) is not { } open)
                {
                    return "?";
                }

                // Nullable<X> is spelled X? in C# source, like string/object/decimal get their
                // keyword alias above (golden-test gap: Nullable<T>.Box(T? o)).
                if (IsSystemNullable(open) && gi.Arguments.Length == 1)
                {
                    return TypeName(gi.Arguments[0], ctx) + "?";
                }

                return QualifiedGenericName(open, gi.Arguments, ctx);
            }

            case TypeRef.GenericParameter g:
                return g.Name;

            case TypeRef.Opaque o:
                return o.OriginalName;

            default:
                return "?";
        }
    }

    // ---------------------------------------------------------------------------- helpers

    private static string OfPropertyAccessor(MethodSymbol method, EmitContext ctx, bool isInterface)
    {
        var isGetter = method.Kind == MethodKind.Getter;
        var (explicitIface, rawAccessorName) = SplitExplicitInterfaceMember(method.Name);
        var isExplicitImpl = !isInterface && explicitIface is not null;
        var propertyName = rawAccessorName.Length > 4 ? rawAccessorName[4..] : rawAccessorName;
        var propertyType = isGetter
            ? method.ReturnType
            : method.Parameters.Length > 0 ? method.Parameters[^1].Type : method.ReturnType;

        var sb = new StringBuilder();
        if (isExplicitImpl)
        {
            // no modifier at all — same rationale as OfMethod's explicit-interface-implementation case.
        }
        else if (!isInterface)
        {
            AppendMethodModifiers(sb, method, ctx.TryType(method.DeclaringType), ctx);
        }
        else if ((method.Attributes & MethodAttributes.Static) != 0)
        {
            sb.Append("static ");
        }

        sb.Append(TypeName(propertyType, ctx)).Append(' ');
        if (isExplicitImpl)
        {
            sb.Append(explicitIface).Append('.');
        }

        sb.Append(propertyName);
        sb.Append(isGetter ? " { get; }" : " { set; }");
        return sb.ToString();
    }

    private static void AppendTypeModifiers(StringBuilder sb, TypeSymbol type)
    {
        var nested = type.DeclaringType is not null;
        var visibility = type.Attributes & TypeAttributes.VisibilityMask;
        var keyword = nested ? NestedTypeVisibility(visibility) : TopLevelTypeVisibility(visibility);
        if (keyword is { Length: > 0 })
        {
            sb.Append(keyword).Append(' ');
        }

        var isStatic = (type.Flags & TypeFlags.Static) != 0;
        if (isStatic)
        {
            sb.Append("static ");
        }
        else if ((type.Attributes & TypeAttributes.Abstract) != 0 && type.Kind == TypeKind.Class)
        {
            sb.Append("abstract ");
        }
        else if ((type.Attributes & TypeAttributes.Sealed) != 0 && type.Kind == TypeKind.Class)
        {
            sb.Append("sealed ");
        }
    }

    private static void AppendMethodModifiers(StringBuilder sb, MethodSymbol method, TypeSymbol? declaringType, EmitContext ctx)
    {
        var visibility = method.Attributes & MethodAttributes.MemberAccessMask;
        if (MethodVisibility(visibility) is { Length: > 0 } mv)
        {
            sb.Append(mv).Append(' ');
        }

        if ((method.Attributes & MethodAttributes.Static) != 0)
        {
            sb.Append("static ");
            return;
        }

        var isVirtual = (method.Attributes & MethodAttributes.Virtual) != 0;
        var isAbstract = (method.Attributes & MethodAttributes.Abstract) != 0;
        var isNewSlot = (method.Attributes & MethodAttributes.NewSlot) != 0;
        var isFinal = (method.Attributes & MethodAttributes.Final) != 0;

        if (isAbstract)
        {
            // Coordinator review (M4 track B, 94d27f6), item 2c: NewSlot on an abstract method means
            // it takes a fresh vtable slot — i.e. it is not overriding anything. If a same-named,
            // same-arity instance member already exists somewhere up the base-type chain, that fresh
            // slot is C#'s `new` (hiding, not overriding): `public new abstract void Foo();`.
            if (isNewSlot && HidesBaseMember(method, declaringType, ctx))
            {
                sb.Append("new ");
            }

            sb.Append("abstract ");
        }
        else if (isVirtual)
        {
            if (isNewSlot && isFinal)
            {
                // Coordinator review (M4 track B, 94d27f6): Virtual|NewSlot|Final with no Abstract
                // is how the C# compiler emits an *ordinary*, non-virtual method that happens to
                // implicitly implement an interface member (`public void Dispose()` on a type that
                // implements IDisposable) — the CLR requires every interface method to occupy a
                // vtable slot, so the compiler adds these three flags invisibly. C# source has no
                // keyword for this at all; printing "virtual" here would be a lie the user cannot
                // see in their own source. The other three NewSlot/Virtual/Final combinations really
                // are what they say: `virtual` (NewSlot only), `sealed override` (Final only, no
                // NewSlot — reusing the base slot but forbidding further overrides), and `override`
                // (neither — reusing the base slot, still overridable).
            }
            else if (isNewSlot)
            {
                // A first-time `virtual` introduction and a `new virtual` (hiding a same-named base
                // member instead of overriding it) are both NewSlot|Virtual in IL — the only way to
                // tell them apart is whether the base type chain actually declares a same-named,
                // same-arity instance member.
                if (HidesBaseMember(method, declaringType, ctx))
                {
                    sb.Append("new ");
                }

                sb.Append("virtual ");
            }
            else if (isFinal)
            {
                sb.Append("sealed override ");
            }
            else
            {
                sb.Append("override ");
            }
        }
        else if (method.Kind is not (MethodKind.Constructor or MethodKind.StaticConstructor)
            && HidesBaseMember(method, declaringType, ctx))
        {
            // Golden-test finding (coordinator review item 3, UnityEngine.Doodad.Info/StateInfo): an
            // ordinary, non-virtual, non-abstract instance method/accessor that hides a same-named
            // base member needs no vtable slot at all, so it carries none of NewSlot/Virtual/Abstract
            // — "new" is the only signal C# source has here, and it is purely a same-name/arity fact
            // about the base-type chain, not visible in this method's own attributes. Constructors
            // are excluded even though their metadata Name is also literally shared (".ctor") across
            // every type with a base constructor of the same arity — a constructor is never
            // "inherited" or "hidden" in C# at all, so that coincidence means nothing here.
            sb.Append("new ");
        }
    }

    /// <summary>
    /// True when some type in <paramref name="declaringType"/>'s base-type chain declares an
    /// instance member with the same name and parameter count as <paramref name="method"/> — the
    /// signal C# source uses the <c>new</c> keyword for (hiding rather than overriding). A
    /// name/arity match, not full parameter-type equality: good enough to decide whether <c>new</c>
    /// belongs in a doc comment, never used for codegen. Only <see cref="TypeRef.Definition"/> and
    /// <see cref="TypeRef.GenericInstance"/> base types are walked (an unresolved/opaque base type
    /// stops the walk rather than guessing).
    /// </summary>
    private static bool HidesBaseMember(MethodSymbol method, TypeSymbol? declaringType, EmitContext ctx)
    {
        var baseRef = declaringType?.BaseType;
        for (var guard = 0; baseRef is not null && guard < 64; guard++)
        {
            var baseId = baseRef switch
            {
                TypeRef.Definition d => d.Id,
                TypeRef.GenericInstance gi => gi.Open,
                _ => (TypeId?)null,
            };

            if (baseId is not { } id || ctx.TryType(id) is not { } baseType)
            {
                return false;
            }

            foreach (var mid in baseType.Methods)
            {
                var m = ctx.Method(mid);
                if (m.Kind is MethodKind.Constructor or MethodKind.StaticConstructor)
                {
                    continue; // never "hidden"/"inherited" in C#, regardless of name/arity coincidence.
                }

                if (string.Equals(m.Name, method.Name, StringComparison.Ordinal)
                    && m.Parameters.Length == method.Parameters.Length
                    && (m.Attributes & MethodAttributes.Static) == 0)
                {
                    return true;
                }
            }

            baseRef = baseType.BaseType;
        }

        return false;
    }

    private static string? FieldVisibility(FieldAttributes mask) => mask switch
    {
        FieldAttributes.Public => "public",
        FieldAttributes.Private => "private",
        FieldAttributes.Family => "protected",
        FieldAttributes.Assembly => "internal",
        FieldAttributes.FamORAssem => "protected internal",
        FieldAttributes.FamANDAssem => "private protected",
        _ => null, // PrivateScope — no C# equivalent
    };

    private static string? TopLevelTypeVisibility(TypeAttributes mask) => mask switch
    {
        TypeAttributes.Public => "public",
        TypeAttributes.NotPublic => "internal",
        _ => null,
    };

    private static string? NestedTypeVisibility(TypeAttributes mask) => mask switch
    {
        TypeAttributes.NestedPublic => "public",
        TypeAttributes.NestedPrivate => "private",
        TypeAttributes.NestedFamily => "protected",
        TypeAttributes.NestedAssembly => "internal",
        TypeAttributes.NestedFamORAssem => "protected internal",
        TypeAttributes.NestedFamANDAssem => "private protected",
        _ => null,
    };

    private static string? MethodVisibility(MethodAttributes mask) => mask switch
    {
        MethodAttributes.Public => "public",
        MethodAttributes.Private => "private",
        MethodAttributes.Family => "protected",
        MethodAttributes.Assembly => "internal",
        MethodAttributes.FamORAssem => "protected internal",
        MethodAttributes.FamANDAssem => "private protected",
        _ => null,
    };

    private static void AppendParameterList(StringBuilder sb, System.Collections.Immutable.ImmutableArray<ParamSymbol> parameters, EmitContext ctx)
    {
        sb.Append('(');
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            AppendParameter(sb, parameters[i], ctx);
        }

        sb.Append(')');
    }

    private static void AppendParameter(StringBuilder sb, ParamSymbol p, EmitContext ctx)
    {
        var type = p.Type;
        switch (p.Modifier)
        {
            case ParamModifier.Ref:
                sb.Append("ref ");
                if (type is TypeRef.ByRef br)
                {
                    type = br.Referent;
                }

                break;
            case ParamModifier.Out:
                sb.Append("out ");
                if (type is TypeRef.ByRef br2)
                {
                    type = br2.Referent;
                }

                break;
            case ParamModifier.In:
                sb.Append("in ");
                if (type is TypeRef.ByRef br3)
                {
                    type = br3.Referent;
                }

                break;
        }

        sb.Append(TypeName(type, ctx)).Append(' ').Append(p.Name.Length == 0 ? "_" : p.Name);

        if (p.DefaultValue is { } dv)
        {
            sb.Append(" = ").Append(FormatConstant(dv, type, ctx));
        }
    }

    private static string FormatConstant(ConstantValue cv, TypeRef declaredType, EmitContext ctx)
    {
        switch (cv)
        {
            case ConstantValue.Null:
                return IsValueLike(declaredType, ctx) ? "default" : "null";

            case ConstantValue.Bool b:
                return b.Value ? "true" : "false";

            case ConstantValue.Char c:
                return "'" + EscapeChar(c.Value) + "'";

            case ConstantValue.String s:
                return "\"" + EscapeString(s.Value) + "\"";

            case ConstantValue.Float f:
                var isSingle = declaredType is TypeRef.Primitive { Kind: PrimitiveKind.F32 };
                var text = f.Value.ToString("R", CultureInfo.InvariantCulture);
                return isSingle ? text + "f" : text;

            case ConstantValue.Int i:
                return FormatIntegerConstant(i.Value, declaredType, ctx);

            case ConstantValue.UInt u:
                return u.Value.ToString(CultureInfo.InvariantCulture);

            default:
                return "?";
        }
    }

    private static string FormatIntegerConstant(long value, TypeRef declaredType, EmitContext ctx)
    {
        if (declaredType is TypeRef.Definition { Id: var id } && ctx.TryType(id) is { Kind: TypeKind.Enum } enumType)
        {
            foreach (var fid in enumType.Fields)
            {
                var f = ctx.Field(fid);
                if (f.Storage == FieldStorage.Literal && f.ConstantValue is ConstantValue.Int { Value: var mv } && mv == value)
                {
                    return SimpleTypeName(enumType) + "." + f.Name;
                }

                if (f.Storage == FieldStorage.Literal && f.ConstantValue is ConstantValue.UInt { Value: var muv } && unchecked((long)muv) == value)
                {
                    return SimpleTypeName(enumType) + "." + f.Name;
                }
            }

            return "(" + SimpleTypeName(enumType) + ")" + value.ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static bool IsValueLike(TypeRef type, EmitContext ctx) => type switch
    {
        TypeRef.Primitive { Kind: not PrimitiveKind.Void } => true,
        TypeRef.GenericParameter => true,
        TypeRef.Definition d => ctx.TryType(d.Id) is { Kind: TypeKind.Struct or TypeKind.Enum },
        TypeRef.GenericInstance gi => ctx.TryType(gi.Open) is { Kind: TypeKind.Struct },
        _ => false,
    };

    private static string EscapeChar(char c) => c switch
    {
        '\'' => "\\'",
        '\\' => "\\\\",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        '\0' => "\\0",
        < ' ' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
        _ => c.ToString(),
    };

    private static string EscapeString(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            sb.Append(EscapeChar(c) is var esc && esc.Length > 1 ? esc : c switch
            {
                '"' => "\\\"",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    /// <summary>A type declaration's own generic parameters. A type nested in a generic type
    /// re-declares every enclosing type's parameters as its own leading ones (ECMA-335 II.10.7.1),
    /// but C# source declares only the new ones: <c>struct Enumerator</c> inside <c>List&lt;T&gt;</c>,
    /// never <c>struct Enumerator&lt;T&gt;</c>.</summary>
    private static void AppendGenericParams(StringBuilder sb, TypeSymbol type, EmitContext ctx)
    {
        var inherited = InheritedGenericParamCount(type, ctx);
        var own = type.GenericParameters.OrderBy(g => g.Index).Skip(inherited).ToList();
        if (own.Count == 0)
        {
            return;
        }

        sb.Append('<').Append(string.Join(", ", own.Select(g => g.Name))).Append('>');
    }

    private static int InheritedGenericParamCount(TypeSymbol type, EmitContext ctx) =>
        type.DeclaringType is { } declId && ctx.TryType(declId) is { } declaring
            ? declaring.GenericParameters.Length
            : 0;

    private static void AppendGenericParams(StringBuilder sb, ImmutableArray<GenericParam> gps)
    {
        if (gps.Length == 0)
        {
            return;
        }

        sb.Append('<').Append(string.Join(", ", gps.OrderBy(g => g.Index).Select(g => g.Name))).Append('>');
    }

    /// <summary>The type's simple declared name: nested-type marker stripped from <see cref="TypeSymbol.Name"/>
    /// is not needed (<c>Name</c> is already the simple name), but the generic arity backtick is.</summary>
    private static string SimpleTypeName(TypeSymbol type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick];
    }

    /// <summary>A type name as used at a reference site: nested types qualified with their declaring
    /// type (<c>Outer.Inner</c>), per doc 07 §8's table.</summary>
    private static string QualifiedTypeName(TypeSymbol type, EmitContext ctx)
    {
        var name = SimpleTypeName(type);
        if (type.DeclaringType is not { } declId || ctx.TryType(declId) is not { } declaring)
        {
            return name;
        }

        return QualifiedTypeName(declaring, ctx) + "." + name;
    }

    /// <summary>A generic instance as used at a reference site, with each type argument printed on
    /// the segment whose type declared that parameter: a nested type's leading arguments belong to
    /// its enclosing types (see <see cref="AppendGenericParams(StringBuilder, TypeSymbol, EmitContext)"/>),
    /// so <c>List`1+Enumerator</c> instantiated with <c>[T]</c> is <c>List&lt;T&gt;.Enumerator</c>,
    /// not <c>List.Enumerator&lt;T&gt;</c>.</summary>
    private static string QualifiedGenericName(TypeSymbol type, ImmutableArray<TypeRef> args, EmitContext ctx)
    {
        var prefix = string.Empty;
        var inherited = 0;
        if (type.DeclaringType is { } declId && ctx.TryType(declId) is { } declaring)
        {
            inherited = Math.Min(declaring.GenericParameters.Length, args.Length);
            prefix = QualifiedGenericName(declaring, args[..inherited], ctx) + ".";
        }

        var name = prefix + SimpleTypeName(type);
        var own = args[inherited..];
        return own.Length == 0 ? name : name + "<" + string.Join(", ", own.Select(a => TypeName(a, ctx))) + ">";
    }

    /// <summary>True when <paramref name="method"/>'s return type or any parameter type mentions a
    /// pointer anywhere (through a <c>ref</c>/<c>out</c>/<c>in</c> wrapper too) — the C# source-level
    /// signal for the <c>unsafe</c> modifier. Structural, not a metadata flag: IL/metadata has no
    /// "this member is unsafe" bit of its own.</summary>
    private static bool IsUnsafeSignature(MethodSymbol method) =>
        ContainsPointer(method.ReturnType) || method.Parameters.Any(p => ContainsPointer(p.Type));

    private static bool ContainsPointer(TypeRef type) => type switch
    {
        TypeRef.Pointer => true,
        TypeRef.ByRef byRef => ContainsPointer(byRef.Referent),
        _ => false,
    };

    private static bool IsSystemDecimal(TypeSymbol t) =>
        t.Namespace == "System" && t.Name == "Decimal" && t.DeclaringType is null;

    private static bool IsSystemNullable(TypeSymbol t) =>
        t.Namespace == "System" && t.Name == "Nullable`1" && t.DeclaringType is null;

    private static bool IsSystemObjectOrValueType(TypeId id, EmitContext ctx) =>
        ctx.TryType(id) is { } t && t.DeclaringType is null &&
        t.Namespace == "System" && t.Name is "Object" or "ValueType" or "Enum";

    private static MethodSymbol? FindInvoke(TypeSymbol type, EmitContext ctx)
    {
        foreach (var mid in type.Methods)
        {
            var m = ctx.Method(mid);
            if (m.Name == "Invoke")
            {
                return m;
            }
        }

        return null;
    }

    /// <summary>C# keyword alias for a primitive (doc 07 §8): <c>int</c>, <c>string</c>… <see cref="PrimitiveKind.Void"/>
    /// is <c>void</c>, valid at a return-type use site (not a field/parameter, but this printer does
    /// not distinguish — a void field/parameter cannot occur in valid IL).</summary>
    private static string PrimitiveKeyword(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Void => "void",
        PrimitiveKind.Bool => "bool",
        PrimitiveKind.Char => "char",
        PrimitiveKind.I8 => "sbyte",
        PrimitiveKind.U8 => "byte",
        PrimitiveKind.I16 => "short",
        PrimitiveKind.U16 => "ushort",
        PrimitiveKind.I32 => "int",
        PrimitiveKind.U32 => "uint",
        PrimitiveKind.I64 => "long",
        PrimitiveKind.U64 => "ulong",
        PrimitiveKind.F32 => "float",
        PrimitiveKind.F64 => "double",
        PrimitiveKind.IntPtr => "nint",
        PrimitiveKind.UIntPtr => "nuint",
        _ => "object",
    };
}
