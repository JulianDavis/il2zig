using System.Reflection;

namespace Il2Zig.Core.Emit.Project;

/// <summary>
/// Reads the template and runtime-library files embedded into this assembly (Il2Zig.Core.csproj's
/// <c>EmbeddedResource</c> items over <c>Il2Zig.Templates/</c> and
/// <c>Il2Zig.Runtime.Zig/lib/il2cpp/</c>) so a single AOT-published binary carries them with no
/// filesystem dependency on the source tree they came from.
///
/// Uses only <see cref="Assembly.GetManifestResourceNames"/> / <see cref="Assembly.GetManifestResourceStream(string)"/>
/// — ordinary, trim/AOT-safe resource access, not the reflection-based binding
/// <c>Directory.Build.props</c>'s <c>IsAotCompatible</c> guards against.
/// </summary>
public sealed class EmbeddedTemplateSet
{
    private readonly string[] _resourceNames;
    private readonly Assembly _assembly;

    public EmbeddedTemplateSet(Assembly? assembly = null)
    {
        _assembly = assembly ?? typeof(EmbeddedTemplateSet).Assembly;
        _resourceNames = _assembly.GetManifestResourceNames();
    }

    /// <summary>Reads a template file's text, given its path as listed in <see cref="TemplateManifest.Templates"/>.</summary>
    public string ReadTemplate(string relativePath) => ReadText("Il2Zig.Templates/", relativePath);

    /// <summary>Reads a runtime-library `.zig` file's text, given its bare filename (e.g. <c>"il2cpp.zig"</c>).</summary>
    public string ReadRuntimeLibraryFile(string fileName) => ReadText("Il2Zig.Runtime/il2cpp/", fileName);

    private string ReadText(string prefix, string suffix)
    {
        var normalizedSuffix = suffix.Replace('\\', '/');
        var match = FindResourceName(prefix, normalizedSuffix);
        using var stream = _assembly.GetManifestResourceStream(match)
            ?? throw new InvalidOperationException($"embedded resource '{match}' has no stream (should be unreachable)");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string FindResourceName(string prefix, string normalizedSuffix)
    {
        // The SDK's directory-separator mangling for files embedded from outside this project's
        // own tree isn't a byte-for-byte contract worth depending on (see EmbeddedTemplateSet's
        // doc comment and TemplateManifest's), so match by suffix on the normalised name rather
        // than reconstructing the exact logical name it produced.
        string? found = null;
        foreach (var name in _resourceNames)
        {
            var normalized = name.Replace('\\', '/');
            if (!normalized.Contains(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (!normalized.EndsWith(normalizedSuffix, StringComparison.Ordinal))
            {
                continue;
            }

            if (found is not null)
            {
                throw new InvalidOperationException(
                    $"ambiguous embedded resource for '{prefix}{normalizedSuffix}': matched both '{found}' and '{name}'");
            }

            found = name;
        }

        return found ?? throw new InvalidOperationException(
            $"no embedded resource found for '{prefix}{normalizedSuffix}'. " +
            $"Available: {string.Join(", ", _resourceNames)}");
    }
}
