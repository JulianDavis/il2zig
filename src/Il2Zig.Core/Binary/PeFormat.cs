namespace Il2Zig.Core.Binary;

/// <summary>
/// Raw PE32+ format constants shared by <see cref="PeImage"/> (the reader) and anything else in
/// this project that needs to sniff a file's shape without fully parsing it (e.g.
/// <c>Il2Zig.Core.Ingest</c>). Windows x64 only — see
/// <see href="../../../docs/adr/0005-windows-x64-only.md">ADR-0005</see>: there is exactly one
/// container format, so these are plain constants, not a version table.
/// </summary>
/// <remarks>
/// Offsets and sizes are from the Microsoft PE/COFF specification's <c>IMAGE_DOS_HEADER</c>,
/// <c>IMAGE_FILE_HEADER</c>, <c>IMAGE_OPTIONAL_HEADER64</c> and <c>IMAGE_SECTION_HEADER</c> —
/// doc [05 §3](../../../docs/05-binary-analysis.md#3-pe-reader) points at Il2CppDumper's
/// <c>PE.cs</c> as a structural reference; these values match it and the public spec exactly.
/// </remarks>
internal static class PeFormat
{
    /// <summary>"MZ" at offset 0 of every DOS-stub-prefixed PE file.</summary>
    public const ushort DosSignature = 0x5A4D;

    /// <summary>Offset of <c>e_lfanew</c> (i32, the file offset of the PE header) in the DOS header.</summary>
    public const int DosHeaderELfanewOffset = 0x3C;

    /// <summary>The DOS header is always at least this many bytes (enough to read <c>e_lfanew</c>).</summary>
    public const int DosHeaderMinSize = 0x40;

    /// <summary>"PE\0\0" as a little-endian u32.</summary>
    public const uint PeSignature = 0x0000_4550;

    /// <summary>Size of the PE signature (4) + <c>IMAGE_FILE_HEADER</c> (20 bytes).</summary>
    public const int CoffHeaderSize = 4 + 20;

    // IMAGE_FILE_HEADER field offsets, relative to the start of the COFF header (i.e. right after
    // the 4-byte "PE\0\0" signature).
    public const int Coff_Machine = 0x00;
    public const int Coff_NumberOfSections = 0x02;
    public const int Coff_SizeOfOptionalHeader = 0x10;

    /// <summary>IMAGE_FILE_MACHINE_AMD64 — the only machine type ADR-0005 accepts.</summary>
    public const ushort MachineAmd64 = 0x8664;

    /// <summary>PE32+ (the 64-bit optional header shape). Anything else is IL2100.</summary>
    public const ushort OptionalHeaderMagicPe32Plus = 0x20B;

    // IMAGE_OPTIONAL_HEADER64 field offsets, relative to the start of the optional header.
    // There is no BaseOfData field in the 64-bit header (unlike PE32) — ImageBase follows
    // BaseOfCode directly.
    public const int Opt_Magic = 0x00;
    public const int Opt_ImageBase = 0x18;
    public const int Opt_SectionAlignment = 0x20;
    public const int Opt_FileAlignment = 0x24;
    public const int Opt_SizeOfImage = 0x38;
    public const int Opt_SizeOfHeaders = 0x3C;
    public const int Opt_NumberOfRvaAndSizes = 0x6C;
    public const int Opt_DataDirectory = 0x70;

    /// <summary>One <c>IMAGE_DATA_DIRECTORY</c> is a (VirtualAddress:u32, Size:u32) pair.</summary>
    public const int DataDirectoryEntrySize = 8;

    /// <summary><c>DataDirectory[0]</c> is always the export table (doc 05 §3).</summary>
    public const int ExportDirectoryIndex = 0;

    /// <summary><c>IMAGE_SECTION_HEADER</c> is a fixed 40 bytes.</summary>
    public const int SectionHeaderSize = 40;

    public const int Section_Name = 0x00;
    public const int Section_NameLength = 8;
    public const int Section_VirtualSize = 0x08;
    public const int Section_VirtualAddress = 0x0C;
    public const int Section_SizeOfRawData = 0x10;
    public const int Section_PointerToRawData = 0x14;
    public const int Section_Characteristics = 0x24;

    // IMAGE_SCN_* characteristics bits this project reads. The full set is much larger; only the
    // bits doc 05 §3 needs (executable/readable/writable) are named here.
    public const uint ScnCntCode = 0x0000_0020;
    public const uint ScnCntInitializedData = 0x0000_0040;
    public const uint ScnCntUninitializedData = 0x0000_0080;
    public const uint ScnMemExecute = 0x2000_0000;
    public const uint ScnMemRead = 0x4000_0000;
    public const uint ScnMemWrite = 0x8000_0000;

    /// <summary><c>IMAGE_EXPORT_DIRECTORY</c> is a fixed 40 bytes.</summary>
    public const int ExportDirectorySize = 40;

    public const int Export_Name = 0x0C;
    public const int Export_Base = 0x10;
    public const int Export_NumberOfFunctions = 0x14;
    public const int Export_NumberOfNames = 0x18;
    public const int Export_AddressOfFunctions = 0x1C;
    public const int Export_AddressOfNames = 0x20;
    public const int Export_AddressOfNameOrdinals = 0x24;
}
