using Il2Zig.Core.Model;

namespace Il2Zig.Core.Emit.Zig;

/// <summary>Where a type's members are being written, for the member emitter.</summary>
/// <param name="Type">The type whose container is open.</param>
/// <param name="Form">How that type is emitted; decides <c>self</c>'s type and what else exists.</param>
/// <param name="FileScopeNames">Every container-level name declared at the top of the shard file that
/// holds this type (its import aliases, <see cref="EmitContext.ShardFileScopeNames"/>, and every type
/// identifier in the shard, unquoted). Zig rejects a parameter or local that shadows any of them.</param>
public sealed record MemberScope(TypeSymbol Type, ZigTypeForm Form, IReadOnlySet<string> FileScopeNames);

/// <summary>
/// E-6, E-7 and E-10 (doc 07 §5, §6): everything inside an emitted type's container that is not layout
/// — the <c>M</c> namespace, the call wrappers and <c>klassOf</c>.
/// </summary>
/// <remarks>
/// <para>Contract with the type emitter (<see cref="ZigEmitter"/>): the type emitter opens the
/// container, writes its doc comment, <c>const Self = @This();</c>, the layout (header, <c>fields</c>,
/// <c>Fields</c>, <c>Boxed</c>, enum members) and the metadata constants (<c>image_name</c> …
/// <c>instance_size</c>, doc 07 §4.1), then calls <see cref="Emit"/> once at the container's inner
/// indentation, then closes the container. Nothing else in the type emitter writes a method, an
/// <c>M</c> entry or <c>klassOf</c>, and nothing here writes layout. Called for every form except
/// <see cref="ZigTypeForm.NotEmitted"/>, and only writes methods when the type's
/// <see cref="TypeSymbol.Emit"/> is <see cref="Emission.Full"/>; <c>klassOf</c> is written for every
/// emitted type.</para>
/// <para>May be called concurrently for different types; must not keep state between calls — every
/// piece of this (<see cref="MethodEmitter"/>, <see cref="KlassOfEmitter"/>, <see cref="ParameterNames"/>,
/// <see cref="CSharpSignatures"/>) is a pure function of its arguments, with no static mutable state,
/// so shards can render in parallel (doc 07 §10).</para>
/// </remarks>
public static class MemberEmitter
{
    public static void Emit(MemberScope scope, ZigSourceWriter w, EmitContext ctx, EmitLog log)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(log);

        if (scope.Type.Emit == Emission.Full)
        {
            MethodEmitter.Emit(scope, w, ctx, log);
        }

        KlassOfEmitter.Emit(scope.Type, w, ctx);
    }
}
