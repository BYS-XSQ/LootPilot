using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace TarkovPriceOverlay;

internal sealed class AniPilotEventClient : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly Channel<PendingEvent> _outbound = Channel.CreateBounded<PendingEvent>(
        new BoundedChannelOptions(AniPilotEventSettings.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    private readonly HashSet<string> _reportedRejections = new(StringComparer.Ordinal);
    private Task? _connectionLoop;
    private long _connectionGeneration;
    private int _ready;
    private int _started;
    private int _disposed;
    private int _offlineEventReported;
    private int _queueFullReported;
    private int _offlineStateReported;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _connectionLoop = Task.Run(() => RunConnectionLoopAsync(_stopping.Token));
    }

    public Task<T> RunScanAsync<T>(Func<Task<T>> scanOperation)
        => RunScanCoreAsync(scanOperation);

    private async Task<T> RunScanCoreAsync<T>(Func<Task<T>> scanOperation)
    {
        Publish(AniPilotEventSettings.ScanStarted);
        try
        {
            var result = await scanOperation();
            Publish(AniPilotEventSettings.ScanCompleted);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            Publish(AniPilotEventSettings.ScanFailed);
            throw;
        }
    }

    private void Publish(string eventName)
    {
        if (Volatile.Read(ref _ready) == 0)
        {
            if (Interlocked.Exchange(ref _offlineEventReported, 1) == 0)
                Trace.WriteLine("[AniPilot] scan event dropped while disconnected.");
            return;
        }

        var pending = new PendingEvent(Volatile.Read(ref _connectionGeneration), eventName);
        if (!_outbound.Writer.TryWrite(pending))
        {
            if (Interlocked.Exchange(ref _queueFullReported, 1) == 0)
                Trace.WriteLine("[AniPilot] bounded event queue is full; event dropped.");
            return;
        }

        Interlocked.Exchange(ref _queueFullReported, 0);
    }

    private async Task RunConnectionLoopAsync(CancellationToken stoppingToken)
    {
        var backoffIndex = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            ClientWebSocket? socket = null;
            try
            {
                socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = AniPilotEventSettings.KeepAliveInterval;
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    connectTimeout.CancelAfter(AniPilotEventSettings.ConnectTimeout);
                    await socket.ConnectAsync(AniPilotEventSettings.Endpoint, connectTimeout.Token);
                }

                await SendJsonAsync(socket, new
                {
                    type = "hello",
                    protocol = AniPilotEventSettings.Protocol,
                    source = AniPilotEventSettings.Source,
                    client_version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown"
                }, stoppingToken);

                using (var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    handshakeTimeout.CancelAfter(AniPilotEventSettings.HandshakeTimeout);
                    var response = await ReceiveTextMessageAsync(socket, handshakeTimeout.Token);
                    if (!IsAcceptedHandshake(response))
                        throw new WebSocketException("AniPilot handshake was not accepted.");
                }

                var generation = Interlocked.Increment(ref _connectionGeneration);
                Volatile.Write(ref _ready, 1);
                Interlocked.Exchange(ref _offlineEventReported, 0);
                Interlocked.Exchange(ref _offlineStateReported, 0);
                backoffIndex = 0;
                Trace.WriteLine("[AniPilot] event connection accepted.");

                using var connectionLifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var sender = SendLoopAsync(socket, generation, connectionLifetime.Token);
                var receiver = ReceiveLoopAsync(socket, connectionLifetime.Token);
                await Task.WhenAny(sender, receiver);
                connectionLifetime.Cancel();
                await Task.WhenAll(sender, receiver);

                if (!stoppingToken.IsCancellationRequested)
                    throw new WebSocketException("AniPilot event connection closed.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                ReportDisconnected();
            }
            finally
            {
                Volatile.Write(ref _ready, 0);
                Interlocked.Increment(ref _connectionGeneration);
                if (socket is not null)
                {
                    await CloseNormallyAsync(socket);
                    socket.Dispose();
                }
            }

            if (stoppingToken.IsCancellationRequested) break;
            try
            {
                await Task.Delay(AniPilotEventSettings.ReconnectBackoff[backoffIndex], stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            backoffIndex = Math.Min(backoffIndex + 1, AniPilotEventSettings.ReconnectBackoff.Length - 1);
        }
    }

    private async Task SendLoopAsync(
        ClientWebSocket socket, long generation, CancellationToken cancellationToken)
    {
        await foreach (var pending in _outbound.Reader.ReadAllAsync(cancellationToken))
        {
            if (pending.Generation != generation || Volatile.Read(ref _ready) == 0)
                continue;

            await SendJsonAsync(socket, new
            {
                type = "event",
                @event = pending.Name,
                data = new { }
            }, cancellationToken);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var json = await ReceiveTextMessageAsync(socket, cancellationToken);
            if (json is null) return;

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (ReadString(root, "type") != "rejected") continue;

            var eventName = ReadString(root, "event") ?? "unknown";
            lock (_reportedRejections)
            {
                if (_reportedRejections.Add(eventName))
                    Trace.WriteLine($"[AniPilot] event rejected: {eventName}.");
            }
        }
    }

    private static bool IsAcceptedHandshake(string? json)
    {
        if (json is null) return false;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return ReadString(root, "type") == "accepted" &&
               ReadString(root, "protocol") == AniPilotEventSettings.Protocol &&
               ReadString(root, "source") == AniPilotEventSettings.Source;
    }

    private static string? ReadString(JsonElement root, string property)
        => root.ValueKind == JsonValueKind.Object &&
           root.TryGetProperty(property, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static async Task SendJsonAsync(
        ClientWebSocket socket, object payload, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (bytes.Length > AniPilotEventSettings.MaximumMessageBytes)
            throw new WebSocketException("AniPilot message exceeded the protocol limit.");
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text,
            true, cancellationToken);
    }

    private static async Task<string?> ReceiveTextMessageAsync(
        ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        var buffer = new byte[AniPilotEventSettings.ReceiveBufferBytes];
        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            if (result.MessageType != WebSocketMessageType.Text)
                throw new WebSocketException("AniPilot only accepts text frames.");

            message.Write(buffer, 0, result.Count);
            if (message.Length > AniPilotEventSettings.MaximumMessageBytes)
                throw new WebSocketException("AniPilot response exceeded the protocol limit.");
            if (result.EndOfMessage) break;
        }

        return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
    }

    private void ReportDisconnected()
    {
        Volatile.Write(ref _ready, 0);
        if (Interlocked.Exchange(ref _offlineStateReported, 1) == 0)
            Trace.WriteLine("[AniPilot] event API unavailable; reconnect scheduled.");
    }

    private static async Task CloseNormallyAsync(ClientWebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var timeout = new CancellationTokenSource(AniPilotEventSettings.CloseTimeout);
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,
                "LootPilot exiting or reconnecting", timeout.Token);
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _outbound.Writer.TryComplete();
        _stopping.Cancel();
        try { _connectionLoop?.Wait(AniPilotEventSettings.ShutdownWait); }
        catch (Exception) { }
        _stopping.Dispose();
    }

    private readonly record struct PendingEvent(long Generation, string Name);
}

internal static class AniPilotEventSettings
{
    internal static readonly Uri Endpoint = new("ws://127.0.0.1:17342/events");
    internal const string Protocol = "anipilot.event.v1";
    internal const string Source = "lootpilot";
    internal const string ScanStarted = "lootpilot.scan.started";
    internal const string ScanCompleted = "lootpilot.scan.completed";
    internal const string ScanFailed = "lootpilot.scan.failed";
    internal const int MaximumMessageBytes = 8 * 1024;
    internal const int QueueCapacity = 8;
    internal const int ReceiveBufferBytes = 1024;
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan ShutdownWait = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan[] ReconnectBackoff =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10)
    ];
}
