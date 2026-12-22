using System.Windows.Interop;
using TarkovPriceOverlay.Configuration;
using TarkovPriceOverlay.Interop;

namespace TarkovPriceOverlay;

// The runtime owns global input. A control panel is optional and must never be
// the thing that keeps the module's hotkeys alive.
internal sealed class LootPilotHotkeyService : IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExToolWindow = 0x00000080;
    private readonly Func<Task> _singleScan;
    private readonly Func<Task> _inventoryScan;
    private readonly GlobalHotkey _single = new();
    private readonly GlobalHotkey _inventory = new();
    private readonly HwndSource _messageWindow;
    private bool _disposed;

    public LootPilotHotkeyService(Func<Task> singleScan, Func<Task> inventoryScan)
    {
        _singleScan = singleScan;
        _inventoryScan = inventoryScan;
        _messageWindow = new HwndSource(new HwndSourceParameters("LootPilot.Runtime.Hotkeys")
        {
            PositionX = -32000,
            PositionY = -32000,
            Width = 1,
            Height = 1,
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExToolWindow
        });
        _single.Pressed += OnSinglePressed;
        _inventory.Pressed += OnInventoryPressed;
    }

    public void Initialize() => Register(AppSettings.Load());

    public void Reload() => Register(AppSettings.Load());

    private void Register(AppSettings settings)
    {
        var single = GlobalHotkey.Normalize(settings.Hotkey);
        var inventory = GlobalHotkey.Normalize(settings.InventoryHotkey);
        if (single.Equals(inventory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("两个快捷键不能相同。");

        _single.Unregister();
        _inventory.Unregister();
        try
        {
            _single.Register(_messageWindow.Handle, _messageWindow, single);
            _inventory.Register(_messageWindow.Handle, _messageWindow, inventory);
            LootRuntimeLog.Write($"[HOTKEY] {single} registered host={_messageWindow.Handle} thread={Environment.CurrentManagedThreadId}");
            LootRuntimeLog.Write($"[HOTKEY] {inventory} registered host={_messageWindow.Handle} thread={Environment.CurrentManagedThreadId}");
        }
        catch (Exception ex)
        {
            _single.Unregister();
            _inventory.Unregister();
            LootRuntimeLog.Write("[HOTKEY] Registration failed\n" + ex);
            throw;
        }
    }

    private async void OnSinglePressed(object? sender, EventArgs e)
    {
        try
        {
            LootRuntimeLog.Write("[HOTKEY EVENT] Single scan received");
            await _singleScan();
        }
        catch (Exception ex) { LootRuntimeLog.Write("[HOTKEY] Single scan failed\n" + ex); }
    }

    private async void OnInventoryPressed(object? sender, EventArgs e)
    {
        try
        {
            LootRuntimeLog.Write("[HOTKEY EVENT] Inventory scan received");
            await _inventoryScan();
        }
        catch (Exception ex) { LootRuntimeLog.Write("[HOTKEY] Inventory scan failed\n" + ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _single.Dispose();
        _inventory.Dispose();
        _messageWindow.Dispose();
    }
}
