using Il2Zig.Core.Metadata;

namespace Il2Zig.Core.Resolve;

/// <summary>
/// Two small reverse indices, built once (doc 03 §6 "Mistake 2: per-symbol LINQ... build the
/// reverse indices once"), that doc 05 §7's method resolution needs: which image owns a given
/// type, and which index an image's name maps to.
/// </summary>
public sealed class TypeImageIndex
{
    private readonly int[] _typeIndexToImageIndex;
    private readonly Dictionary<string, int> _imageNameToIndex;

    private TypeImageIndex(int[] typeIndexToImageIndex, Dictionary<string, int> imageNameToIndex)
    {
        _typeIndexToImageIndex = typeIndexToImageIndex;
        _imageNameToIndex = imageNameToIndex;
    }

    /// <summary>
    /// Builds the index from <paramref name="metadata"/>'s <c>images</c> table, whose
    /// <c>typeStart</c>/<c>typeCount</c> pairs partition <c>typeDefinitions</c> (docs/verified-games.md's
    /// "exact partition" evidence for v39; assumed, not re-verified, for other schema versions this
    /// class might one day run against — ADR-0002 forbids branching on the version, not on the
    /// data's own shape).
    /// </summary>
    public static TypeImageIndex Build(MetadataFile metadata)
    {
        var typeToImage = new int[metadata.TypeDefinitions.Length];
        Array.Fill(typeToImage, -1);

        for (var imageIndex = 0; imageIndex < metadata.Images.Length; imageIndex++)
        {
            var img = metadata.Images[imageIndex];
            var start = img.TypeStart;
            var end = start + (int)img.TypeCount;
            for (var t = Math.Max(start, 0); t < Math.Min(end, typeToImage.Length); t++)
            {
                typeToImage[t] = imageIndex;
            }
        }

        var nameToIndex = new Dictionary<string, int>(metadata.Images.Length, StringComparer.Ordinal);
        for (var i = 0; i < metadata.Images.Length; i++)
        {
            nameToIndex[metadata.GetString(metadata.Images[i].NameIndex)] = i;
        }

        return new TypeImageIndex(typeToImage, nameToIndex);
    }

    /// <summary>The image index owning <paramref name="typeDefinitionIndex"/>, or <c>-1</c> if no
    /// image's <c>[typeStart, typeStart+typeCount)</c> range covers it (a malformed or
    /// unrecognised layout — callers treat this as "can't resolve", not a crash).</summary>
    public int ImageIndexOfType(int typeDefinitionIndex) =>
        typeDefinitionIndex >= 0 && typeDefinitionIndex < _typeIndexToImageIndex.Length
            ? _typeIndexToImageIndex[typeDefinitionIndex]
            : -1;

    public bool TryGetImageIndexByName(string name, out int imageIndex) => _imageNameToIndex.TryGetValue(name, out imageIndex);
}
