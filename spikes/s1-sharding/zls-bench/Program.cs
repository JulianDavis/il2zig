// S-1: ZLS completion latency over a 25,000-type generated tree (docs/spikes/S-1-sharding.md).
//
// Drives zls.exe over stdio LSP against one spike project: opens src/main.zig with a probe line
// inserted, waits for the first completion at `app.` that returns the full barrel (cold), then
// times warm completions at three probe sites, each preceded by a didChange of main.zig so ZLS
// re-analyses the edited document the way it does while someone types.
//
// usage: zls-bench <zls.exe> <zig.exe> <projectDir> [samples=30] [typePrefix=Type_] [probeTypeNumber=12500] [barrelSize=25000]

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

var zlsExe = args[0];
var zigExe = args[1];
var projectDir = Path.GetFullPath(args[2]);
var samples = args.Length > 3 ? int.Parse(args[3]) : 30;
// Optional: the type-name prefix the tree was generated (or rewritten) with, for the probes.
var typePrefix = args.Length > 4 ? args[4] : "Type_";
var probeType = typePrefix + (args.Length > 5 ? args[5] : "12500");
var expectedItems = args.Length > 6 ? int.Parse(args[6]) : 25_000;

var mainPath = Path.Combine(projectDir, "src", "main.zig");
var mainUri = new Uri(mainPath).AbsoluteUri;
var original = File.ReadAllText(mainPath).Replace("\r\n", "\n");

// The probe line goes just before the std.debug.print call, inside main(), where `app`, `a` and
// `b` are all in scope. `b` is the second type main.zig declares — the instance-member case.
var anchor = "    std.debug.print(";
var anchorAt = original.IndexOf(anchor, StringComparison.Ordinal);
if (anchorAt < 0) throw new InvalidOperationException("probe anchor not found in main.zig");

var probes = new (string Name, string Line)[]
{
    ("app.", "    _ = app."),
    ($"app.{probeType}.", $"    _ = app.{probeType}."),
    ("b. (instance)", "    _ = b."),
};

(string Text, int Line, int Character) WithProbe(string probeLine, int edit)
{
    var text = original[..anchorAt] + probeLine + "\n" + original[anchorAt..] + $"// edit {edit}\n";
    var line = original[..anchorAt].Count(c => c == '\n');
    return (text, line, probeLine.Length);
}

var configPath = Path.Combine(Path.GetTempPath(), $"zls-bench-{Environment.ProcessId}.json");
File.WriteAllText(configPath, new JsonObject
{
    ["zig_exe_path"] = zigExe,
    ["enable_build_on_save"] = false,
}.ToJsonString());

var psi = new ProcessStartInfo(zlsExe, $"--config-path \"{configPath}\" --disable-lsp-logs")
{
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    UseShellExecute = false,
    WorkingDirectory = projectDir,
};
using var zls = Process.Start(psi)!;
zls.ErrorDataReceived += (_, _) => { };
zls.BeginErrorReadLine();

var lsp = new LspClient(zls.StandardInput.BaseStream, zls.StandardOutput.BaseStream);

var rootUri = new Uri(projectDir + Path.DirectorySeparatorChar).AbsoluteUri;
await lsp.Request("initialize", new JsonObject
{
    ["processId"] = Environment.ProcessId,
    ["rootUri"] = rootUri,
    ["workspaceFolders"] = new JsonArray(new JsonObject { ["uri"] = rootUri, ["name"] = "s1" }),
    ["capabilities"] = new JsonObject
    {
        ["textDocument"] = new JsonObject
        {
            ["completion"] = new JsonObject
            {
                ["completionItem"] = new JsonObject { ["snippetSupport"] = false },
            },
        },
        ["workspace"] = new JsonObject { ["configuration"] = false },
    },
});
lsp.Notify("initialized", new JsonObject());

var version = 1;
var edit = 0;
var (openText, pLine, pChar) = WithProbe(probes[0].Line, edit);
var coldStart = Stopwatch.StartNew();
lsp.Notify("textDocument/didOpen", new JsonObject
{
    ["textDocument"] = new JsonObject
    {
        ["uri"] = mainUri, ["languageId"] = "zig", ["version"] = version, ["text"] = openText,
    },
});

// Cold: keep asking at `app.` until the answer contains the whole barrel. The first answers can be
// empty while ZLS runs the build runner to learn that `app` is a module.
int coldPolls = 0, coldItems = 0;
double firstRequestMs = -1;
while (coldStart.Elapsed < TimeSpan.FromMinutes(5))
{
    var (ms, items) = await Complete(pLine, pChar);
    if (firstRequestMs < 0) firstRequestMs = ms;
    coldPolls++;
    coldItems = items;
    if (items >= expectedItems) break;
    await Task.Delay(100);
}
var coldMs = coldStart.Elapsed.TotalMilliseconds;
Console.WriteLine($"project   {Path.GetFileName(projectDir)}");
Console.WriteLine($"cold      {coldMs:F0} ms to a full `app.` list ({coldItems} items, {coldPolls} polls; first request answered in {firstRequestMs:F0} ms)");
if (coldItems < expectedItems) Console.WriteLine("WARNING   never saw the full barrel — results below are not meaningful");

