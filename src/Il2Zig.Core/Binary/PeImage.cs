using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Il2Zig.Core.Diagnostics;

namespace Il2Zig.Core.Binary;

/// <summary>
/// A parsed PE32+ x64 image — <c>GameAssembly.dll</c>. The concrete, only container format this
/// project ever reads (doc 03 §3.2, <see href="../../../docs/adr/0005-windows-x64-only.md">ADR-0005</see>);
/// there is deliberately no <c>IBinaryImage</c> interface. Surface matches
/// [doc 05 §3](../../../docs/05-binary-analysis.md#3-pe-reader) exactly.
/// </summary>
/// <remarks>
/// <para>
/// <b>Memory-mapped, not loaded.</b> The file is opened with <see cref="MemoryMappedFile"/> and
/// read on demand through a single view accessor (doc 03 §6) — a 93 MB <c>GameAssembly.dll</c>
/// must not become 93 MB of managed heap. <see cref="Slice"/> and <see cref="Read{T}"/> allocate
/// only the bytes actually requested, copying out of the mapped view rather than exposing it
/// directly: a true zero-copy <see cref="ReadOnlySpan{T}"/> over unmanaged memory needs pointer
/// types, which need <c>&lt;AllowUnsafeBlocks&gt;</c> — a csproj edit outside this task's owned
/// paths (see the task brief's "do not touch" list). <see cref="MemoryMappedViewAccessor"/>'s
/// generic <c>Read&lt;T&gt;</c>/<c>ReadArray&lt;T&gt;</c> give everything this class needs without it.
/// </para>
/// <para>
/// <b>The zero-filled tail (doc 05 §3, doc 03 §4.3).</b> A section's <c>VirtualSize</c> can exceed
/// its <c>SizeOfRawData</c> — the file simply doesn't contain bytes for the remainder; the loader
/// zero-fills them at load time. Naively computing
/// <c>fileOffset = section.RawOffset + (va - section.Va)</c> for an address past the raw data
/// produces a number that is still a valid offset *somewhere else in the file* — typically the
/// start of the next section's raw bytes — which is exactly the "plausible garbage" doc 03 §4.3
/// warns about. Every read path in this class (<see cref="Read{T}"/>, <see cref="Slice"/>,
/// <see cref="ReadPointer"/>) checks this: reads fully backed by raw file data take a fast,
/// allocation-free path straight through <see cref="MemoryMappedViewAccessor"/>; anything that
/// straddles or lands entirely in the tail falls back to <see cref="ReadZeroPadded"/>, which reads
/// only the portion actually backed by raw file bytes and leaves the rest at its default (zero)
/// value. <see cref="TryMapVaToFileOffset"/> is stricter: an address in the zero-filled tail has no
/// real file offset, so it returns <see langword="false"/> rather than inventing one.
/// </para>
/// <para>
/// <b>Section raw ranges are validated once, at <see cref="Load"/> time.</b> A section whose
/// <c>[RawOffset, RawOffset+RawSize)</c> extends past end-of-file fails the load with
/// <c>IL2100</c>, naming the section. Without that check, a truncated or hand-corrupted file would
/// let a read land past EOF: the mapped view is page-rounded, so a read just past EOF within the
/// final page reads as zero (indistinguishable from a legitimate zero-filled tail — silent
/// plausible-garbage), while a read further out throws a raw, undiagnosed
/// <see cref="ArgumentException"/> out of the accessor instead of a <see cref="Diagnostic"/>.
/// Coordinator review finding 2.
/// </para>
/// </remarks>
public sealed class PeImage : IDisposable
{
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _accessor;

    private PeImage(
        MemoryMappedFile file,
        MemoryMappedViewAccessor accessor,
        ulong imageBase,
        IReadOnlyList<PeSection> sections,
        uint exportDirectoryRva,
        uint exportDirectorySize)
    {
        _file = file;
        _accessor = accessor;
        ImageBase = imageBase;
        Sections = sections;
        _exportDirectoryRva = exportDirectoryRva;
        _exportDirectorySize = exportDirectorySize;
        Exports = ReadExports();
    }

    /// <summary>The image's preferred base VA from the optional header. ASLR moves the real one at
    /// runtime; every VA this class produces or accepts is relative to this preferred base, exactly
    /// as the file's own pointer fields are (doc 05 §4).</summary>
    public ulong ImageBase { get; }

