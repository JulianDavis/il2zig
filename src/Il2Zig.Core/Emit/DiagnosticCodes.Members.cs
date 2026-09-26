namespace Il2Zig.Core.Emit;

/// <summary><c>IL2330</c>–<c>IL2349</c>: the Zig emitter's member track — method wrappers, the
/// <c>M</c> namespace, <c>klassOf</c>, C# signatures (M4). Owned by that track. One <see cref="Zig.EmitLog"/>
/// entry per code per run (doc 03 §4.1), reported through <see cref="Zig.EmitLog.ToDiagnostics"/>.</summary>
public static partial class DiagnosticCodes
{
    /// <summary><c>Info</c>. A method's signature could not be rendered by <see cref="Zig.ZigTypeExprs"/>
    /// for either a parameter or the return (doc 07 §5, "wrong is worse than missing"): no call
    /// wrapper and no <c>M</c> entry are emitted, only a one-line <c>//</c> comment inside <c>M</c>
    /// naming the method and the reason.</summary>
    public const string MethodSignatureUnrepresentable = "IL2330";

    /// <summary><c>Info</c>. How many emitted call wrappers take a required, non-optional
    /// <c>method: *const il2cpp.MethodInfo</c> (doc 07 §5.4, <see cref="Model.MethodSymbol.RequiresRealMethodInfo"/>).</summary>
    public const string MethodRequiresRealMethodInfoSummary = "IL2331";

    /// <summary><c>Info</c>. How many methods have no code (<see cref="Model.MethodSymbol.Rva"/> is
    /// <see langword="null"/>) and so get an <c>il2cpp.NoCode(...)</c> <c>M</c> entry and no wrapper,
    /// broken down by reason (abstract, interface method, internal call, generic method definition,
    /// no code in this build).</summary>
    public const string MethodNoCodeSummary = "IL2332";

    /// <summary><c>Info</c>. How many parameters were renamed by <see cref="Zig.ParameterNames"/> —
    /// empty/unusable source name, or a shadowing/duplicate name made unique with a trailing
    /// <c>_</c> or <c>argN</c> fallback.</summary>
    public const string ParameterRenamed = "IL2333";
}
