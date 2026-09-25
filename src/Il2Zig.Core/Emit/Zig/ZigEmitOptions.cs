namespace Il2Zig.Core.Emit.Zig;

/// <summary>What the Zig emitter (doc 07) needs beyond the model itself.</summary>
/// <param name="MaxTypesPerShard"><c>--max-decls-per-file</c> (doc 10 §2): how many types go in one
/// <c>gen/types/tNNNN.zig</c> shard (doc 07 §2.1). S-1 measured that shard granularity is not a
/// performance lever, so the default is chosen for diff locality and file count.</param>
/// <param name="RegenerateCommand">The exact command that reproduces this output, for the second line
/// of every file header (doc 07 §3). Taken from <see cref="Model.Provenance.CommandLine"/> when
/// <see langword="null"/>.</param>
public sealed record ZigEmitOptions(int MaxTypesPerShard = 400, string? RegenerateCommand = null)
{
    public static readonly ZigEmitOptions Default = new();
}