    /// <summary>Every section header, in file order.</summary>
    public IReadOnlyList<PeSection> Sections { get; }

    /// <summary>Exported symbol name → VA (not RVA) — the <c>il2cpp_*</c> API, and the occasional
    /// <c>g_CodeRegistration</c>/<c>g_MetadataRegistration</c> on an unstripped build (doc 05 §5.1).</summary>
    public IReadOnlyDictionary<string, ulong> Exports { get; }

    /// <summary>
    /// Opens and parses <paramref name="path"/>. Memory-maps the file rather than reading it whole
    /// (doc 03 §6); the returned <see cref="PeImage"/> owns that mapping until disposed.
    /// </summary>
    /// <remarks>
    /// Doc 05 §2/§3: anything that isn't a well-formed PE32+ x64 image fails immediately with
    /// <c>IL2100</c> rather than being half-parsed — the DOS/PE signatures, the machine type and the
    /// optional-header magic are all checked before a single <see cref="PeSection"/> is built.
    /// <c>IL2100</c> is raised from exactly one place, <see cref="Fail"/>, below.
    /// </remarks>
    public static Result<PeImage> Load(string path)
    {
        var bag = new DiagnosticBag();
        FileStream? stream = null;
        MemoryMappedFile? file = null;
        MemoryMappedViewAccessor? accessor = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var fileLength = stream.Length;
            if (fileLength < PeFormat.DosHeaderMinSize)
            {
                Fail(bag, path, $"file is only {fileLength} bytes — too short to contain a DOS header");
                return Result.Failure<PeImage>(bag);
            }

            file = MemoryMappedFile.CreateFromFile(stream, mapName: null, capacity: 0,
                MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
            stream = null; // ownership transferred to `file`
            accessor = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            var dos = ReadBytes(accessor, 0, PeFormat.DosHeaderMinSize);
            var dosSig = BitConverter.ToUInt16(dos, 0);
            if (dosSig != PeFormat.DosSignature)
            {
                Fail(bag, path, $"missing DOS signature 'MZ' (read 0x{dosSig:X4})");
                return Result.Failure<PeImage>(bag);
            }

            var eLfanew = BitConverter.ToInt32(dos, PeFormat.DosHeaderELfanewOffset);
            if (eLfanew < 0 || eLfanew + PeFormat.CoffHeaderSize > fileLength)
            {
                Fail(bag, path, $"e_lfanew (0x{eLfanew:X}) points outside the file");
                return Result.Failure<PeImage>(bag);
            }

            var coff = ReadBytes(accessor, eLfanew, PeFormat.CoffHeaderSize);
            var peSig = BitConverter.ToUInt32(coff, 0);
            if (peSig != PeFormat.PeSignature)
            {
                Fail(bag, path, $"missing PE signature (read 0x{peSig:X8})");
                return Result.Failure<PeImage>(bag);
            }

            var machine = BitConverter.ToUInt16(coff, 4 + PeFormat.Coff_Machine);
            if (machine != PeFormat.MachineAmd64)
            {
                Fail(bag, path, $"machine type 0x{machine:X4} is not IMAGE_FILE_MACHINE_AMD64 (0x8664) — x86, ARM and ARM64 images are out of scope");
                return Result.Failure<PeImage>(bag);
            }

            var numberOfSections = BitConverter.ToUInt16(coff, 4 + PeFormat.Coff_NumberOfSections);
            var sizeOfOptionalHeader = BitConverter.ToUInt16(coff, 4 + PeFormat.Coff_SizeOfOptionalHeader);
            var optionalHeaderStart = eLfanew + PeFormat.CoffHeaderSize;
            if (sizeOfOptionalHeader < PeFormat.Opt_DataDirectory + PeFormat.DataDirectoryEntrySize
                || optionalHeaderStart + sizeOfOptionalHeader > fileLength)
            {
                Fail(bag, path, $"optional header size {sizeOfOptionalHeader} is too small or runs past end of file");
                return Result.Failure<PeImage>(bag);
            }

            var optional = ReadBytes(accessor, optionalHeaderStart, sizeOfOptionalHeader);
            var magic = BitConverter.ToUInt16(optional, PeFormat.Opt_Magic);
            if (magic != PeFormat.OptionalHeaderMagicPe32Plus)
            {
                Fail(bag, path, $"optional header magic 0x{magic:X4} is not PE32+ (0x20B) — 32-bit (PE32, 0x10B) images are out of scope");
                return Result.Failure<PeImage>(bag);
            }

            var imageBase = BitConverter.ToUInt64(optional, PeFormat.Opt_ImageBase);
            var exportDirEntryOffset = PeFormat.Opt_DataDirectory + (PeFormat.ExportDirectoryIndex * PeFormat.DataDirectoryEntrySize);
            var exportDirRva = exportDirEntryOffset + PeFormat.DataDirectoryEntrySize <= optional.Length
                ? BitConverter.ToUInt32(optional, exportDirEntryOffset)
                : 0u;
            var exportDirSize = exportDirEntryOffset + PeFormat.DataDirectoryEntrySize <= optional.Length
                ? BitConverter.ToUInt32(optional, exportDirEntryOffset + 4)
                : 0u;

            var sectionTableStart = optionalHeaderStart + sizeOfOptionalHeader;
            var sectionTableSize = numberOfSections * PeFormat.SectionHeaderSize;
            if (sectionTableStart + sectionTableSize > fileLength)
            {
                Fail(bag, path, $"section table ({numberOfSections} entries) runs past end of file");
                return Result.Failure<PeImage>(bag);
            }

            var sectionTable = ReadBytes(accessor, sectionTableStart, sectionTableSize);
            var sections = new List<PeSection>(numberOfSections);
            for (var i = 0; i < numberOfSections; i++)
            {
                var b = i * PeFormat.SectionHeaderSize;
                var nameBytes = sectionTable.AsSpan(b + PeFormat.Section_Name, PeFormat.Section_NameLength);
                var nameLength = nameBytes.IndexOf((byte)0);
                var name = Encoding.ASCII.GetString(nameLength < 0 ? nameBytes : nameBytes[..nameLength]);
                var virtualSize = BitConverter.ToUInt32(sectionTable, b + PeFormat.Section_VirtualSize);
                var virtualAddress = BitConverter.ToUInt32(sectionTable, b + PeFormat.Section_VirtualAddress);
                var rawSize = BitConverter.ToUInt32(sectionTable, b + PeFormat.Section_SizeOfRawData);
                var rawOffset = BitConverter.ToUInt32(sectionTable, b + PeFormat.Section_PointerToRawData);
                var characteristics = BitConverter.ToUInt32(sectionTable, b + PeFormat.Section_Characteristics);
                sections.Add(new PeSection(name, imageBase + virtualAddress, virtualSize, rawOffset, rawSize, characteristics));
            }

            // Coordinator review finding 2: a section whose declared raw range runs past end of
            // file must fail the load loudly, not be silently accepted — see this class's remarks.
            foreach (var section in sections)
            {
                if (section.RawSize > 0 && section.RawOffset + section.RawSize > fileLength)
                {
                    Fail(bag, path,
                        $"section '{section.Name}' raw data [0x{section.RawOffset:X}, 0x{section.RawOffset + section.RawSize:X}) exceeds file length {fileLength} bytes — the file is likely truncated or corrupted");
                    return Result.Failure<PeImage>(bag);
                }
            }

            var image = new PeImage(file, accessor, imageBase, sections, exportDirRva, exportDirSize);
            file = null;
            accessor = null;
            return Result.Success(image, bag);
        }
        catch (IOException ex)
        {
            Fail(bag, path, ex.Message);
            return Result.Failure<PeImage>(bag);
        }
        catch (UnauthorizedAccessException ex)
        {
            Fail(bag, path, ex.Message);
            return Result.Failure<PeImage>(bag);
        }
        finally
        {
            accessor?.Dispose();
            file?.Dispose();
            stream?.Dispose();
        }
    }

