using Il2Zig.Core.Emit.Project;

namespace Il2Zig.Tests.Unit.Emit;

public class EmbeddedTemplateSetTests
{
    [Fact]
    public void EveryManifestTemplate_IsEmbeddedAndReadable()
    {
        var set = new EmbeddedTemplateSet();
        foreach (var path in TemplateManifest.Templates)
        {
            var content = set.ReadTemplate(path);
            Assert.False(string.IsNullOrWhiteSpace(content), $"'{path}' embedded but empty");
        }
    }

    [Fact]
    public void EveryRuntimeLibraryFile_IsEmbeddedAndReadable()
    {
        var set = new EmbeddedTemplateSet();
        foreach (var name in TemplateManifest.RuntimeLibraryFiles)
        {
            var content = set.ReadRuntimeLibraryFile(name);
            Assert.False(string.IsNullOrWhiteSpace(content), $"'{name}' embedded but empty");
        }
    }

    [Fact]
    public void BuildZigZon_ContainsAllFourPlaceholders()
    {
        var set = new EmbeddedTemplateSet();
        var zon = set.ReadTemplate("build.zig.zon");

        Assert.Contains(ProjectScaffoldWriter.ProjectNamePlaceholder, zon, StringComparison.Ordinal);
        Assert.Contains(ProjectScaffoldWriter.FingerprintPlaceholder, zon, StringComparison.Ordinal);
        Assert.Contains(ProjectScaffoldWriter.ZhookPathPlaceholder, zon, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildZig_ContainsProjectNameAndProcessNamePlaceholders()
    {
        var set = new EmbeddedTemplateSet();
        var buildZig = set.ReadTemplate("build.zig");

        Assert.Contains(ProjectScaffoldWriter.ProjectNamePlaceholder, buildZig, StringComparison.Ordinal);
        Assert.Contains(ProjectScaffoldWriter.ProcessNamePlaceholder, buildZig, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownPath_ThrowsWithAvailableNamesListed()
    {
        var set = new EmbeddedTemplateSet();
        var ex = Assert.Throws<InvalidOperationException>(() => set.ReadTemplate("does/not/exist.zig"));
        Assert.Contains("no embedded resource found", ex.Message, StringComparison.Ordinal);
    }
}
