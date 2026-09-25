using System.Collections.Immutable;
using System.Globalization;
using Il2Zig.Core.Diagnostics;
using Il2Zig.Core.Model;
using Il2Zig.Core.Model.Naming;
using Il2Zig.Core.Model.Select;

namespace Il2Zig.Core.Config;

/// <summary>
/// C-1: pure parsing of doc 10 §2's <c>generate</c>/<c>symbols</c> flags into a
/// <see cref="GenerateOptions"/>. Deliberately has no dependency on <c>Il2Zig.Cli</c> — it is a
/// plain <c>string[] → Result&lt;GenerateOptions&gt;</c> function, unit-testable without a process,
/// and wiring it into an actual command (choosing which flags <c>generate</c> vs <c>symbols</c>
/// accepts, exit codes, etc.) is explicitly left to the CLI track.
/// </summary>
public static class ArgParser
{
    public static Result<GenerateOptions> Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var bag = new DiagnosticBag();
        var o = GenerateOptions.Default;

        var i = 0;
        while (i < args.Count)
        {
            var flag = args[i];
            i++;

            switch (flag)
            {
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
                    break;
                case "--exclude":
                    o = o with { Exclude = SplitList(Value(args, ref i, flag, bag)) ?? o.Exclude };
                    break;
                case "--depth":
                    o = o with { Depth = ParseEnumFlag<SelectDepth>(Value(args, ref i, flag, bag), flag, bag) ?? o.Depth };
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
                default:
                    bag.Add(
                        Severity.Error,
                        DiagnosticCodes.ConfigUnknownKey,
                        $"unrecognised flag '{flag}'.",
                        suggestion: "check `il2zig generate --help` for the supported flags (doc 10 §2).");
                    break;
            }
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