    // DataDirectory[0], captured by the constructor before ReadExports() (also called from the
    // constructor) needs them.
    private readonly uint _exportDirectoryRva;
    private readonly uint _exportDirectorySize;

    private static void Fail(DiagnosticBag bag, string path, string detail) =>
        bag.Add(Severity.Error, "IL2100", $"'{path}' is not a PE32+ x64 image: {detail}",
            suggestion: "il2zig only supports Windows x64 IL2CPP builds (ADR-0005); confirm GameAssembly.dll matches the game's architecture.");

    /// <summary>The section whose <c>[Va, Va+VirtualSize)</c> range contains <paramref name="va"/>, or
    /// <see langword="null"/> if none does.</summary>
    /// <remarks>
    /// Indexed <c>for</c>, not <c>foreach</c>, deliberately: <see cref="Sections"/>'s declared type
    /// is the interface <see cref="IReadOnlyList{T}"/>, and a <c>foreach</c> over an interface-typed
    /// reference to a <see cref="List{T}"/> boxes its struct enumerator on every call — a real,
    /// measured contributor to the per-read allocation coordinator review finding 1 identified on
    /// this method's caller (<see cref="Read{T}"/>, called millions of times by doc 05 §5.2's
    /// discovery scan). The indexer avoids any enumerator at all.
    /// </remarks>
    public PeSection? SectionContaining(ulong va)
    {
        for (var i = 0; i < Sections.Count; i++)
        {
            var section = Sections[i];
            if (va >= section.Va && va - section.Va < section.VirtualSize)
            {
                return section;
            }
        }

        return null;
    }

