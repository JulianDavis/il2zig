using Il2Zig.Core.Emit.Project;

namespace Il2Zig.Tests.Unit.Emit;

public class ZhookPathResolverTests
{
    [Fact]
    public void Resolve_SameDriveSiblingDirectories_ReturnsForwardSlashRelativePath()
    {
        var outputDir = @"C:\proj\out";
        var zhookDir = @"C:\proj\zhook";

        var result = ZhookPathResolver.Resolve(outputDir, zhookDir);

        Assert.False(result.Vendored);
        Assert.Equal("../zhook", result.RelativePath);
    }

    [Fact]
    public void Resolve_DeeperNesting_ProducesCorrectAscentCount()
    {
        var outputDir = @"C:\repo\mods\MyMod";
        var zhookDir = @"C:\repo\zhook";

        var result = ZhookPathResolver.Resolve(outputDir, zhookDir);

        Assert.False(result.Vendored);
        Assert.Equal("../../zhook", result.RelativePath);
    }

    [Fact]
    public void Resolve_DifferentDriveRoots_FallsBackToVendoring()
    {
        // Path.GetFullPath/GetPathRoot need no filesystem access, so this is a pure path-string
        // test — it does not require a second drive to actually exist on the test machine.
        var outputDir = @"C:\proj\out";
        var zhookDir = @"D:\tools\zhook";

        var result = ZhookPathResolver.Resolve(outputDir, zhookDir);

        Assert.True(result.Vendored);
        Assert.Null(result.RelativePath);
    }

    [Fact]
    public void Resolve_RelativePathNeverContainsBackslashes()
    {
        var result = ZhookPathResolver.Resolve(@"C:\a\b\c\out", @"C:\a\zhook");
        Assert.False(result.Vendored);
        Assert.DoesNotContain('\\', result.RelativePath!);
    }

    [Fact]
    public void Vendor_CopiesZhookSourceIntoLibZhook_ExcludingVcsAndBuildJunk()
    {
        var zhookDir = Path.Combine(Path.GetTempPath(), "il2zig-zhook-fake-" + Guid.NewGuid());
        var outputDir = Path.Combine(Path.GetTempPath(), "il2zig-out-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(Path.Combine(zhookDir, "src"));
            Directory.CreateDirectory(Path.Combine(zhookDir, ".git"));
            Directory.CreateDirectory(Path.Combine(zhookDir, "zig-out"));
            File.WriteAllText(Path.Combine(zhookDir, "build.zig.zon"), ".{ }");
            File.WriteAllText(Path.Combine(zhookDir, "src", "zhook.zig"), "// zhook");
            File.WriteAllText(Path.Combine(zhookDir, ".git", "HEAD"), "ref: refs/heads/main");
            File.WriteAllText(Path.Combine(zhookDir, "zig-out", "junk.bin"), "binary junk");
            Directory.CreateDirectory(outputDir);

            ZhookPathResolver.Vendor(zhookDir, outputDir);

            var vendored = Path.Combine(outputDir, "lib", "zhook");
            Assert.True(File.Exists(Path.Combine(vendored, "build.zig.zon")));
            Assert.True(File.Exists(Path.Combine(vendored, "src", "zhook.zig")));
            Assert.False(Directory.Exists(Path.Combine(vendored, ".git")));
            Assert.False(Directory.Exists(Path.Combine(vendored, "zig-out")));
        }
        finally
        {
            if (Directory.Exists(zhookDir))
            {
                Directory.Delete(zhookDir, recursive: true);
            }

            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, recursive: true);
            }
        }
    }
}
