using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Core.Config;

/// <summary>Which command's flag set <see cref="ArgParser.Parse(IReadOnlyList{string}, ArgCommand)"/>
/// accepts (doc 10 §1/§2).</summary>
public enum ArgCommand
{
    /// <summary><c>il2zig generate</c>: every doc 10 §2 flag.</summary>
    Generate,

    /// <summary><c>il2zig symbols</c>: inputs, version/discovery overrides, filters,
    /// <c>--overload-naming</c> (it changes the names written to <c>symbols.json</c>), and
    /// <c>-o</c>/<c>--out</c> naming the output <b>file</b>. The project-only flags
    /// (<see cref="GenerateOnlyFlags"/>) describe a generated project that <c>symbols</c> does not
    /// write, so they are rejected rather than silently ignored.</summary>
    Symbols,
}

/// <summary>
/// C-1: pure parsing of doc 10 §2's <c>generate</c>/<c>symbols</c> flags into a
/// <see cref="GenerateOptions"/>. Deliberately has no dependency on <c>Il2Zig.Cli</c> — it is a
/// plain <c>string[] → Result&lt;GenerateOptions&gt;</c> function, unit-testable without a process.
/// Exit codes and which accepted flags a command can actually honour yet are the CLI's business.
/// </summary>
/// <remarks>
/// <b><c>--preset</c> supplies defaults for <c>--include</c>, <c>--exclude</c> and <c>--depth</c></b>
/// (doc 06 §6.1: <c>all</c> means <c>depth = transitive</c> and no excludes, <c>minimal</c> means
/// <c>depth = none</c>). An explicit <c>--include</c>/<c>--exclude</c>/<c>--depth</c> wins
/// regardless of flag order. Before this (M3, <c>il2zig symbols</c>), <c>--preset all</c> kept
/// <see cref="GenerateOptions.Default"/>'s <c>game</c> depth and excludes. <c>--images</c> overrides
/// only the preset's image rule; the preset still supplies the rest.
/// </remarks>
public static class ArgParser
{
    /// <summary>Doc 10 §2's "Output" flags that only make sense for a generated project.</summary>
    public static readonly IReadOnlyList<string> GenerateOnlyFlags =
        ["--name", "--process", "--max-decls-per-file", "--no-hooks", "--zhook", "--keep-lib", "--dry-run", "--force"];

    public static Result<GenerateOptions> Parse(IReadOnlyList<string> args) => Parse(args, ArgCommand.Generate);

    public static Result<GenerateOptions> Parse(IReadOnlyList<string> args, ArgCommand command)
    {
        ArgumentNullException.ThrowIfNull(args);
        var bag = new DiagnosticBag();
        var o = GenerateOptions.Default;
        bool explicitInclude = false, explicitExclude = false, explicitDepth = false;

        var i = 0;
        while (i < args.Count)
        {
            var flag = args[i];
            i++;

            if (command == ArgCommand.Symbols && GenerateOnlyFlags.Contains(flag))
            {
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.ConfigUnknownKey,
                    $"'{flag}' is a 'generate' flag; 'il2zig symbols' does not accept it.",
                    suggestion: "symbols writes one JSON file, not a project: drop the flag, or use 'il2zig generate' (doc 10 §1/§2).");
                if (flag is "--name" or "--process" or "--max-decls-per-file" or "--zhook")
                {
                    i++; // skip its value so it isn't reported as a second unknown flag
                }

                continue;
            }

            switch (flag)
            {
                case "-o" when command == ArgCommand.Symbols:
                    o = o with { Out = Value(args, ref i, flag, bag) };
                    break;
                case "--game":
                    o = o with { Game = Value(args, ref i, flag, bag) };
                    break;
                case "--binary":
                    o = o with { Binary = Value(args, ref i, flag, bag) };
                    break;
                case "--metadata":
                    o = o with { Metadata = Value(args, ref i, flag, bag) };
                    break;
                case "--decrypt":
                    o = o with { Decrypt = Value(args, ref i, flag, bag) };
                    break;
                case "--force-version":
                    o = o with { ForceVersion = Value(args, ref i, flag, bag) };
                    break;
                case "--code-registration":
                    o = o with { CodeRegistration = ParseHexOrDecimalUInt64(Value(args, ref i, flag, bag), flag, bag) };
                    break;
                case "--metadata-registration":
                    o = o with { MetadataRegistration = ParseHexOrDecimalUInt64(Value(args, ref i, flag, bag), flag, bag) };
                    break;
                case "--field-offset-mode":
                    o = o with { FieldOffsetMode = ParseEnumFlag<FieldOffsetMode>(Value(args, ref i, flag, bag), flag, bag) };
                    break;
                case "--allow-low-confidence":
                    o = o with { AllowLowConfidence = true };
                    break;
                case "--preset":
                    o = o with { Preset = ParseEnumFlag<SelectPreset>(Value(args, ref i, flag, bag), flag, bag) ?? o.Preset };
                    break;
                case "--images":
                    o = o with { Images = SplitList(Value(args, ref i, flag, bag)) };
                    break;
                case "--include":
                    o = o with { Include = SplitList(Value(args, ref i, flag, bag)) ?? o.Include };
                    explicitInclude = true;
                    break;
                case "--exclude":
                    o = o with { Exclude = SplitList(Value(args, ref i, flag, bag)) ?? o.Exclude };
                    explicitExclude = true;
                    break;
                case "--depth":
                    o = o with { Depth = ParseEnumFlag<SelectDepth>(Value(args, ref i, flag, bag), flag, bag) ?? o.Depth };
                    explicitDepth = true;
                    break;
                case "--out":
                    o = o with { Out = Value(args, ref i, flag, bag) };
                    break;
                case "--name":
                    o = o with { Name = Value(args, ref i, flag, bag) };
                    break;
                case "--process":
                    o = o with { Process = Value(args, ref i, flag, bag) };
                    break;
                case "--max-decls-per-file":
                    o = o with { MaxDeclsPerFile = ParseInt(Value(args, ref i, flag, bag), flag, bag) ?? o.MaxDeclsPerFile };
                    break;
                case "--overload-naming":
                    o = o with { OverloadNaming = ParseEnumFlag<OverloadNaming>(Value(args, ref i, flag, bag), flag, bag) ?? o.OverloadNaming };
                    break;
                case "--no-hooks":
                    o = o with { Hooks = false };
                    break;
                case "--zhook":
                    o = o with { Zhook = Value(args, ref i, flag, bag) };
                    break;
                case "--keep-lib":
                    o = o with { KeepLib = true };
                    break;
                case "--dry-run":
                    o = o with { DryRun = true };
                    break;
                case "--force":
                    o = o with { Force = true };
                    break;
                case not null when !flag.StartsWith('-'):
                    bag.Add(
                        Severity.Error,
                        DiagnosticCodes.ConfigUnknownKey,
                        $"unexpected argument '{flag}': inputs are named, not positional.",
                        suggestion: $"did you mean --game \"{flag}\"?");
                    break;
                default:
                    bag.Add(
                        Severity.Error,
                        DiagnosticCodes.ConfigUnknownKey,
                        $"unrecognised flag '{flag}'.",
                        suggestion: command == ArgCommand.Symbols
                            ? "'il2zig symbols' accepts the input, override and filter flags of doc 10 §2, --overload-naming, and -o <file.json>."
                            : "check `il2zig generate --help` for the supported flags (doc 10 §2).");
                    break;
            }
        }

