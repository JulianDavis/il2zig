using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Emit;

namespace Il2Zig.Tests.Unit.Emit;

/// <summary><see cref="AtomicFile"/>: a failed write never leaves a truncated file at the target, or
/// a temporary file beside it, and never touches a previous file at the target.</summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "il2zig-atomic-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void WriteText(Stream s, string text) => s.Write(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Success_WritesTheWholeFile_AndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "sub", "out.json"); // the directory is created
        var bag = new DiagnosticBag();

        var length = AtomicFile.Write(path, s => WriteText(s, "{\"ok\":true}"), bag);

        Assert.Equal(11, length);
        Assert.Empty(bag);
        Assert.Equal("{\"ok\":true}", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Success_ReplacesAPreviousFile()
    {
        var path = Path.Combine(_dir, "out.json");
        File.WriteAllText(path, "old");

        Assert.NotNull(AtomicFile.Write(path, s => WriteText(s, "new"), new DiagnosticBag()));
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void IoFailureMidWrite_ReportsIL2300_KeepsThePreviousFile_AndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "out.json");
        File.WriteAllText(path, "previous complete file");
        var bag = new DiagnosticBag();

        var length = AtomicFile.Write(path, s =>
        {
            WriteText(s, "{\"half\":");
            throw new IOException("There is not enough space on the disk (simulated).");
        }, bag);

        Assert.Null(length);
        var d = Assert.Single(bag);
        Assert.Equal(DiagnosticCodes.OutputWriteFailed, d.Code);
        Assert.Equal(Severity.Error, d.Severity);
        Assert.False(string.IsNullOrWhiteSpace(d.Suggestion));
        Assert.Equal("previous complete file", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void NoPreviousFile_FailureMidWrite_LeavesNothingAtAll()
    {
        var path = Path.Combine(_dir, "out.json");
        var bag = new DiagnosticBag();

        Assert.Null(AtomicFile.Write(path, s =>
        {
            WriteText(s, "partial");
            throw new IOException("simulated");
        }, bag));

        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void TargetIsADirectory_ReportsIL2300_AndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "out.json");
        Directory.CreateDirectory(path);
        var bag = new DiagnosticBag();

        Assert.Null(AtomicFile.Write(path, s => WriteText(s, "x"), bag));

        Assert.Equal(DiagnosticCodes.OutputWriteFailed, Assert.Single(bag).Code);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void TargetLockedByAnotherHandle_ReportsIL2300_AndKeepsItsContent()
    {
        var path = Path.Combine(_dir, "out.json");
        File.WriteAllText(path, "locked content");
        var bag = new DiagnosticBag();

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(AtomicFile.Write(path, s => WriteText(s, "new"), bag));
        }

        Assert.Equal(DiagnosticCodes.OutputWriteFailed, Assert.Single(bag).Code);
        Assert.Equal("locked content", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void NonIoException_Propagates_ButStillLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "out.json");

        Assert.Throws<InvalidOperationException>(() => AtomicFile.Write(path, s =>
        {
            WriteText(s, "partial");
            throw new InvalidOperationException("a serializer bug");
        }, new DiagnosticBag()));

        Assert.Empty(Directory.GetFiles(_dir));
    }
}
