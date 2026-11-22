using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>
/// E-6, E-10 (doc 07 §5): the <c>M</c> namespace and the call wrappers, for one <see cref="TypeSymbol"/>
/// whose <see cref="TypeSymbol.Emit"/> is <see cref="Emission.Full"/>.
/// </summary>
/// <remarks>
/// <para><b>Method ordering</b> (doc 07 §9): by <c>(Kind, EmitName, Token)</c>, all ordinal/numeric —
/// <see cref="MethodKind"/>'s declared enum order groups constructors before ordinary methods before
/// accessors before operators, which reads better than pure alphabetical and is still totally
/// deterministic given a fixed model.</para>
/// <para><b>M-entry formatting.</b> Every <c>M</c> entry's <c>fn (...)</c> parameter list is written
/// one parameter per line with a trailing comma, matching doc 07 §5.3's examples, because Zig's
/// formatter treats a trailing comma as "keep this multi-line" (verified against the pinned Zig
/// 0.16.0: <c>zig fmt</c> never collapses a trailing-comma parameter list, and never auto-wraps one
/// that lacks one, however long the line) — so this format is stable under <c>zig fmt --check</c>
/// regardless of parameter count. The call wrapper's own signature is written on one line, matching
/// doc 07 §5.1's example, for the same reason: <c>zig fmt</c> does not reflow it based on width, so
/// there is no risk of a spurious diff either way, and the one-line form is what actually reads well
/// on hover.</para>
/// </remarks>
public static class MethodEmitter
{
    public static void Emit(MemberScope scope, ZigSourceWriter w, EmitContext ctx, EmitLog log)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);

        var methods = scope.Type.Methods
            .Select(ctx.Method)
            .OrderBy(m => m.Kind)
            .ThenBy(m => m.EmitName ?? m.Name, StringComparer.Ordinal)
            .ThenBy(m => m.Token)
            .ToImmutableArray();

        var plans = methods.Select(m => Plan(m, scope, ctx, log)).ToImmutableArray();

        w.Line();
        w.Doc("Addresses and hooks for every method on this type (doc 07 §5.3).");
        if (plans.Length == 0)
        {
            // zig fmt collapses an empty struct body to one line; an empty multi-line `struct {\n};`
            // would fail `zig fmt --check` even though it compiles (doc 07 §9's determinism/format
            // requirement, not just style).
            w.Line("pub const M = struct {};");
        }
        else
        {
            using (w.Block("pub const M = struct {", "};"))
            {
                var first = true;
                foreach (var plan in plans)
                {
                    if (!first)
                    {
                        w.Line();
                    }

                    first = false;
                    WriteMEntry(plan, w, ctx);
                }
            }
        }

        foreach (var plan in plans)
        {
            if (plan.Kind != PlanKind.Wrapper)
            {
                continue;
            }

            w.Line();
            WriteWrapper(plan, w, ctx);
        }
    }

    // ---------------------------------------------------------------------------- planning

    private enum PlanKind
    {
        Wrapper,
        NoCode,
        Unrepresentable,
    }

    private sealed record ParamPlan(string Name, string ZigType, string? Note);

    private sealed record MethodPlan(
        MethodSymbol Method,
        PlanKind Kind,
        string EmitName,
        bool IsStatic,
        ParamPlan? Self,
        ImmutableArray<ParamPlan> Parameters,
        string? ReturnType,
        string? ReturnNote,
        string? UnrepresentableReason,
        string? NoCodeReason);

    private static MethodPlan Plan(MethodSymbol method, MemberScope scope, EmitContext ctx, EmitLog log)
    {
        var emitName = EmitContext.Ident(method.EmitName ?? throw new InvalidOperationException(
            $"method {method.Name} on {scope.Type.FullName} has no EmitName: run NamingPass before emitting"));

        var isStatic = method.Kind == MethodKind.StaticConstructor || (method.Attributes & MethodAttributes.Static) != 0;

        var returnExpr = ZigTypeExprs.Of(method.ReturnType, TypePosition.Return, ctx, scope.Type.Id);
        var paramNames = ParameterNames.Assign(method, scope, ctx);

        var paramPlans = ImmutableArray.CreateBuilder<ParamPlan>(method.Parameters.Length);
        string? firstBadReason = returnExpr.IsRepresentable ? null : $"return type not representable ({returnExpr.Note})";

        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var p = method.Parameters[i];
            var expr = ZigTypeExprs.Of(p.Type, TypePosition.Parameter, ctx, scope.Type.Id);
            if (!expr.IsRepresentable && firstBadReason is null)
            {
                firstBadReason = $"parameter '{paramNames[i]}' not representable ({expr.Note})";
            }

            paramPlans.Add(new ParamPlan(paramNames[i], expr.Text ?? "?", expr.Note));
        }

        if (firstBadReason is not null)
        {
            log.Count(
                DiagnosticCodes.MethodSignatureUnrepresentable,
                Diagnostics.Severity.Info,
                "methods skipped: signature not representable",
                $"{scope.Type.FullName}.{method.Name}: {firstBadReason}");

            return new MethodPlan(method, PlanKind.Unrepresentable, emitName, isStatic, null, [], null, null, firstBadReason, null);
        }

        ParamPlan? self = isStatic ? null : new ParamPlan("self", "*Self", null);

        if (method.Rva is null)
        {
            var reason = NoCodeReason(method, ctx);
            log.Count(DiagnosticCodes.MethodNoCodeSummary, Diagnostics.Severity.Info, "methods with no code (NoCode)", $"{scope.Type.FullName}.{method.Name}: {reason}");
            return new MethodPlan(method, PlanKind.NoCode, emitName, isStatic, self, paramPlans.ToImmutable(), returnExpr.Text, returnExpr.Note, null, reason);
        }

        if (method.RequiresRealMethodInfo)
        {
            log.Count(DiagnosticCodes.MethodRequiresRealMethodInfoSummary, Diagnostics.Severity.Info, "wrappers requiring a real MethodInfo*", $"{scope.Type.FullName}.{method.Name}");
        }

        return new MethodPlan(method, PlanKind.Wrapper, emitName, isStatic, self, paramPlans.ToImmutable(), returnExpr.Text, returnExpr.Note, null, null);
    }

    private static string NoCodeReason(MethodSymbol method, EmitContext ctx)
    {
        if (ctx.TryType(method.DeclaringType)?.Kind == TypeKind.Interface)
        {
            return "interface method";
        }

        if ((method.Attributes & MethodAttributes.Abstract) != 0)
        {
            return "abstract";
        }

        if ((method.ImplAttributes & MethodImplAttributes.InternalCall) != 0)
        {
            return "internal call";
        }

        if (method.GenericParameters.Length > 0)
        {
            return "generic method definition";
        }

        return "no code in this build";
    }

    // ---------------------------------------------------------------------------- M entries

    private static void WriteMEntry(MethodPlan plan, ZigSourceWriter w, EmitContext ctx)
    {
        if (plan.Kind == PlanKind.Unrepresentable)
        {
            w.Comment($"{plan.EmitName}: not emitted — {plan.UnrepresentableReason}");
            return;
        }

        WriteDoc(plan, w, ctx);

        if (plan.Kind == PlanKind.NoCode)
        {
            w.Line($"pub const {plan.EmitName} = il2cpp.NoCode(\"{ZigStrings.Escape(plan.NoCodeReason!)}\");");
            return;
        }

        var rva = plan.Method.Rva!.Value.ToString("X8", CultureInfo.InvariantCulture);
        w.Line($"pub const {plan.EmitName} = il2cpp.Method(0x{rva}, fn (");
        if (plan.Self is { } self)
        {
            w.Line($"    {self.Name}: {self.ZigType},");
        }

        foreach (var p in plan.Parameters)
        {
            w.Line($"    {EmitContext.Ident(p.Name)}: {p.ZigType},");
        }

        w.Line("    method: ?*const il2cpp.MethodInfo,");
        w.Line($") callconv(.c) {plan.ReturnType});");
    }

    // ---------------------------------------------------------------------------- wrappers

    private static void WriteWrapper(MethodPlan plan, ZigSourceWriter w, EmitContext ctx)
    {
        WriteDoc(plan, w, ctx);

        var parts = new List<string>();
        if (plan.Self is { } self)
        {
            parts.Add($"{self.Name}: {self.ZigType}");
        }

        foreach (var p in plan.Parameters)
        {
            parts.Add($"{EmitContext.Ident(p.Name)}: {p.ZigType}");
        }

        var trailingIsRequired = plan.Method.RequiresRealMethodInfo;
        if (trailingIsRequired)
        {
            parts.Add("method: *const il2cpp.MethodInfo");
        }

        var signature = $"pub inline fn {plan.EmitName}({string.Join(", ", parts)}) {plan.ReturnType} {{";
        w.Line(signature);
        w.Line("    return M." + ZigIdentifiers.ForMemberAccess(plan.EmitName) + ".ptr()(" + string.Join(", ", CallArgs(plan)) + ");");
        w.Line("}");
    }

    private static IEnumerable<string> CallArgs(MethodPlan plan)
    {
        if (plan.Self is not null)
        {
            yield return "self";
        }

        foreach (var p in plan.Parameters)
        {
            yield return EmitContext.Ident(p.Name);
        }

        yield return plan.Method.RequiresRealMethodInfo ? "method" : "null";
    }

    // ---------------------------------------------------------------------------- doc comments

    private static void WriteDoc(MethodPlan plan, ZigSourceWriter w, EmitContext ctx)
    {
        var method = plan.Method;
        var declaringType = ctx.Type(method.DeclaringType);
        var image = ctx.Image(declaringType.Image).Name;

        w.Doc($"`{CSharpSignatures.OfMethod(method, ctx)}`");

        var warnings = new List<string>();
        if (plan.ReturnNote is { } rn)
        {
            warnings.Add($"⚠ return type: {rn}");
        }

        foreach (var p in plan.Parameters)
        {
            if (p.Note is { } note)
            {
                warnings.Add($"⚠ parameter `{p.Name}`: {note}");
            }
        }

        if (method.RequiresRealMethodInfo)
        {
            warnings.Add("⚠ Shared generic code — `method` must be a real `MethodInfo*`, not null. " +
                          $"Get one with `il2cpp.methodFromName(klassOf(), \"{ZigStrings.Escape(method.Name)}\", " +
                          $"{method.Parameters.Length.ToString(CultureInfo.InvariantCulture)})`.");
        }

        if (plan.Kind == PlanKind.NoCode)
        {
            warnings.Add($"⚠ No code — {plan.NoCodeReason}. `.ptr()`/`.hook()` are compile errors.");
        }

        if (warnings.Count > 0)
        {
            w.Doc();
            foreach (var line in warnings)
            {
                w.Doc(line);
            }
        }

        w.Doc();
        w.Doc($"`{declaringType.FullName}` · {image}");

        if (plan.Kind == PlanKind.NoCode)
        {
            w.Doc($"no code · token `0x{method.Token:X8}`" + SlotSuffix(method));
        }
        else
        {
            w.Doc($"RVA `0x{method.Rva!.Value:X8}` · token `0x{method.Token:X8}`" + SlotSuffix(method) + AdjustorSuffix(method));
        }
    }

    private static string SlotSuffix(MethodSymbol method) =>
        method.VTableSlot >= 0 ? $" · slot {method.VTableSlot.ToString(CultureInfo.InvariantCulture)}" : "";

    private static string AdjustorSuffix(MethodSymbol method) =>
        method.AdjustorThunkRva is { } a ? $" · adjustor `0x{a:X8}`" : "";
}
