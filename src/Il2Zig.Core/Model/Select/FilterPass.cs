using System.Collections.Immutable;

namespace Il2Zig.Core.Model.Select;

/// <summary>
/// Doc 06 §6: decides each <see cref="TypeSymbol.Emit"/>. Runs <b>after</b> <c>Naming.NamingPass</c>
/// (doc 06 §2's "7 before 6" — names must not depend on the filter set) and never rewrites a
/// <see cref="TypeRef"/> or removes a symbol: everything stays in the model, just marked
/// <see cref="Emission.None"/>, so <c>symbols.json</c> is always the complete app.
/// </summary>
public static class FilterPass
{
    public static SymbolModel Run(SymbolModel model, SelectOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);

        var includedImages = ResolveIncludedImages(model, options);

        var typesById = model.Types.ToDictionary(t => t.Id);
        var fieldsByType = model.Fields.ToLookup(f => f.DeclaringType);
        var methodsByType = model.Methods.ToLookup(m => m.DeclaringType);

        var selected = new HashSet<TypeId>();
        foreach (var t in model.Types)
        {
            if (!includedImages.Contains(t.Image))
            {
                continue;
            }

            if (!GlobMatcher.MatchesAny(t.FullName, options.Include))
            {
                continue;
            }

            if (GlobMatcher.MatchesAny(t.FullName, options.Exclude))
            {
                continue;
            }

            selected.Add(t.Id);
        }

        var emission = new Dictionary<TypeId, Emission>();
        foreach (var id in selected)
        {
            emission[id] = Emission.Full;
        }

        if (options.Depth != SelectDepth.None)
        {
            switch (options.Depth)
            {
                case SelectDepth.Signatures:
                {
                    var referenced = new HashSet<TypeId>();
                    foreach (var id in selected)
                    {
                        CollectDirectReferences(typesById[id], fieldsByType, methodsByType, referenced);
                    }

                    foreach (var id in referenced)
                    {
                        if (!emission.ContainsKey(id))
                        {
                            emission[id] = Emission.LayoutOnly;
                        }
                    }

                    break;
                }

                case SelectDepth.Transitive:
                {
                    var frontier = new HashSet<TypeId>(selected);
                    var visited = new HashSet<TypeId>(selected);
                    while (frontier.Count > 0)
                    {
                        var next = new HashSet<TypeId>();
                        foreach (var id in frontier)
                        {
                            var referenced = new HashSet<TypeId>();
                            CollectDirectReferences(typesById[id], fieldsByType, methodsByType, referenced);
                            foreach (var r in referenced)
                            {
                                if (visited.Add(r))
                                {
                                    emission[r] = Emission.Full;
                                    next.Add(r);
                                }
                            }
                        }

                        frontier = next;
                    }

                    break;
                }
            }
        }

        var newTypes = model.Types
            .Select(t => t with { Emit = emission.GetValueOrDefault(t.Id, Emission.None) })
            .ToImmutableArray();

        return model with { Types = newTypes };
    }

    /// <summary>
    /// Doc 06 §6's "referenced": the types named by a (candidate-Full) type's own field types, its
    /// declared methods' return/parameter types, its base type and its directly-implemented
    /// interfaces — one hop, not transitive (that's what distinguishes <c>signatures</c> from
    /// <c>transitive</c>, which calls this repeatedly). Methods are only a source of references
    /// when the type would actually emit them, i.e. <see cref="Emission.Full"/> — the whole reason
    /// this function is called only for selected/frontier (Full) types.
    /// </summary>
    private static void CollectDirectReferences(
        TypeSymbol type,
        ILookup<TypeId, FieldSymbol> fieldsByType,
        ILookup<TypeId, MethodSymbol> methodsByType,
        HashSet<TypeId> into)
    {
        if (type.BaseType is { } baseType)
        {
            TypeRefWalk.CollectReferencedTypeIds(baseType, into);
        }

        foreach (var iface in type.Interfaces)
        {
            TypeRefWalk.CollectReferencedTypeIds(iface, into);
        }

        foreach (var field in fieldsByType[type.Id])
        {
            TypeRefWalk.CollectReferencedTypeIds(field.Type, into);
        }

        foreach (var method in methodsByType[type.Id])
        {
            TypeRefWalk.CollectReferencedTypeIds(method.ReturnType, into);
            foreach (var p in method.Parameters)
            {
                TypeRefWalk.CollectReferencedTypeIds(p.Type, into);
            }
        }

        into.Remove(type.Id); // a type doesn't "reference itself" for filtering purposes
    }

    private static HashSet<ImageId> ResolveIncludedImages(SymbolModel model, SelectOptions options)
    {
        if (options.ImageGlobs is { } globs)
        {
            return [.. model.Images
                .Where(i => GlobMatcher.MatchesAny(ImageNames.WithoutExtension(i.Name), globs))
                .Select(i => i.Id)];
        }

        return options.Preset switch
        {
            SelectPreset.All => [.. model.Images.Select(i => i.Id)],
            SelectPreset.Game => [.. model.Images
                .Where(i => IsGamePresetImage(i.Name))
                .Select(i => i.Id)],
            SelectPreset.Minimal => [.. model.Images
                .Where(i => !FrameworkImages.IsFramework(ImageNames.WithoutExtension(i.Name)))
                .Select(i => i.Id)],
            _ => throw new ArgumentOutOfRangeException(
                nameof(options), options.Preset, "Custom preset requires ImageGlobs"),
        };
    }

    private static bool IsGamePresetImage(string imageName)
    {
        var noExt = ImageNames.WithoutExtension(imageName);
        return noExt == "UnityEngine.CoreModule" || !FrameworkImages.IsFramework(noExt);
    }
}