foreach (var (name, line) in probes)
{
    var latencies = new List<double>();
    var counts = new HashSet<int>();
    for (var i = 0; i < samples; i++)
    {
        var (text, l, c) = WithProbe(line, ++edit);
        lsp.Notify("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = mainUri, ["version"] = ++version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
        });
        var (ms, items) = await Complete(l, c);
        latencies.Add(ms);
        counts.Add(items);
    }
    latencies.Sort();
    double P(double q) => latencies[Math.Min(latencies.Count - 1, (int)Math.Ceiling(q * latencies.Count) - 1)];
    Console.WriteLine($"{name,-40} n={samples}  p50 {P(0.50),6:F1} ms  p95 {P(0.95),6:F1} ms  max {latencies[^1],6:F1} ms  items {string.Join("/", counts)}  response {lsp.LastBodyBytes / 1024} KB");
}

zls.Refresh();
Console.WriteLine($"zls peak working set  {zls.PeakWorkingSet64 / (1024 * 1024)} MB");

await lsp.Request("shutdown", null);
lsp.Notify("exit", null);
if (!zls.WaitForExit(10_000)) zls.Kill();
File.Delete(configPath);

async Task<(double Ms, int Items)> Complete(int line, int character)
{
    var sw = Stopwatch.StartNew();
    var result = await lsp.Request("textDocument/completion", new JsonObject
    {
        ["textDocument"] = new JsonObject { ["uri"] = mainUri },
        ["position"] = new JsonObject { ["line"] = line, ["character"] = character },
    });
    sw.Stop();
    if (Environment.GetEnvironmentVariable("ZLS_BENCH_SHOW_ITEM") is not null && result is JsonObject { } ro && ro["items"] is JsonArray { Count: > 0 } ra)
        Console.WriteLine($"sample item: {ra[0]!.ToJsonString()}");
    var items = result switch
    {
        JsonArray a => a.Count,
        JsonObject o when o["items"] is JsonArray a => a.Count,
        _ => 0,
    };
    return (sw.Elapsed.TotalMilliseconds, items);
}

/// <summary>Minimal JSON-RPC over LSP's Content-Length framing. Answers every server-to-client
/// request with a null result so ZLS never blocks waiting on the client.</summary>
sealed class LspClient
{
    private readonly Stream _out;
    private readonly Stream _in;
    private readonly object _writeLock = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private int _nextId;
    /// <summary>Byte size of the most recent message body read from the server.</summary>
    public int LastBodyBytes;

    public LspClient(Stream stdin, Stream stdout)
    {
        _out = stdin;
        _in = stdout;
        new Thread(ReadLoop) { IsBackground = true }.Start();
    }

    public Task<JsonNode?> Request(string method, JsonNode? @params)
    {
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (_pending) { id = ++_nextId; _pending[id] = tcs; }
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params });
        return tcs.Task;
    }

    public void Notify(string method, JsonNode? @params) =>
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = @params });

    private void Send(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        lock (_writeLock)
        {
            _out.Write(header);
            _out.Write(body);
            _out.Flush();
        }
    }

    private void ReadLoop()
    {
        while (true)
        {
            var length = -1;
            string? line;
            while (!string.IsNullOrEmpty(line = ReadHeaderLine()))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line["Content-Length:".Length..].Trim());
            }
            if (line is null || length < 0) return;

            var body = new byte[length];
            _in.ReadExactly(body);
            LastBodyBytes = length;
            var msg = JsonNode.Parse(body)!.AsObject();

            if (msg["method"] is not null && msg["id"] is JsonNode serverId)
            {
                Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = serverId.DeepClone(), ["result"] = null });
            }
            else if (msg["id"] is JsonNode idNode && msg["method"] is null)
            {
                TaskCompletionSource<JsonNode?>? tcs;
                lock (_pending) { _pending.Remove(idNode.GetValue<int>(), out tcs); }
                if (msg["error"] is JsonNode err) tcs?.SetException(new InvalidOperationException(err.ToJsonString()));
                else tcs?.SetResult(msg["result"]?.DeepClone());
            }
        }
    }

    private string? ReadHeaderLine()
    {
        var sb = new StringBuilder();
        int b;
        while ((b = _in.ReadByte()) >= 0)
        {
            if (b == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)b);
        }
        return sb.Length == 0 ? null : sb.ToString();
    }
}
