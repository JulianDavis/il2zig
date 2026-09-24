using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;
using Il2Zig.Core.Schema;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Il2Zig.Core.Config;

/// <summary>
/// C-1: <c>il2zig.toml</c> (doc 10 §3) ↔ <see cref="GenerateOptions"/>, both directions. Like
/// <c>Schema/SchemaLoader.cs</c>, uses only Tomlyn's syntax/model API
/// (<c>SyntaxParser.Parse</c> → <see cref="DocumentSyntax"/>, the shared
/// <see cref="TomlModelBuilder"/> → <see cref="TomlTable"/>), never the reflection-based
/// <c>Toml.ToModel&lt;T&gt;()</c>/<c>TomlSerializer.Deserialize&lt;T&gt;</c> binder, because
/// <c>Directory.Build.props</c> sets <c>IsAotCompatible</c>. <see cref="Write"/> is hand-written
/// (not a generic TOML serializer) so the output is stable, commented and human-editable, matching
/// doc 10 §3's example byte-for-byte in shape.
/// </summary>
/// <remarks>
/// Doc 10 §3's sample only shows <c>[project]</c>/<c>[input]</c>/<c>[select]</c>/<c>[emit]</c>/
/// <c>[last-run]</c>; it doesn't have a home for doc 10 §2's "Version &amp; discovery overrides"
/// flags (<c>--force-version</c>, <c>--code-registration</c>, <c>--metadata-registration</c>,
/// <c>--field-offset-mode</c>, <c>--allow-low-confidence</c>). This adds an <c>[override]</c> table
/// for them — the doc's own text says "All of these are persisted to <c>il2zig.toml</c>", so they
/// need <i>a</i> table, and doc 13/10 leave the choice open; <c>[override]</c> reads as clearly as
/// any alternative and groups them by what they have in common (all five are escape hatches around
/// automatic discovery/validation, not everyday inputs). <c>[last-run]</c> is recognised on read
/// (so a round-trip of a real generated <c>il2zig.toml</c> doesn't fail) but not written back or
/// mapped into <see cref="GenerateOptions"/> — doc 10 §3 says outright "Recorded for provenance;
/// not inputs."
/// </remarks>
public static class TomlConfig
{
    private static readonly string[] TopLevelKeys = ["project", "input", "override", "select", "emit", "last-run"];
    private static readonly string[] ProjectKeys = ["name", "process", "zig", "fingerprint"];
    private static readonly string[] InputKeys = ["game", "binary", "metadata", "decrypt"];
    private static readonly string[] OverrideKeys =
        ["force_version", "code_registration", "metadata_registration", "field_offset_mode", "allow_low_confidence"];
    private static readonly string[] SelectKeys = ["preset", "images", "include", "exclude", "depth"];
    private static readonly string[] EmitKeys = ["out", "max_decls_per_file", "overload_naming", "hooks", "zhook", "keep_lib", "dry_run"];