    private PeSection FindSectionOrThrow(ulong va) =>
        SectionContaining(va)
        ?? throw new ArgumentOutOfRangeException(nameof(va), $"VA 0x{va:X} is not within any section of this image");

    /// <summary>True if <paramref name="va"/> falls in a section with <c>IMAGE_SCN_MEM_EXECUTE</c>
    /// set — the <c>.text</c>-equivalent (doc 05 §3).</summary>
    public bool IsInExecutableSection(ulong va) =>
        SectionContaining(va) is { } s && (s.Characteristics & PeFormat.ScnMemExecute) != 0;

    /// <summary>
    /// True if <paramref name="va"/> falls in a mapped, non-executable section —
    /// <c>.data</c>/<c>.rdata</c>/<c>.bss</c>-equivalents (doc 05 §3: "discovery leans on this").
    /// A section counts as data if it carries initialized or uninitialized data and is not also
    /// marked executable (a section can carry both <c>CNT_CODE</c> and data flags; that combination
    /// is treated as code, not data, since discovery's whole point is separating the two).
    /// </summary>
    public bool IsInDataSection(ulong va)
    {
        if (SectionContaining(va) is not { } s)
        {
            return false;
        }

        if ((s.Characteristics & PeFormat.ScnMemExecute) != 0)
        {
            return false;
        }

        return (s.Characteristics & (PeFormat.ScnCntInitializedData | PeFormat.ScnCntUninitializedData)) != 0;
    }

    /// <summary>Maps a VA to its file offset. False for a VA outside every section, and for a VA in
    /// a section's zero-filled tail (doc 05 §3) — there is no real file offset for the latter, so
    /// this deliberately does not invent one (see this class's remarks).</summary>
    public bool TryMapVaToFileOffset(ulong va, out long offset)
    {
        if (SectionContaining(va) is { } section)
        {
            var delta = va - section.Va;
            if (delta < section.RawSize)
            {
                offset = section.RawOffset + (long)delta;
                return true;
            }
        }

        offset = 0;
        return false;
    }

    /// <summary>Maps a raw file offset back to the VA of the section whose raw data contains it.</summary>
    public bool TryMapFileOffsetToVa(long offset, out ulong va)
    {
        foreach (var section in Sections)
        {
            if (offset >= section.RawOffset && offset - section.RawOffset < section.RawSize)
            {
                va = section.Va + (ulong)(offset - section.RawOffset);
                return true;
            }
        }

        va = 0;
        return false;
    }

