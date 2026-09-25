using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-3 (doc 07 §8): reconstructs C# source spelling for doc comments — the line a user reads on hover.
/// </summary>
/// <remarks>
/// <b>SEAM STUB (M4).</b> Owned by the members track, which replaces these bodies with the real
/// printer and its golden test. The type track calls <see cref="OfType"/> and <see cref="OfField"/> and
/// must not depend on their exact text.
/// </remarks>
public static class CSharpSignatures
{
    /// <summary><c>public class PlayerController : MonoBehaviour, IDamageable</c></summary>
    public static string OfType(TypeSymbol type, EmitContext ctx) => type.FullName;

    /// <summary><c>public float health</c></summary>
    public static string OfField(FieldSymbol field, EmitContext ctx) => field.Name;

    /// <summary><c>public void TakeDamage(float amount)</c></summary>
    public static string OfMethod(MethodSymbol method, EmitContext ctx) => method.Name;

    /// <summary>A type as C# spells it at a use site: <c>List&lt;int&gt;</c>, <c>ref int</c>, <c>string[]</c>.</summary>
    public static string TypeName(TypeRef type, EmitContext ctx) => type.ToString();
}
