using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace TarkovPriceOverlay;

internal static class RuntimeProtocol
{
    public const int Version = 1;

    public static string RuntimePipeName(string moduleId) =>
        "pilotstudio.runtime." + NormalizeModuleId(moduleId) + ".v1";

    public static string UiPipeName(string moduleId) =>
        "pilotstudio.ui." + NormalizeModuleId(moduleId) + ".v1";

    public static string NormalizeModuleId(string moduleId) =>
        (moduleId ?? string.Empty).Trim().ToLowerInvariant();
}

internal sealed class LootRuntimeControlEndpoint : IDisposable
{
    private const string ModuleId = "lootpilot";
    private readonly string _pipeName = RuntimeProtocol.RuntimePipeName(ModuleId);
    private readonly Func<string, LootRuntimeControlResponse> _handler;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;

    public LootRuntimeControlEndpoint(Func<string, LootRuntimeControlResponse> handler) => _handler = handler;

    public void Start() => _loop = Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(_stopping.Token);
                await HandleConnectionAsync(pipe, _stopping.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) when (!_stopping.IsCancellationRequested) { }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "hello",
            protocolVersion = RuntimeProtocol.Version,
            moduleId = ModuleId
        }));

        var ack = DeserializeHandshake(await reader.ReadLineAsync(cancellationToken));
        if (ack is null || !string.Equals(ack.Type, "ack", StringComparison.OrdinalIgnoreCase)
            || ack.ProtocolVersion != RuntimeProtocol.Version
            || !string.Equals(RuntimeProtocol.NormalizeModuleId(ack.ModuleId), ModuleId, StringComparison.Ordinal)) return;

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "ready",
            protocolVersion = RuntimeProtocol.Version,
            moduleId = ModuleId
        }));
        var line = await reader.ReadLineAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(line)) return;
        var request = JsonSerializer.Deserialize<LootRuntimeControlRequest>(line);
        await writer.WriteLineAsync(JsonSerializer.Serialize(_handler(request?.Command ?? string.Empty)));
    }

    private static RuntimeHandshakeMessage? DeserializeHandshake(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonSerializer.Deserialize<RuntimeHandshakeMessage>(line); }
        catch { return null; }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        try { _loop?.Wait(300); } catch { }
        _stopping.Dispose();
    }
}

internal sealed class RuntimeHandshakeMessage
{
    public string Type { get; set; } = string.Empty;
    public int ProtocolVersion { get; set; }
    public string ModuleId { get; set; } = string.Empty;
}

internal sealed class LootRuntimeControlRequest { public string Command { get; set; } = string.Empty; }

internal sealed class LootRuntimeControlResponse
{
    public bool Ok { get; init; }
    public string State { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;

    public static LootRuntimeControlResponse Running => new() { Ok = true, State = "running" };
    public static LootRuntimeControlResponse Paused => new() { Ok = true, State = "paused" };
    public static LootRuntimeControlResponse Failed(string error) => new() { Ok = false, State = "faulted", Error = error };
}

internal static class LootRuntimeControlClient
{
    public static async Task<LootRuntimeControlResponse> SendAsync(string command)
    {
        using var pipe = new NamedPipeClientStream(".", RuntimeProtocol.RuntimePipeName("lootpilot"),
            PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            type = "ack", protocolVersion = RuntimeProtocol.Version, moduleId = "lootpilot"
        }));
        _ = await reader.ReadLineAsync(timeout.Token);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new LootRuntimeControlRequest { Command = command }));
        var responseLine = await reader.ReadLineAsync(timeout.Token);
        return string.IsNullOrWhiteSpace(responseLine)
            ? LootRuntimeControlResponse.Failed("Runtime 未返回命令结果。")
            : JsonSerializer.Deserialize<LootRuntimeControlResponse>(responseLine)
              ?? LootRuntimeControlResponse.Failed("Runtime 返回了无效命令结果。");
    }
}

internal sealed class LootUiSingleInstanceEndpoint : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly Action _activate;
    private Task? _loop;

    public LootUiSingleInstanceEndpoint(Action activate) => _activate = activate;

    public void Start() => _loop = Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(RuntimeProtocol.UiPipeName("lootpilot"), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(_stopping.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                await reader.ReadLineAsync(_stopping.Token);
                _activate();
                await writer.WriteLineAsync("{\"ok\":true}");
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) when (!_stopping.IsCancellationRequested) { }
        }
    }

    public static async Task<bool> ActivateExistingAsync()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", RuntimeProtocol.UiPipeName("lootpilot"), PipeDirection.InOut, PipeOptions.Asynchronous);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await pipe.ConnectAsync(timeout.Token);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
            await writer.WriteLineAsync("{\"command\":\"activate\"}");
            await reader.ReadLineAsync(timeout.Token);
            return true;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        try { _loop?.Wait(300); } catch { }
        _stopping.Dispose();
    }
}
