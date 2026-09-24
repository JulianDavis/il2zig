namespace Il2Zig.Core.Config;

/// <summary>
/// Doc 10 §2/§3 spell enum-valued flags/keys in lower kebab-case on the CLI (<c>--depth
/// signatures</c>) and lower snake_case in <c>il2zig.toml</c> (<c>overload_naming = "auto"</c>);
/// C# enum members are PascalCase. One conversion, shared by <see cref="ArgParser"/> and
/// <see cref="TomlConfig"/>, so both accept exactly the same spellings.
/// </summary>
internal static class EnumSpelling
{
    /// <summary><c>"signatures"</c>/<c>"field-offset-mode"</c>-style (hyphen or underscore
    /// separated) → the matching enum member, or <see langword="null"/> if none matches.</summary>
    public static TEnum? Parse<TEnum>(string value) where TEnum : struct, Enum
    {
        var pascal = string.Concat(value
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));

        return Enum.TryParse<TEnum>(pascal, ignoreCase: false, out var result) && Enum.IsDefined(result)
            ? result
            : null;
    }

    /// <summary>The lower-kebab-case spelling of an enum member (<c>Signatures → "signatures"</c>,
    /// <c>StaticConstructor → "static-constructor"</c>).</summary>
    public static string ToKebabCase(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            if (i > 0 && char.IsUpper(pascal[i]))
            {
                sb.Append('-');
            }

            sb.Append(char.ToLowerInvariant(pascal[i]));
        }

        return sb.ToString();
    }

    public static string ToSnakeCase(string pascal) => ToKebabCase(pascal).Replace('-', '_');

    public static IEnumerable<string> LegalKebabValues<TEnum>() where TEnum : struct, Enum
        => Enum.GetNames<TEnum>().Select(ToKebabCase);
}