    public static string Write(GenerateOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var sb = new StringBuilder();
        sb.AppendLine("# Written by il2zig. Edit freely — it is the source of truth for regeneration.");

        sb.AppendLine("[project]");
        WriteOptionalString(sb, "name", o.Name);
        WriteOptionalString(sb, "process", o.Process);
        WriteString(sb, "zig", o.Zig);
        WriteOptionalString(sb, "fingerprint", o.Fingerprint);
        sb.AppendLine();

        sb.AppendLine("[input]");
        WriteOptionalString(sb, "game", o.Game);
        WriteOptionalString(sb, "binary", o.Binary);
        WriteOptionalString(sb, "metadata", o.Metadata);
        WriteOptionalString(sb, "decrypt", o.Decrypt);
        sb.AppendLine();

        sb.AppendLine("[override]");
        WriteOptionalString(sb, "force_version", o.ForceVersion);
        if (o.CodeRegistration is { } cr)
        {
            WriteString(sb, "code_registration", "0x" + cr.ToString("x", CultureInfo.InvariantCulture));
        }

        if (o.MetadataRegistration is { } mr)
        {
            WriteString(sb, "metadata_registration", "0x" + mr.ToString("x", CultureInfo.InvariantCulture));
        }

        if (o.FieldOffsetMode is { } fom)
        {
            WriteString(sb, "field_offset_mode", EnumSpelling.ToSnakeCase(fom.ToString()));
        }

        WriteBool(sb, "allow_low_confidence", o.AllowLowConfidence);
        sb.AppendLine();

        sb.AppendLine("[select]");
        WriteString(sb, "preset", EnumSpelling.ToSnakeCase(o.Preset.ToString()));
        if (o.Images is { } images)
        {
            WriteStringArray(sb, "images", images);
        }
        else
        {
            sb.AppendLine("# images not set: derived from preset (doc 06 §6 / Q4).");
        }

        WriteStringArray(sb, "include", o.Include);
        WriteStringArray(sb, "exclude", o.Exclude);
        WriteString(sb, "depth", EnumSpelling.ToSnakeCase(o.Depth.ToString()));
        sb.AppendLine();

        sb.AppendLine("[emit]");
        WriteOptionalString(sb, "out", o.Out);
        WriteInt(sb, "max_decls_per_file", o.MaxDeclsPerFile);
        WriteString(sb, "overload_naming", EnumSpelling.ToSnakeCase(o.OverloadNaming.ToString()));
        WriteBool(sb, "hooks", o.Hooks);
        WriteOptionalString(sb, "zhook", o.Zhook);
        WriteBool(sb, "keep_lib", o.KeepLib);
        WriteBool(sb, "dry_run", o.DryRun);

        return sb.ToString();
    }

    public static Result<GenerateOptions> Parse(string tomlText, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(tomlText);
        ArgumentNullException.ThrowIfNull(sourcePath);
        var bag = new DiagnosticBag();

        var syntax = SyntaxParser.Parse(tomlText, sourcePath);
        if (syntax.HasErrors)
        {
            foreach (var d in syntax.Diagnostics)
            {
                if (d.Kind != DiagnosticMessageKind.Error)
                {
                    continue;
                }

                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.ConfigSyntaxError,
                    $"malformed il2zig.toml: {d.Message}",
                    context: $"{sourcePath}:{d.Span.Start.Line + 1}:{d.Span.Start.Column + 1}",
                    suggestion: "fix the TOML syntax at the indicated line/column.");
            }

            return Result.Failure<GenerateOptions>(bag);
        }

        TomlTable root;
        try
        {
            root = TomlModelBuilder.Build(syntax);
        }
        catch (SchemaSyntaxException ex)
        {
            bag.Add(
                Severity.Error,
                DiagnosticCodes.ConfigSyntaxError,
                $"malformed il2zig.toml: {ex.Message}",
                context: sourcePath,
                suggestion: "fix the TOML structure and retry.");
            return Result.Failure<GenerateOptions>(bag);
        }

        RejectUnknownKeys(bag, root, TopLevelKeys, sourcePath, "top level");

        var o = GenerateOptions.Default;

        if (TryGetTable(bag, root, "project", sourcePath, out var project))
        {
            RejectUnknownKeys(bag, project, ProjectKeys, sourcePath, "[project]");
            o = o with
            {
                Name = GetOptionalString(bag, project, "name", "[project]", sourcePath),
                Process = GetOptionalString(bag, project, "process", "[project]", sourcePath),
                Zig = GetOptionalString(bag, project, "zig", "[project]", sourcePath) ?? o.Zig,
                Fingerprint = GetOptionalString(bag, project, "fingerprint", "[project]", sourcePath),
            };
        }

        if (TryGetTable(bag, root, "input", sourcePath, out var input))
        {
            RejectUnknownKeys(bag, input, InputKeys, sourcePath, "[input]");
            o = o with
            {
                Game = GetOptionalString(bag, input, "game", "[input]", sourcePath),
                Binary = GetOptionalString(bag, input, "binary", "[input]", sourcePath),
                Metadata = GetOptionalString(bag, input, "metadata", "[input]", sourcePath),
                Decrypt = GetOptionalString(bag, input, "decrypt", "[input]", sourcePath),
            };
        }

