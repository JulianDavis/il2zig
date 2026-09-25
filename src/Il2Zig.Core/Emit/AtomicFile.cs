using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Emit;

/// <summary>
/// Writes one output file so that a reader only ever sees the old file or the complete new one,
/// never a truncated one (doc 10 §7.4's "write to a temp, then swap", for a single file). The
/// content goes to a temporary file in the target's own directory, is flushed to disk, and then
/// replaces the target with one rename. The temp file is in the same directory so the rename never
/// crosses volumes.
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="path"/> through <paramref name="write"/>, creating its directory if
    /// needed. Returns the number of bytes written, or <see langword="null"/> after adding
    /// <see cref="DiagnosticCodes.OutputWriteFailed"/> to <paramref name="bag"/> when an I/O or
    /// access error occurs. In every outcome, including an exception from <paramref name="write"/>
    /// that is not an I/O error (which propagates), a previous file at <paramref name="path"/> is
    /// either replaced whole or left exactly as it was, and the temporary file is deleted.
    /// </summary>
    public static long? Write(string path, Action<Stream> write, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(bag);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? throw new ArgumentException($"'{path}' has no directory", nameof(path));
        var temp = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var renamed = false;

        try
        {
            Directory.CreateDirectory(directory);

            long length;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1 << 16))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
                length = stream.Length;
            }

            File.Move(temp, fullPath, overwrite: true);
            renamed = true;
            return length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bag.Add(
                Severity.Error,
                DiagnosticCodes.OutputWriteFailed,
                $"could not write '{fullPath}': {ex.Message}",
                context: fullPath,
                suggestion: "check that the path names a file (not a directory) in a writable location, that the disk has space, "
                    + "and that no other process has the file open. Any previous file at this path was left as it was.");
            return null;
        }
        finally
        {
            if (!renamed)
            {
                TryDelete(temp);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the write has already failed and been reported; a leftover dot-prefixed
            // .tmp file next to the target is the worst case.
        }
    }
}
