using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Reads one field's byte offset out of <c>Il2CppMetadataRegistration.fieldOffsets</c>, in whichever
/// shape <see cref="FieldOffsetModeDetector"/> determined (doc 05 §6). Shared by
/// <see cref="ResolvedImage.GetFieldOffset"/> and
/// <see cref="Binary.Discovery.RegistrationValidator"/>'s doc 05 §5.4 check 5, for the same reason
/// <see cref="MethodAddressResolver"/> is shared with check 4: one implementation, not two that can
/// silently drift apart.
/// </summary>
public static class FieldOffsetResolver
{
    /// <param name="typeDefinitionIndex">The type's own index — needed to address
    /// <see cref="FieldOffsetMode.Pointers"/>'s per-type pointer array; ignored in
    /// <see cref="FieldOffsetMode.Values"/> mode, which only needs <paramref name="typeDefinition"/>'s
    /// <c>fieldStart</c>.</param>
    /// <param name="fieldIndexInType">Zero-based index of the field within its declaring type — NOT
    /// the global <c>FieldIndex</c> (this method adds <c>typeDefinition.fieldStart</c> internally
    /// for <see cref="FieldOffsetMode.Values"/>).</param>
    public static int? GetFieldOffset(
        PeImage image,
        int typeDefinitionIndex,
        Il2CppTypeDefinition typeDefinition,
        ulong fieldOffsetsVa,
        FieldOffsetMode mode,
        int fieldIndexInType)
    {
        if (fieldIndexInType < 0 || fieldIndexInType >= typeDefinition.FieldCount)
        {
            return null;
        }

        if (mode == FieldOffsetMode.Pointers)
        {
            var perTypeArrayVa = image.ReadPointer(fieldOffsetsVa + ((ulong)typeDefinitionIndex * 8));
            if (perTypeArrayVa == 0)
            {
                return null; // legitimately empty: this type has no instance fields.
            }

            // A wrong field-offset mode (the caller passed Pointers over data that's actually a flat
            // Values-mode array) reinterprets a small int32 offset pair as a bogus 64-bit "pointer"
            // that doesn't land in any real section — doc 03 §4.3's "degrade, don't die": that is
            // unreadable data, not a crash. RegistrationValidator's check 5 relies on this returning
            // null (uncheckable) rather than throwing, precisely for the deliberately-wrong-mode
            // fixture that exercises this path.
            if (image.SectionContaining(perTypeArrayVa) is null)
            {
                return null;
            }

            return image.Read<int>(perTypeArrayVa + ((ulong)fieldIndexInType * 4));
        }

        var globalFieldIndex = typeDefinition.FieldStart + fieldIndexInType;
        return image.Read<int>(fieldOffsetsVa + ((ulong)globalFieldIndex * 4));
    }
}
