using System.Windows;
using TarkovPriceOverlay.Configuration;
using TarkovPriceOverlay.Services;

namespace TarkovPriceOverlay;

public partial class App : System.Windows.Application
{
    private FileStream? _instanceLock;
    private LootPilotRuntimeHost? _runtime;
    private LootUiSingleInstanceEndpoint? _uiEndpoint;
    private AniPilotEventClient? _aniPilotEvents;
    public static bool IsPanelMode { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var launchOptions = LootRuntimeLaunchOptions.Parse(e.Args);
        var runtimeMode = launchOptions.RuntimeMode;
        LootRuntimeLog.Write($"[BOOT] LootPilot\n[BOOT] PID={Environment.ProcessId}\n[BOOT] Args={string.Join(' ', e.Args)}\n[BOOT] RuntimeMode={runtimeMode}\n[BOOT] IpcName={launchOptions.IpcName}\n[BOOT] SessionTokenReceived={!string.IsNullOrWhiteSpace(launchOptions.SessionToken)}");
        var panelMode = !runtimeMode;
        IsPanelMode = panelMode && e.Args.Any(arg => string.Equals(arg, "--open-ui", StringComparison.OrdinalIgnoreCase));
        var lockPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LootPilot", runtimeMode ? "runtime.lock" : "panel.lock");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
            _instanceLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            var fallback = Path.Combine(Path.GetTempPath(), "PilotStudio", runtimeMode ? "lootpilot.runtime.lock" : "lootpilot.panel.lock");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
                _instanceLock = new FileStream(fallback, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch
            {
                if (panelMode) await LootUiSingleInstanceEndpoint.ActivateExistingAsync();
                Shutdown();
                return;
            }
        }
        catch (IOException)
        {
            if (panelMode) await LootUiSingleInstanceEndpoint.ActivateExistingAsync();
            Shutdown();
            return;
        }
        base.OnStartup(e);
        _aniPilotEvents = new AniPilotEventClient();
        _aniPilotEvents.Start();
        if (runtimeMode)
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            try
            {
                _runtime = new LootPilotRuntimeHost(launchOptions, _aniPilotEvents);
                await _runtime.StartAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }

        var settings = AppSettings.Load();
        AppThemeManager.Apply(settings.Theme);
        var cache = new JsonItemCache(
            () => settings.ExpandedModeCachePath,
            () => settings.GameMode.Equals("PvP", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TarkovPriceOverlay", "items.json")
                : null);
        IPriceDataSource[] priceSources =
        [
            new EftarkovClient(settings),
            new TarkovDevClient(settings)
        ];
        var typeMetadata = new ItemTypeMetadataClient(
            () => settings.GameMode,
            Path.GetDirectoryName(settings.ExpandedModeCachePath));
        var priceHistory = new PriceHistoryService(
            () => settings.GameMode,
            () => Path.GetDirectoryName(settings.ExpandedModeCachePath) ??
                  Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                      "LootPilot"),
            () => settings.RefreshIntervalMinutes);
        var catalog = new ItemCatalogService(cache, priceSources, typeMetadata, priceHistory);
        var capture = new ScreenCaptureService(settings);
        var tesseract = new TesseractOcrService(settings);
        IOcrService ocr;
        if (settings.UseNeuralChineseOcr)
        {
            var paddle = new PaddleOcrService();
            _ = WarmUpOcrAsync(paddle);
            ocr = new HybridOcrService(paddle, tesseract);
        }
        else
        {
            ocr = tesseract;
        }
        var coordinator = new ScanCoordinator(capture, ocr, catalog, settings);
        var inventoryCoordinator = new InventoryScanCoordinator(
            capture,
            new InventoryGridDetector(settings),
            new InventoryOccupancyDetector(),
            (IOcrLayoutService)ocr,
            catalog,
            settings);
        var window = new MainWindow(settings, catalog, coordinator, inventoryCoordinator,
            new ScanHistoryService(), new FavoriteItemService(), priceHistory, _aniPilotEvents);
        window.Show();
        _uiEndpoint = new LootUiSingleInstanceEndpoint(() => Dispatcher.BeginInvoke(new Action(() =>
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        })));
        _uiEndpoint.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _uiEndpoint?.Dispose();
        _runtime?.Dispose();
        _aniPilotEvents?.Dispose();
        _instanceLock?.Dispose();
        base.OnExit(e);
    }

    private static async Task WarmUpOcrAsync(PaddleOcrService paddle)
    {
        try { await paddle.WarmUpAsync(); }
        catch { /* A real scan can still fall back to Tesseract. */ }
    }
}
