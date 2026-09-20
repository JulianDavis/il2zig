namespace Il2Zig.Fixtures.Layout;

/// <summary>
/// Raw PE32+ format constants for <see cref="Il2Zig.Fixtures.PeWriter"/>. Independently re-typed
/// from the Microsoft PE/COFF spec rather than referencing <c>Il2Zig.Core.Binary.PeFormat</c> — the
/// same "don't let the writer and reader share the one place they could both be wrong" discipline
/// <c>FixtureVerifier.cs</c>'s remarks describe for the metadata half, and the reason
/// <see cref="Il2Zig.Fixtures.PeWriter"/>'s own round-trip tests matter less than the real-game
/// <c>PeImage</c> test (see the task brief's "beware the trap").
/// </summary>
internal static class PeConstants
{
    public const ushort DosSignature = 0x5A4D; // "MZ"
    public const int DosHeaderELfanewOffset = 0x3C;
    public const int DosHeaderSize = 0x40; // no real DOS stub, just enough to be a legal header

    public const uint PeSignature = 0x0000_4550; // "PE\0\0"
    public const ushort MachineAmd64 = 0x8664;
    public const ushort OptionalHeaderMagicPe32Plus = 0x20B;

    /// <summary>IMAGE_FILE_EXECUTABLE_IMAGE | IMAGE_FILE_LARGE_ADDRESS_AWARE | IMAGE_FILE_DLL.</summary>
    public const ushort CoffCharacteristics = 0x0002 | 0x0020 | 0x2000;

    /// <summary>IMAGE_SUBSYSTEM_WINDOWS_CUI — arbitrary but valid; nothing here is ever executed.</summary>
    public const ushort Subsystem = 3;

    public const int CoffHeaderSize = 20;

    /// <summary>Standard 16-entry IMAGE_OPTIONAL_HEADER64 (0x70 fixed fields + 16 × 8-byte directories).</summary>
    public const int OptionalHeaderSize = 0x70 + (16 * 8);

    public const int SectionHeaderSize = 40;

    public const uint ScnCntCode = 0x0000_0020;
    public const uint ScnCntInitializedData = 0x0000_0040;
    public const uint ScnMemExecute = 0x2000_0000;
    public const uint ScnMemRead = 0x4000_0000;
    public const uint ScnMemWrite = 0x8000_0000;

    public const uint TextCharacteristics = ScnCntCode | ScnMemExecute | ScnMemRead;
    public const uint RdataCharacteristics = ScnCntInitializedData | ScnMemRead;
    public const uint DataCharacteristics = ScnCntInitializedData | ScnMemRead | ScnMemWrite;

    public const int ExportDirectorySize = 40;
    public const int Export_Characteristics = 0x00;
    public const int Export_Name = 0x0C;
    public const int Export_Base = 0x10;
    public const int Export_NumberOfFunctions = 0x14;
    public const int Export_NumberOfNames = 0x18;
    public const int Export_AddressOfFunctions = 0x1C;
    public const int Export_AddressOfNames = 0x20;
    public const int Export_AddressOfNameOrdinals = 0x24;

    /// <summary>Every RVA is aligned to this within a section; matches doc 05 §5.2's "every
    /// 8-byte-aligned position" scan assumption for pointer-sized fields.</summary>
    public const uint PointerAlign = 8;

    public const uint SectionAlignment = 0x1000;
    public const uint FileAlignment = 0x200;

    /// <summary>
    /// A default preferred image base in the same neighbourhood as a real 64-bit
    /// <c>GameAssembly.dll</c>'s (doc 05 §5's own worked example uses
    /// <c>0x1810B8A20</c>/<c>0x1810B4160</c>, both under <c>0x180000000</c>).
    /// </summary>
    public const ulong DefaultImageBase = 0x1_8000_0000;
}
