using System.Reflection;
using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Model.Build;

/// <summary>
/// I-4: classifies a method's <see cref="MethodKind"/> (doc 06 §2 step 4). Getters/setters and
/// event accessors are paired through the property/event tables — <b>relative to the declaring
/// type's own <c>methodStart</c></b>, the same oracle A1's real-game tests proved exhaustively
/// against Ethyrial (coordinator review of 9155213: <c>get</c>/<c>set</c>/<c>add</c>/<c>remove</c>/
/// <c>raise</c> are never absolute <c>methods</c> indices).
/// </summary>
public static class MethodClassifier
{
    /// <summary>
    /// Builds a lookup from a method's index RELATIVE to its declaring type's <c>methodStart</c>
    /// (<c>0..method_count-1</c>) to the <see cref="MethodKind"/> its property/event pairing
    /// implies — called once per type, over that type's own property/event ranges, never per
    /// method (doc 03 §6: build reverse indices once).
    /// </summary>
    public static Dictionary<int, MethodKind> BuildAccessorKindsByRelativeIndex(
        MetadataFile metadata, Il2CppTypeDefinition typeDef)
    {
        var result = new Dictionary<int, MethodKind>();

        for (var i = 0; i < typeDef.PropertyCount; i++)
        {
            var prop = metadata.Properties[typeDef.PropertyStart + i];
            if (prop.Get != -1)
            {
                result[prop.Get] = MethodKind.Getter;
            }

            if (prop.Set != -1)
            {
                result[prop.Set] = MethodKind.Setter;
            }
        }

        for (var i = 0; i < typeDef.EventCount; i++)
        {
            var evt = metadata.Events[typeDef.EventStart + i];
            if (evt.Add != -1)
            {
                result[evt.Add] = MethodKind.EventAccessor;
            }

            if (evt.Remove != -1)
            {
                result[evt.Remove] = MethodKind.EventAccessor;
            }

            if (evt.Raise != -1)
            {
                result[evt.Raise] = MethodKind.EventAccessor;
            }
        }

        return result;
    }

    /// <summary>Classifies one method, given the accessor-kind lookup its declaring type already
    /// built (<see cref="BuildAccessorKindsByRelativeIndex"/>) and its own index relative to that
    /// type's <c>methodStart</c>.</summary>
    public static MethodKind Classify(string name, MethodAttributes attributes, int relativeMethodIndex, Dictionary<int, MethodKind> accessorKinds)
    {
        if (name == ".ctor")
        {
            return MethodKind.Constructor;
        }

        if (name == ".cctor")
        {
            return MethodKind.StaticConstructor;
        }

        if (accessorKinds.TryGetValue(relativeMethodIndex, out var accessorKind))
        {
            return accessorKind;
        }

        // Operator: static + SpecialName + op_* (doc 06 §2 step 4 / task brief).
        var isStatic = (attributes & MethodAttributes.Static) != 0;
        var isSpecialName = (attributes & MethodAttributes.SpecialName) != 0;
        if (isStatic && isSpecialName && name.StartsWith("op_", StringComparison.Ordinal))
        {
            return MethodKind.Operator;
        }

        return MethodKind.Ordinary;
    }
}
