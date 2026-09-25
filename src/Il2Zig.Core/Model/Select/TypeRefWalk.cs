namespace Il2Zig.Core.Model.Select;

/// <summary>Walks a <see cref="TypeRef"/> tree collecting the <see cref="TypeId"/>s of every
/// <see cref="TypeRef.Definition"/> and <see cref="TypeRef.GenericInstance"/>'s open type it
/// reaches — "referenced" in doc 06 §6's sense, including generic arguments, array elements,
/// pointer/by-ref targets. <see cref="TypeRef.GenericParameter"/> and <see cref="TypeRef.Opaque"/>
/// name nothing in the model. Used by <see cref="FilterPass"/> to compute what <c>depth</c> pulls in.</summary>
public static class TypeRefWalk
{
    public static void CollectReferencedTypeIds(TypeRef typeRef, HashSet<TypeId> into)
    {
        switch (typeRef)
        {
            case TypeRef.Primitive:
            case TypeRef.GenericParameter:
            case TypeRef.Opaque:
                break;
            case TypeRef.Definition d:
                into.Add(d.Id);
                break;
            case TypeRef.Pointer p:
                CollectReferencedTypeIds(p.Pointee, into);
                break;
            case TypeRef.ByRef r:
                CollectReferencedTypeIds(r.Referent, into);
                break;
            case TypeRef.SzArray a:
                CollectReferencedTypeIds(a.Element, into);
                break;
            case TypeRef.MdArray a:
                CollectReferencedTypeIds(a.Element, into);
                break;
            case TypeRef.GenericInstance g:
                into.Add(g.Open);
                foreach (var arg in g.Arguments)
                {
                    CollectReferencedTypeIds(arg, into);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(typeRef), typeRef, "unknown TypeRef kind");
        }
    }
}
