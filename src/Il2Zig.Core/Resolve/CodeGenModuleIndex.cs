using Il2Zig.Core.Binary;
using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Maps an image (assembly) name to its <c>Il2CppCodeGenModule</c> VA — built once from
/// <c>Il2CppCodeRegistration.codeGenModules</c> (doc 05 §7.1: "Module matching is by string, not by
/// index... The arrays are *not* guaranteed to be in the same order, and assuming they are produces
/// a project where every method in every assembly calls a method in a different assembly — which
/// mostly 'works' until it catastrophically doesn't.").
/// </summary>
public sealed class CodeGenModuleIndex
{
    private readonly Dictionary<string, ulong> _vaByModuleName;

    private CodeGenModuleIndex(Dictionary<string, ulong> vaByModuleName) => _vaByModuleName = vaByModuleName;

    public static CodeGenModuleIndex Build(PeImage image, StructReader codeRegistration, StructReader codeGenModule, ulong codeRegistrationVa)
    {
        var countOffset = codeRegistration.Fields[codeRegistration.IndexOf("codeGenModulesCount")].Offset;
        var arrayOffset = codeRegistration.Fields[codeRegistration.IndexOf("codeGenModules")].Offset;
        var nameOffset = codeGenModule.Fields[codeGenModule.IndexOf("moduleName")].Offset;

        var count = image.Read<uint>(codeRegistrationVa + (ulong)countOffset);
        var arrayVa = image.Read<ulong>(codeRegistrationVa + (ulong)arrayOffset);

        var map = new Dictionary<string, ulong>((int)count, StringComparer.Ordinal);
        for (var i = 0u; i < count; i++)
        {
            var moduleVa = image.ReadPointer(arrayVa + (i * 8));
            if (moduleVa == 0)
            {
                continue;
            }

            var nameVa = image.ReadPointer(moduleVa + (ulong)nameOffset);
            if (nameVa == 0)
            {
                continue;
            }

            var name = image.ReadCString(nameVa);
            map[name] = moduleVa; // last one wins on a duplicate name, which would itself be a broken binary.
        }

        return new CodeGenModuleIndex(map);
    }

    public bool TryGetModuleVa(string imageName, out ulong moduleVa) => _vaByModuleName.TryGetValue(imageName, out moduleVa);

    public int Count => _vaByModuleName.Count;
}