    /// <summary>Reads an unmanaged value of type <typeparamref name="T"/> at <paramref name="va"/>.
    /// Bytes past a section's raw data (the zero-filled tail) read as zero — see this class's
    /// remarks.</summary>
    /// <remarks>
    /// Coordinator review finding 1: the original implementation always went through
    /// <see cref="ReadZeroPadded"/>, which allocates a scratch <c>byte[]</c> on every call —
    /// measured at 72 bytes/call, gigabytes of churn over doc 05 §5.2's millions-of-reads discovery
    /// scan, which explicitly says "do not allocate per candidate". The fast path below covers the
    /// overwhelming common case — a read fully backed by raw file data — via
    /// <see cref="MemoryMappedViewAccessor.Read{T}(long, out T)"/>, which is allocation-free and
    /// needs no <c>unsafe</c>/<c>AllowUnsafeBlocks</c>. Only a read that straddles or lands entirely
    /// in the zero-filled tail falls back to <see cref="ReadZeroPadded"/>.
    /// </remarks>
    public T Read<T>(ulong va) where T : unmanaged
    {
        var section = FindSectionOrThrow(va);
        var size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        var deltaStart = va - section.Va;

        if (deltaStart + (ulong)size <= section.RawSize)
        {
            _accessor.Read(section.RawOffset + (long)deltaStart, out T value);
            return value;
        }

        Span<byte> buffer = stackalloc byte[size];
        ReadZeroPadded(section, deltaStart, buffer);
        return MemoryMarshal.Read<T>(buffer);
    }

    /// <summary>Reads an 8-byte pointer at <paramref name="va"/> — pointers are always 8 bytes
    /// (ADR-0005; there is no 32-bit target).</summary>
    public ulong ReadPointer(ulong va) => Read<ulong>(va);

    /// <summary>
    /// Returns a copy of <paramref name="len"/> bytes starting at <paramref name="va"/>. Not a
    /// zero-copy view over the mapped file (see this class's remarks on why); still bounded by what
    /// the caller actually asks for, so this does not reintroduce "map the whole file into managed
    /// memory".
    /// </summary>
    public ReadOnlySpan<byte> Slice(ulong va, int len)
    {
        var section = FindSectionOrThrow(va);
        var deltaStart = va - section.Va;
        var buffer = new byte[len];

        if (deltaStart + (ulong)len <= section.RawSize)
        {
            // Fast path: read straight into the caller-visible buffer, no scratch copy.
            _accessor.ReadArray(section.RawOffset + (long)deltaStart, buffer, 0, len);
            return buffer;
        }

        ReadZeroPadded(section, deltaStart, buffer);
        return buffer;
    }

    /// <summary>
    /// Fills <paramref name="dest"/> starting <paramref name="deltaStart"/> bytes into
    /// <paramref name="section"/>, reading only the prefix backed by that section's raw file data
    /// and leaving the remainder at its default value of zero — the zero-filled-tail rule this
    /// class's remarks describe. Callers that haven't already resolved <paramref name="va"/> to a
    /// section (there are none left after coordinator review finding 1's fast paths, but the
    /// contract stands) should throw via <see cref="FindSectionOrThrow"/> first, exactly as
    /// <see cref="Read{T}"/>/<see cref="Slice"/> now do — doc 03 §4.3 wants a genuinely invalid
    /// address loud, not silently zeroed.
    /// </summary>
    private void ReadZeroPadded(PeSection section, ulong deltaStart, Span<byte> dest)
    {
        dest.Clear();
        var rawAvailable = deltaStart >= section.RawSize ? 0L : (long)(section.RawSize - deltaStart);
        var toRead = (int)Math.Min(dest.Length, rawAvailable);
        if (toRead <= 0)
        {
            return; // entirely in the zero-filled tail; `dest` is already zeroed.
        }

        var fileOffset = section.RawOffset + (long)deltaStart;
        var raw = new byte[toRead];
        _accessor.ReadArray(fileOffset, raw, 0, toRead);
        raw.AsSpan().CopyTo(dest);
    }

    private static byte[] ReadBytes(MemoryMappedViewAccessor accessor, long position, int length)
    {
        var buffer = new byte[length];
        accessor.ReadArray(position, buffer, 0, length);
        return buffer;
    }