        if (TryGetTable(bag, root, "override", sourcePath, out var over))
        {
            RejectUnknownKeys(bag, over, OverrideKeys, sourcePath, "[override]");
            o = o with
            {
                ForceVersion = GetOptionalString(bag, over, "force_version", "[override]", sourcePath),
                CodeRegistration = GetOptionalHexUInt64(bag, over, "code_registration", "[override]", sourcePath),
                MetadataRegistration = GetOptionalHexUInt64(bag, over, "metadata_registration", "[override]", sourcePath),
                FieldOffsetMode = GetOptionalEnum<FieldOffsetMode>(bag, over, "field_offset_mode", "[override]", sourcePath),
                AllowLowConfidence = GetOptionalBool(bag, over, "allow_low_confidence", "[override]", sourcePath) ?? o.AllowLowConfidence,
            };
        }

        if (TryGetTable(bag, root, "select", sourcePath, out var select))
        {
            RejectUnknownKeys(bag, select, SelectKeys, sourcePath, "[select]");
            o = o with
            {
                Preset = GetOptionalEnum<SelectPreset>(bag, select, "preset", "[select]", sourcePath) ?? o.Preset,
                Images = GetOptionalStringArray(bag, select, "images", "[select]", sourcePath),
                Include = GetOptionalStringArray(bag, select, "include", "[select]", sourcePath) ?? o.Include,
                Exclude = GetOptionalStringArray(bag, select, "exclude", "[select]", sourcePath) ?? o.Exclude,
                Depth = GetOptionalEnum<SelectDepth>(bag, select, "depth", "[select]", sourcePath) ?? o.Depth,
            };
        }

        if (TryGetTable(bag, root, "emit", sourcePath, out var emit))
        {
            RejectUnknownKeys(bag, emit, EmitKeys, sourcePath, "[emit]");
            o = o with
            {
                Out = GetOptionalString(bag, emit, "out", "[emit]", sourcePath),
                MaxDeclsPerFile = GetOptionalInt(bag, emit, "max_decls_per_file", "[emit]", sourcePath) ?? o.MaxDeclsPerFile,
                OverloadNaming = GetOptionalEnum<OverloadNaming>(bag, emit, "overload_naming", "[emit]", sourcePath) ?? o.OverloadNaming,
                Hooks = GetOptionalBool(bag, emit, "hooks", "[emit]", sourcePath) ?? o.Hooks,
                Zhook = GetOptionalString(bag, emit, "zhook", "[emit]", sourcePath),
                KeepLib = GetOptionalBool(bag, emit, "keep_lib", "[emit]", sourcePath) ?? o.KeepLib,
                DryRun = GetOptionalBool(bag, emit, "dry_run", "[emit]", sourcePath) ?? o.DryRun,
            };
        }

