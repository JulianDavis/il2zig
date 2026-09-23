namespace Il2Zig.Core.Resolve;

/// <summary>
/// A concrete, closed generic method instantiation IL2CPP actually compiled (doc 05 §7.2). Resolving
/// these — joining <c>MetadataRegistration.methodSpecs</c> through <c>genericMethodTable</c> to
/// <c>CodeRegistration.genericMethodPointers</c> — is an M5 feature ("High-value output... but an
/// M5 feature, not M2"), explicitly out of scope for this milestone (task brief: "Out of scope: ...
/// B-9 (adjustor thunks/generics)"). This type exists only so <see cref="ResolvedImage.GenericInstances"/>
/// matches doc 03 §3.3's sketch of the type's shape; it is always empty in M2.
/// </summary>
public sealed record GenericMethodInstance(int MethodDefinitionIndex, ulong CodeVa);
