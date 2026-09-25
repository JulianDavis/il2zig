using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Layout;
using Il2Zig.Core.Resolve;

namespace Il2Zig.Tests.Unit.Model.Layout;

/// <summary>
/// Builds the layout calculator's input from a built <see cref="SymbolModel"/> plus the raw
/// <c>fieldOffsets</c> values — exactly the join A3 will do inside <c>SymbolModelBuilder</c>. Relies
/// on the builder's ordering: <see cref="SymbolModel.Types"/> is in type-definition order and each
/// type's <see cref="TypeSymbol.Fields"/> in metadata order (checked here by token, so a change in
/// that ordering fails loudly instead of silently pairing the wrong offsets).
/// </summary>
internal static class ModelLayoutInputs
{
    public static List<LayoutTypeInput> Build(SymbolModel model, ResolvedImage resolved)
    {
        var typeDefs = resolved.Metadata.TypeDefinitions;
        if (model.Types.Length != typeDefs.Length)
        {
            throw new InvalidOperationException($"model has {model.Types.Length} types, metadata {typeDefs.Length}");
        }

        var fieldsById = model.Fields.ToDictionary(f => f.Id);
        var inputs = new List<LayoutTypeInput>(model.Types.Length);
        for (var i = 0; i < model.Types.Length; i++)
        {
            var type = model.Types[i];
            if (type.Token != typeDefs[i].Token)
            {
                throw new InvalidOperationException($"model.Types[{i}] ({type.FullName}) is not type definition {i}");
            }

            var fields = type.Fields.Select(id => fieldsById[id]).ToList();
            var raw = new int?[fields.Count];
            for (var j = 0; j < fields.Count; j++)
            {
                if (fields[j].Token != resolved.Metadata.Fields[typeDefs[i].FieldStart + j].Token)
                {
                    throw new InvalidOperationException($"{type.FullName}.Fields[{j}] is not metadata field {typeDefs[i].FieldStart + j}");
                }

                raw[j] = resolved.GetFieldOffset(i, j);
            }

            inputs.Add(LayoutTypeInput.From(type, fields, raw));
        }

        return inputs;
    }
}