    /// <summary>
    /// Parses <c>IMAGE_EXPORT_DIRECTORY</c> (DataDirectory[0]) via this instance's own
    /// section-aware <see cref="Read{T}"/>/<see cref="Slice"/> — run once, from the constructor,
    /// after <see cref="Sections"/> is already populated, so the zero-tail-safe read path is
    /// available rather than duplicating raw-offset arithmetic a second time.
    /// </summary>
    private Dictionary<string, ulong> ReadExports()
    {
        var exports = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (_exportDirectoryRva == 0 || _exportDirectorySize < PeFormat.ExportDirectorySize)
        {
            return exports;
        }

        var dirVa = ImageBase + _exportDirectoryRva;
        var numberOfNames = Read<uint>(dirVa + PeFormat.Export_NumberOfNames);
        var addressOfFunctions = ImageBase + Read<uint>(dirVa + PeFormat.Export_AddressOfFunctions);
        var addressOfNames = ImageBase + Read<uint>(dirVa + PeFormat.Export_AddressOfNames);
        var addressOfNameOrdinals = ImageBase + Read<uint>(dirVa + PeFormat.Export_AddressOfNameOrdinals);

        for (var i = 0u; i < numberOfNames; i++)
        {
            var nameRva = Read<uint>(addressOfNames + (i * 4));
            var ordinal = Read<ushort>(addressOfNameOrdinals + (i * 2));
            var funcRva = Read<uint>(addressOfFunctions + ((uint)ordinal * 4));

            // Coordinator review finding 4: a function RVA landing inside the export directory
            // itself (DataDirectory[0]'s own [rva, rva+size) range) is not a code address at all —
            // per the PE spec's forwarder convention it's the offset of a NUL-terminated forwarder
            // string like "NTDLL.RtlAllocateHeap". Mapping it as ImageBase+funcRva would silently
            // hand back a plausible-looking .rdata address, which is exactly what doc 05 §5.1's
            // g_CodeRegistration export lookup must never be fed. Skipped rather than exposed
            // distinctly: an IL2CPP-built GameAssembly.dll doesn't forward exports, so nothing in
            // this project's scope needs the forwarded name, and a smaller Exports dictionary that
            // is always a real address is the safer default.
            if (funcRva >= _exportDirectoryRva && funcRva < _exportDirectoryRva + _exportDirectorySize)
            {
                continue;
            }

            var name = ReadCString(ImageBase + nameRva);
            exports[name] = ImageBase + funcRva;
        }

        return exports;
    }

    /// <summary>
    /// Reads a NUL-terminated UTF-8 string starting at <paramref name="va"/>. Used internally for
    /// export names; exposed publicly (M2) because doc 05 §5.2/§7's discovery and method-resolution
    /// code need it too — <c>Il2CppImageDefinition.nameIndex</c>-equivalent module names on the
    /// binary side (<c>Il2CppCodeGenModule.moduleName</c>) are C strings in the image, not indices
    /// into a metadata string blob.
    /// </summary>
    public string ReadCString(ulong va)
    {
        // Export names are short; grow in small fixed steps rather than reading byte-by-byte.
        const int chunk = 64;
        var bytes = new List<byte>(chunk);
        var offset = 0;
        while (true)
        {
            var span = Slice(va + (ulong)offset, chunk);
            var nul = span.IndexOf((byte)0);
            if (nul >= 0)
            {
                bytes.AddRange(span[..nul]);
                break;
            }

            bytes.AddRange(span);
            offset += chunk;
            if (offset > 4096)
            {
                break; // runaway guard: no real export name is this long.
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    public void Dispose()
    {
        _accessor.Dispose();
        _file.Dispose();
    }
}

/// <summary>One PE section header's fields, resolved to a VA (doc 05 §3).</summary>
/// <param name="Name">e.g. <c>.text</c>, <c>.rdata</c>, <c>.data</c>.</param>
/// <param name="Va">Section start, already added to <see cref="PeImage.ImageBase"/>.</param>
/// <param name="VirtualSize">Size of the address-space range this section occupies. May exceed
/// <paramref name="RawSize"/> — the remainder is the zero-filled tail (doc 05 §3).</param>
/// <param name="RawOffset">File offset of the section's raw data.</param>
/// <param name="RawSize">Size of the section's raw data on disk.</param>
/// <param name="Characteristics">Raw <c>IMAGE_SECTION_HEADER.Characteristics</c> flags.</param>
public sealed record PeSection(
    string Name,
    ulong Va,
    uint VirtualSize,
    long RawOffset,
    uint RawSize,
    uint Characteristics)
{
    public bool IsExecutable => (Characteristics & PeFormat.ScnMemExecute) != 0;
    public bool IsWritable => (Characteristics & PeFormat.ScnMemWrite) != 0;
    public bool IsReadable => (Characteristics & PeFormat.ScnMemRead) != 0;
}
