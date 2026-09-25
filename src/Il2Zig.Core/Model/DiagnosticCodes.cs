namespace Il2Zig.Core.Model;

/// <summary>
/// Diagnostic codes for stage 4, the symbol model (doc 10 §6: <c>IL2200</c>–<c>IL2299</c>). Split
/// by sub-range across partial files so model building and naming/filtering can add codes without
/// touching each other's file:
/// <list type="bullet">
/// <item><c>IL2200</c>–<c>IL2219</c>: building the model: type resolution, method
/// classification, code addresses, stable ids (<c>DiagnosticCodes.Build.cs</c>).</item>
/// <item><c>IL2220</c>–<c>IL2239</c>: reserved for field layout (offsets, <c>LayoutStatus</c>) and
/// constant/default-value decoding (<c>DiagnosticCodes.Layout.cs</c>, a separate track).</item>
/// <item><c>IL2240</c>–<c>IL2299</c>: naming, filtering and presets, and <c>il2zig.toml</c>
/// (<c>DiagnosticCodes.Select.cs</c>).</item>
/// </list>
/// Every code appears in exactly one place, has a test that triggers it, and, if it is an
/// <c>Error</c> or <c>Degraded</c>, a suggestion line.
/// </summary>
public static partial class DiagnosticCodes;