        if (command == ArgCommand.Symbols)
        {
            if (o.Out is null)
            {
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.MissingRequiredArgument,
                    "'il2zig symbols' needs an output file.",
                    suggestion: "pass -o <file.json>.");
            }

            if (o.Game is null && (o.Binary is null || o.Metadata is null))
            {
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.MissingRequiredArgument,
                    "'il2zig symbols' needs both the binary and the metadata: "
                        + (o.Binary is null && o.Metadata is null ? "neither was given."
                            : o.Binary is null ? "--binary is missing." : "--metadata is missing."),
                    suggestion: "pass --game <dir>, or both --binary <GameAssembly.dll> and --metadata <global-metadata.dat>.");
            }
        }

        if (o.Preset == SelectPreset.Custom)
        {
            if (o.Images is null)
            {
                bag.Add(
                    Severity.Error,
                    DiagnosticCodes.UnknownSelectPreset,
                    "'--preset custom' has no image rule of its own; it needs '--images'.",
                    suggestion: "pass --images <glob,...>, or use one of: game, all, minimal.");
            }
        }
        else
        {
            var preset = SelectOptions.ForPreset(o.Preset);
            o = o with
            {
                Include = explicitInclude ? o.Include : preset.Include,
                Exclude = explicitExclude ? o.Exclude : preset.Exclude,
                Depth = explicitDepth ? o.Depth : preset.Depth,
            };
        }

        return bag.HasErrors ? Result.Failure<GenerateOptions>(bag) : Result.Success(o, bag);
    }

    private static string? Value(IReadOnlyList<string> args, ref int i, string flag, DiagnosticBag bag)
    {
        if (i >= args.Count)
        {
            bag.Add(
                Severity.Error,
                DiagnosticCodes.ConfigInvalidValue,
                $"'{flag}' requires a value.",
                suggestion: $"pass a value after {flag}, e.g. '{flag} <value>'.");
            return null;
        }

        return args[i++];
    }

    private static ImmutableArray<string>? SplitList(string? value) => value is null
        ? null
        : [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static int? ParseInt(string? value, string flag, DiagnosticBag bag)
    {
        if (value is null)
        {
            return null;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        bag.Add(
            Severity.Error,
            DiagnosticCodes.ConfigInvalidValue,
            $"'{flag}' expects an integer; got '{value}'.",
            suggestion: $"pass a whole number, e.g. '{flag} 400'.");
        return null;
    }

    private static ulong? ParseHexOrDecimalUInt64(string? value, string flag, DiagnosticBag bag)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        var style = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? NumberStyles.HexNumber : NumberStyles.Integer;
        if (ulong.TryParse(text, style, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        bag.Add(
            Severity.Error,
            DiagnosticCodes.ConfigInvalidValue,
            $"'{flag}' expects a decimal or 0x-prefixed hex address; got '{value}'.",
            suggestion: $"pass an address, e.g. '{flag} 0x1810B8A20'.");
        return null;
    }

    private static TEnum? ParseEnumFlag<TEnum>(string? value, string flag, DiagnosticBag bag) where TEnum : struct, Enum
    {
        if (value is null)
        {
            return null;
        }

        var result = EnumSpelling.Parse<TEnum>(value);
        if (result is not null)
        {
            return result;
        }

        var legal = string.Join(", ", EnumSpelling.LegalKebabValues<TEnum>());
        bag.Add(
            Severity.Error,
            flag == "--preset" ? DiagnosticCodes.UnknownSelectPreset
                : flag == "--depth" ? DiagnosticCodes.UnknownSelectDepth
                : DiagnosticCodes.ConfigInvalidValue,
            $"'{flag}' does not recognise '{value}'.",
            suggestion: $"use one of: {legal}.");
        return null;
    }
}
