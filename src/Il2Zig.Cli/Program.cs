// il2zig — see docs/10-cli-and-config.md for the command surface.
//
// M0 scaffold: the command table exists so the milestones below have somewhere to land, and so
// `test.ps1` has something to invoke. Each command is wired up in the milestone named beside it.

using Il2Zig.Core.Diagnostics;

const string Usage = """
    il2zig — generate a Zig DLL-injection project from a Unity IL2CPP build.

      il2zig generate   [inputs] [filters] [output]    generate or regenerate a project
      il2zig inspect    [inputs]                       identify, validate, report — write nothing
      il2zig symbols    [inputs] [filters] -o x.json   emit symbols.json only
      il2zig diff       a.json b.json                  drift report between two symbol models
      il2zig schema import --unity <dir>               derive a version schema from a Unity install
      il2zig schema list                               known schemas + what verified them

    See docs/10-cli-and-config.md.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

var diagnostics = new DiagnosticBag();

switch (args[0])
{
    // C-1/C-3/C-4 (M1–M4). Until then these report honestly rather than half-working.
    case "generate":
    case "inspect":
    case "symbols":
    case "diff":
    case "schema":
        diagnostics.Add(
            Severity.Error,
            "IL2000",
            $"'{args[0]}' is not implemented yet.",
            context: "M0 scaffold",
            suggestion: "See docs/12-roadmap.md for the milestone that lands this command.");
        break;

    default:
        diagnostics.Add(
            Severity.Error,
            "IL2000",
            $"unknown command '{args[0]}'.",
            suggestion: "Run 'il2zig --help' for the command list.");
        break;
}

foreach (var d in diagnostics)
{
    Console.Error.WriteLine(d);
}

return diagnostics.ExitCode;