        return bag.HasErrors ? Result.Failure<GenerateOptions>(bag) : Result.Success(o, bag);
    }

    // ------------------------------------------------------------------------------------------ //
    // Writing helpers
    // ------------------------------------------------------------------------------------------ //

    private static void WriteOptionalString(StringBuilder sb, string key, string? value)
    {
        if (value is not null)
        {
            WriteString(sb, key, value);
        }
    }

    private static void WriteString(StringBuilder sb, string key, string value)
        => sb.Append(key).Append(" = ").AppendLine(TomlStringLiteral(value));

    private static void WriteBool(StringBuilder sb, string key, bool value)
        => sb.Append(key).Append(" = ").AppendLine(value ? "true" : "false");

    private static void WriteInt(StringBuilder sb, string key, int value)
        => sb.Append(key).Append(" = ").AppendLine(value.ToString(CultureInfo.InvariantCulture));

    private static void WriteStringArray(StringBuilder sb, string key, ImmutableArray<string> values)
    {
        sb.Append(key).Append(" = [");
        sb.Append(string.Join(", ", values.Select(TomlStringLiteral)));
        sb.AppendLine("]");
    }

    /// <summary>Doc 10 §3 uses TOML literal strings (<c>'...'</c>, no escaping) for Windows paths
    /// so a backslash doesn't need doubling; everything else uses a basic string with the two
    /// characters TOML basic strings require escaping.</summary>
    private static string TomlStringLiteral(string value)
    {
        if (value.Contains('\\') && !value.Contains('\''))
        {
            return "'" + value + "'";
        }

        var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return "\"" + escaped + "\"";
    }

    // ------------------------------------------------------------------------------------------ //
    // Reading helpers
    // ------------------------------------------------------------------------------------------ //

    private static bool TryGetTable(DiagnosticBag bag, TomlTable parent, string key, string sourcePath, out TomlTable table)
    {
        table = new TomlTable();
        if (!parent.TryGetValue(key, out var value))
        {
            return false;
        }

        if (value is TomlTable t)
        {
            table = t;
            return true;
        }

        bag.Add(
            Severity.Error,
            DiagnosticCodes.ConfigInvalidValue,
            $"'{key}' must be a table (e.g. [{key}]).",
            context: sourcePath,
            suggestion: $"write '[{key}]' followed by its keys on their own lines.");
        return false;
    }

    private static void RejectUnknownKeys(DiagnosticBag bag, TomlTable table, IReadOnlyCollection<string> known, string sourcePath, string where)
    {
        foreach (var key in table.Keys)
        {
            if (!known.Contains(key))
            {
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.ConfigUnknownKey,
                    $"{where} has an unrecognised key '{key}'.",
                    context: sourcePath,
                    suggestion: $"remove '{key}', or check for a typo — recognised keys: {string.Join(", ", known)}.");
            }
        }
    }

    private static string? GetOptionalString(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is string s)
        {
            return s;
        }

        bag.Add(Severity.Error, DiagnosticCodes.ConfigInvalidValue, $"{where}.{key} must be a string.", context: sourcePath);
        return null;
    }

    private static bool? GetOptionalBool(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is bool b)
        {
            return b;
        }

        bag.Add(Severity.Error, DiagnosticCodes.ConfigInvalidValue, $"{where}.{key} must be a boolean.", context: sourcePath);
        return null;
    }

    private static int? GetOptionalInt(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is long l)
        {
            return checked((int)l);
        }

        bag.Add(Severity.Error, DiagnosticCodes.ConfigInvalidValue, $"{where}.{key} must be an integer.", context: sourcePath);
        return null;
    }

    private static ulong? GetOptionalHexUInt64(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        var s = GetOptionalString(bag, table, key, where, sourcePath);
        if (s is null)
        {
            return null;
        }

        var text = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
        var style = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? NumberStyles.HexNumber : NumberStyles.Integer;
        if (ulong.TryParse(text, style, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        bag.Add(
            Severity.Error, DiagnosticCodes.ConfigInvalidValue,
            $"{where}.{key} must be a decimal or 0x-prefixed hex address; got '{s}'.", context: sourcePath);
        return null;
    }

    private static TEnum? GetOptionalEnum<TEnum>(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
        where TEnum : struct, Enum
    {
        var s = GetOptionalString(bag, table, key, where, sourcePath);
        if (s is null)
        {
            return null;
        }

        var result = EnumSpelling.Parse<TEnum>(s);
        if (result is not null)
        {
            return result;
        }

        bag.Add(
            Severity.Error,
            key is "preset" ? DiagnosticCodes.UnknownSelectPreset
                : key is "depth" ? DiagnosticCodes.UnknownSelectDepth
                : DiagnosticCodes.ConfigInvalidValue,
            $"{where}.{key} does not recognise '{s}'.",
            context: sourcePath,
            suggestion: $"use one of: {string.Join(", ", EnumSpelling.LegalKebabValues<TEnum>())}.");
        return null;
    }

    private static ImmutableArray<string>? GetOptionalStringArray(DiagnosticBag bag, TomlTable table, string key, string where, string sourcePath)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is not TomlArray array)
        {
            bag.Add(Severity.Error, DiagnosticCodes.ConfigInvalidValue, $"{where}.{key} must be an array of strings.", context: sourcePath);
            return null;
        }

        var result = ImmutableArray.CreateBuilder<string>(array.Count);
        foreach (var item in array)
        {
            if (item is string s)
            {
                result.Add(s);
            }
            else
            {
                bag.Add(Severity.Error, DiagnosticCodes.ConfigInvalidValue, $"{where}.{key} must contain only strings.", context: sourcePath);
                return null;
            }
        }

        return result.ToImmutable();
    }
}
