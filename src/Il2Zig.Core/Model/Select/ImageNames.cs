namespace Il2Zig.Core.Model.Select;

/// <summary>
/// The one rule doc 06's <see cref="ImageSymbol.Name"/> doc comment specifies: image filters, and
/// (doc 06 §3.5/doc 07 §2.3) the flat-name collision resolver's image-name prefix, both match
/// against the image name with its file extension stripped (<c>"Game.dll"</c> → <c>"Game"</c>).
/// Shared by <c>Model/Select</c> (filtering) and <c>Model/Naming</c> (flat-scope collisions) so
/// both use one definition of "the image's name".
/// </summary>
public static class ImageNames
{
    /// <summary>Strips exactly one trailing <c>.ext</c>, the same way <see cref="System.IO.Path.GetFileNameWithoutExtension(string)"/>
    /// would for a bare file name. An image name with no extension is returned unchanged.</summary>
    public static string WithoutExtension(string imageName)
    {
        var dot = imageName.LastIndexOf('.');
        return dot < 0 ? imageName : imageName[..dot];
    }

    /// <summary>The sanitised form used as a flat-name collision prefix (doc 06 §3.5):
    /// dots become underscores, same as a namespace (<c>"System.Private.CoreLib" → "System_Private_CoreLib"</c>).</summary>
    public static string SanitizedForFlatNamePrefix(string imageName) => WithoutExtension(imageName).Replace('.', '_');
}
