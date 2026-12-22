using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace TarkovPriceOverlay;

internal static class LootRuntimeLog
{
    public static void Write(string message)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LootPilot", "logs", "runtime.log");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }
}

internal sealed class LootRuntimeLaunchOptions
{
    public bool RuntimeMode { get; private set; }
    public string IpcName { get; private set; } = string.Empty;
    public string SessionToken { get; private set; } = string.Empty;
    public bool HasStudioSession => RuntimeMode && !string.IsNullOrWhiteSpace(IpcName) && !string.IsNullOrWhiteSpace(SessionToken);
    public static LootRuntimeLaunchOptions Parse(IEnumerable<string> args)
    {
        var values = args.ToArray(); var result = new LootRuntimeLaunchOptions { RuntimeMode = values.Any(x => string.Equals(x, "--runtime", StringComparison.OrdinalIgnoreCase)) };
        for (var i = 0; i + 1 < values.Length; i++)
        {
            if (string.Equals(values[i], "--ipc-name", StringComparison.OrdinalIgnoreCase)) result.IpcName = values[++i];
            else if (string.Equals(values[i], "--session-token", StringComparison.OrdinalIgnoreCase)) result.SessionToken = values[++i];
        }
        return result;
    }
}

internal sealed class LootStudioRuntimeSessionClient : IDisposable
{
    private readonly LootRuntimeLaunchOptions options; private readonly Func<string, LootRuntimeControlResponse> handler;
    private readonly CancellationTokenSource stopping = new(); private NamedPipeClientStream? pipe; private StreamReader? reader; private StreamWriter? writer; private Task? loop;
    public LootStudioRuntimeSessionClient(LootRuntimeLaunchOptions options, Func<string, LootRuntimeControlResponse> handler) { this.options = options; this.handler = handler; }
    public async Task ConnectAsync()
    {
        Log($"[IPC] PipeName={options.IpcName}\n[IPC] Connecting...");
        pipe = new NamedPipeClientStream(".", options.IpcName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await pipe.ConnectAsync(timeout.Token);
        reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true); writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        Log("[IPC] Connected\n[IPC] Sending HELLO");
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { type="hello", protocolVersion=RuntimeProtocol.Version, moduleId="lootpilot", moduleVersion=Assembly.GetExecutingAssembly().GetName().Version?.ToString(), pid=Process.GetCurrentProcess().Id, sessionToken=options.SessionToken }));
        var ack = JsonSerializer.Deserialize<JsonElement>(await reader.ReadLineAsync(stopping.Token) ?? "{}");
        if (!ack.TryGetProperty("accepted", out var accepted) || !accepted.GetBoolean()) throw new InvalidOperationException("Runtime ACK was rejected.");
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { type="ready", protocolVersion=RuntimeProtocol.Version, moduleId="lootpilot", sessionToken=options.SessionToken }));
        Log("[IPC] ACK received\n[RUNTIME] Ready"); loop = Task.Run(LoopAsync);
    }
    private async Task LoopAsync() { try { while (!stopping.IsCancellationRequested) { var line=await reader!.ReadLineAsync(stopping.Token); if(string.IsNullOrWhiteSpace(line)) break; var request=JsonSerializer.Deserialize<LootRuntimeControlRequest>(line,new JsonSerializerOptions{PropertyNameCaseInsensitive=true}); await writer!.WriteLineAsync(JsonSerializer.Serialize(handler(request?.Command??""))); } } catch(Exception ex) when(ex is not OperationCanceledException) { Log("[IPC] Command loop failed " + ex); } }
    public void Dispose() { stopping.Cancel(); try { writer?.Dispose(); } catch{} try { reader?.Dispose(); } catch{} try { pipe?.Dispose(); } catch{} stopping.Dispose(); }
    private static void Log(string message) => LootRuntimeLog.Write(message);
}
