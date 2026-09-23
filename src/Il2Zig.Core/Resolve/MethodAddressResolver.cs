using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Doc 05 §7: <c>ResolvedImage.GetMethodVa</c>'s actual implementation, factored out so both
/// <see cref="ResolvedImage"/> (the public, per-method API) and
/// <see cref="Binary.Discovery.RegistrationValidator"/> (doc 05 §5.4 check 4's 64-method spot
/// check, which needs the exact same logic before a <see cref="ResolvedImage"/> even exists to
/// validate) share one implementation instead of two copies that could drift.
/// </summary>
/// <remarks>
/// v39 always has <c>code_gen_modules</c> (doc 04 §2.1's feature predicate), so only the
/// <c>codeGenModules</c> path (doc 05 §7's first branch) is implemented — the legacy
/// <c>codeRegistration.methodPointers</c> path is pre-24.2 and out of this project's scope
/// (ADR-0005/doc 12's roadmap targets v39 only). The method still takes the feature flag as a
/// precondition, checked once by the caller building a <see cref="ResolvedImage"/>, rather than
/// silently assuming it — "never write <c>if (version >= 27)</c>" applies equally to "never assume
/// a feature is present without asking the schema."
/// </remarks>
public static class MethodAddressResolver
{
    /// <summary>
    /// Resolves one method's code VA via <c>codeGenModules</c> (doc 05 §7). Returns
    /// <see langword="null"/> for a method with no code (abstract, interface, extern/icall,
    /// stripped) — "null pointers are normal," not a diagnostic per call.
    /// </summary>
    public static ulong? GetMethodVa(
        PeImage image,
        MetadataFile metadata,
        StructReader codeGenModuleReader,
        TypeImageIndex typeImageIndex,
        CodeGenModuleIndex codeGenModuleIndex,
        int methodDefIndex)
    {
        if (methodDefIndex < 0 || methodDefIndex >= metadata.Methods.Length)
        {
            return null;
        }

        var method = metadata.Methods[methodDefIndex];
        var imageIndex = typeImageIndex.ImageIndexOfType(method.DeclaringType);
        if (imageIndex < 0)
        {
            return null;
        }

        var imageName = metadata.GetString(metadata.Images[imageIndex].NameIndex);
        if (!codeGenModuleIndex.TryGetModuleVa(imageName, out var moduleVa))
        {
            return null;
        }

        var countOffset = codeGenModuleReader.Fields[codeGenModuleReader.IndexOf("methodPointerCount")].Offset;
        var pointersOffset = codeGenModuleReader.Fields[codeGenModuleReader.IndexOf("methodPointers")].Offset;

        var methodPointerCount = image.Read<uint>(moduleVa + (ulong)countOffset);
        var rid = (int)(method.Token & 0x00FF_FFFFu) - 1;
        if (rid < 0 || rid >= methodPointerCount)
        {
            return null;
        }

        var methodPointersVa = image.Read<ulong>(moduleVa + (ulong)pointersOffset);
        if (methodPointersVa == 0)
        {
            return null;
        }

        var p = image.ReadPointer(methodPointersVa + ((ulong)rid * 8));
        return p == 0 ? null : p;
    }
}
