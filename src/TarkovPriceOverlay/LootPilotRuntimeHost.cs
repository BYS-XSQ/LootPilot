using TarkovPriceOverlay.Configuration;
using TarkovPriceOverlay.Services;

namespace TarkovPriceOverlay;

internal sealed class LootPilotRuntimeHost : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private LootRuntimeControlEndpoint? _endpoint;
    private readonly LootRuntimeLaunchOptions _launchOptions;
    private LootStudioRuntimeSessionClient? _studioSession;
    private readonly AniPilotEventClient _aniPilotEvents;
    private ItemCatalogService? _catalog;
    private PriceHistoryService? _priceHistory;
    private ScanCoordinator? _scanCoordinator;
    private InventoryScanCoordinator? _inventoryCoordinator;
    private AppSettings? _settings;
    private LootPilotHotkeyService? _hotkeys;
    private volatile Task? _dataWarmup;
    private readonly object _priceGate = new();
    private int _scanBusy;
    private bool _paused;
    private bool _disposed;

    public LootPilotRuntimeHost(LootRuntimeLaunchOptions launchOptions, AniPilotEventClient aniPilotEvents)
        => (_launchOptions, _aniPilotEvents) = (launchOptions, aniPilotEvents);
    public async Task StartAsync()
    {
        var settings = AppSettings.Load();
        _settings = settings;
        var cache = new JsonItemCache(
            () => settings.ExpandedModeCachePath,
            () => settings.GameMode.Equals("PvP", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TarkovPriceOverlay", "items.json")
                : null);
        IPriceDataSource[] priceSources = [new EftarkovClient(settings), new TarkovDevClient(settings)];
        var typeMetadata = new ItemTypeMetadataClient(
            () => settings.GameMode, Path.GetDirectoryName(settings.ExpandedModeCachePath));
        _priceHistory = new PriceHistoryService(
            () => settings.GameMode,
            () => Path.GetDirectoryName(settings.ExpandedModeCachePath) ??
                  Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LootPilot"),
            () => settings.RefreshIntervalMinutes);
        _catalog = new ItemCatalogService(cache, priceSources, typeMetadata, _priceHistory);

        // Construct the same capture/OCR coordinators as the panel so the Runtime
        // owns the long-lived capability graph. No Window or overlay is created.
        var capture = new ScreenCaptureService(settings);
        var tesseract = new TesseractOcrService(settings);
        IOcrService ocr;
        if (settings.UseNeuralChineseOcr)
        {
            var paddle = new PaddleOcrService();
            _ = WarmUpOcrAsync(paddle);
            ocr = new HybridOcrService(paddle, tesseract);
        }
        else ocr = tesseract;
        _scanCoordinator = new ScanCoordinator(capture, ocr, _catalog, settings);
        _inventoryCoordinator = new InventoryScanCoordinator(capture, new InventoryGridDetector(settings),
            new InventoryOccupancyDetector(), (IOcrLayoutService)ocr, _catalog, settings);

        _hotkeys = new LootPilotHotkeyService(RunSingleScanAsync, RunInventoryScanAsync);
        _hotkeys.Initialize();

        _endpoint = new LootRuntimeControlEndpoint(HandleCommand);
        _endpoint.Start();
        _dataWarmup = InitializeDataAsync(settings);
        _ = _priceHistory.RunSyncAsync(_stopping.Token);
        if (!_launchOptions.HasStudioSession) throw new InvalidOperationException("Runtime mode missing --ipc-name or --session-token.");
        _studioSession = new LootStudioRuntimeSessionClient(_launchOptions, HandleCommand);
        await _studioSession.ConnectAsync();
    }

    private async Task InitializeDataAsync(AppSettings settings)
    {
        try
        {
            await _priceHistory!.LoadAsync(_stopping.Token);
            await _catalog!.InitializeAsync(_stopping.Token);
        }
        catch (OperationCanceledException) { }
        catch { /* Runtime remains connected and can use the local cache. */ }
    }

    private LootRuntimeControlResponse HandleCommand(string command)
    {
        switch ((command ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "status": return _paused ? LootRuntimeControlResponse.Paused : LootRuntimeControlResponse.Running;
            case "pause": _paused = true; return LootRuntimeControlResponse.Paused;
            case "resume": _paused = false; return LootRuntimeControlResponse.Running;
            case "reload-prices":
                lock (_priceGate) _dataWarmup = LoadPanelPricesAsync(_dataWarmup);
                return LootRuntimeControlResponse.Running;
            case "reload-hotkeys":
                try
                {
                    _hotkeys?.Reload();
                    return LootRuntimeControlResponse.Running;
                }
                catch (Exception ex) { return LootRuntimeControlResponse.Failed(ex.Message); }
            case "stop":
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    CloseRuntimeOverlays();
                    System.Windows.Application.Current.Shutdown();
                }));
                return LootRuntimeControlResponse.Running;
            default: return LootRuntimeControlResponse.Failed("未知 Runtime 命令。");
        }
    }

    private async Task LoadPanelPricesAsync(Task? prior)
    {
        await Task.Yield();
        if (prior != null) await prior;
        var token = _stopping.Token;
        while (Volatile.Read(ref _scanBusy) != 0) await Task.Delay(50,token);
        try
        {
            _settings!.GameMode = AppSettings.Load().GameMode;
            await _catalog!.ReloadCacheAsync(token);
            await _priceHistory!.LoadAsync(token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            _catalog!.ClearMode();
            LootRuntimeLog.Write($"[PRICES] {_settings?.GameMode} cache unavailable: {ex.GetType().Name}");
        }
    }

    private static async Task WarmUpOcrAsync(PaddleOcrService paddle)
    {
        try { await paddle.WarmUpAsync(); } catch { }
    }

    private async Task RunSingleScanAsync()
    {
        if (_paused || _dataWarmup is { IsCompleted: false } || Interlocked.Exchange(ref _scanBusy, 1) != 0) return;
        try
        {
            LootRuntimeLog.Write("[ACTION] Single scan begin");
            LootRuntimeLog.Write("[SCAN] Scan action invoked\n[SCAN] Capture begin");
            var captureCompleted = false;
            var result = await _aniPilotEvents.RunScanAsync(() => _scanCoordinator!.ScanAsync(() =>
            {
                captureCompleted = true;
                LootRuntimeLog.Write("[SCAN] Capture finished\n[OCR] OCR begin");
            }));
            if (!captureCompleted) LootRuntimeLog.Write("[SCAN] Capture finished (no candidate region)");
            LootRuntimeLog.Write("[OCR] OCR finished\n[OCR] Result count = " + (result.Item is null ? 0 : 1));
            if (result.Item is null)
            {
                LootRuntimeLog.Write($"[ACTION] Single scan no match confidence={result.Confidence:0.000}");
                return;
            }

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                LootRuntimeLog.Write("[OVERLAY] Show requested");
                var overlay = new OverlayWindow(result.Item, _settings!.OverlayDurationMs,
                    _priceHistory!.GetStats(result.Item.Id), _settings.ShowPriceVolatility,
                    _settings.VolatilityThresholdPercent, _settings.IntelligenceCenterLevel,
                    _settings.HideoutManagementLevel, QuestBook.Marks(_settings.GameMode).GetValueOrDefault(result.Item.Id));
                if (_settings.UseFixedOverlayPosition) overlay.ShowAtConfiguredPosition(_settings);
                else overlay.ShowNearCursor();
                LootRuntimeLog.Write($"[OVERLAY] Window created handle={new System.Windows.Interop.WindowInteropHelper(overlay).Handle}\n[OVERLAY] Show success visible={overlay.IsVisible}");
            });
            LootRuntimeLog.Write($"[ACTION] Single scan result={result.Item.Name}");
        }
        finally { Interlocked.Exchange(ref _scanBusy, 0); }
    }

    private async Task RunInventoryScanAsync()
    {
        if (_paused || _dataWarmup is { IsCompleted: false } || Interlocked.Exchange(ref _scanBusy, 1) != 0) return;
        try
        {
            LootRuntimeLog.Write("[ACTION] Inventory scan begin");
            LootRuntimeLog.Write("[SCAN] Inventory scan action invoked\n[SCAN] Capture and OCR begin");
            var items = await _aniPilotEvents.RunScanAsync(() => _inventoryCoordinator!.ScanAsync());
            LootRuntimeLog.Write($"[OCR] Inventory OCR finished\n[OCR] Result count = {items.Count}");
            if (items.Count == 0)
            {
                LootRuntimeLog.Write("[ACTION] Inventory scan no match");
                return;
            }

            var marks = QuestBook.Marks(_settings!.GameMode);
                var suggestions = _settings.EnableSwapSuggestions
                ? new LootSwapSuggestionService().Build(items, _settings.MinimumSwapGain, protectedItems:marks.Keys.ToHashSet())
                : [];
            var stats = items.Select(item => _priceHistory!.GetStats(item.Item.Id))
                .Where(item => item is not null)
                .GroupBy(item => item!.ItemId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First()!, StringComparer.OrdinalIgnoreCase);
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                LootRuntimeLog.Write("[OVERLAY] Show requested");
                var overlay = new InventoryOverlayWindow(items, _settings.InventoryOverlayDurationMs,
                    _settings.MinimumDisplayPrice, suggestions, stats,
                    _settings.ShowPriceVolatility, _settings.VolatilityThresholdPercent, marks);
                overlay.Show();
                LootRuntimeLog.Write($"[OVERLAY] Window created handle={new System.Windows.Interop.WindowInteropHelper(overlay).Handle}\n[OVERLAY] Show success visible={overlay.IsVisible}");
            });
            LootRuntimeLog.Write($"[ACTION] Inventory scan result-count={items.Count}");
        }
        finally { Interlocked.Exchange(ref _scanBusy, 0); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping.Cancel();
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(CloseRuntimeOverlays);
        }
        catch { }
        _hotkeys?.Dispose();
        _endpoint?.Dispose();
        _studioSession?.Dispose();
        try { _dataWarmup?.Wait(300); } catch { }
        _stopping.Dispose();
    }

    private static void CloseRuntimeOverlays()
    {
        foreach (var window in System.Windows.Application.Current.Windows
                     .OfType<System.Windows.Window>()
                     .Where(window => window is OverlayWindow or InventoryOverlayWindow)
                     .ToArray())
            window.Close();
    }
}
