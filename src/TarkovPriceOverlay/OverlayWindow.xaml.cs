using System.Windows;
using System.Windows.Threading;
using TarkovPriceOverlay.Configuration;
using TarkovPriceOverlay.Interop;
using TarkovPriceOverlay.Models;
using TarkovPriceOverlay.Services;
using WinForms = System.Windows.Forms;

namespace TarkovPriceOverlay;

public partial class OverlayWindow : Window
{
    private readonly int _durationMs;
    public OverlayWindow(ItemPrice item, int durationMs, PriceStats? stats = null,
        bool showVolatility = true, int volatilityThresholdPercent = 10,
        int intelligenceCenter = 0, int hideoutManagement = 0, string[]? marks=null)
    {
        InitializeComponent();
        _durationMs = durationMs;
        NameText.Text = item.Name;
        if(marks is {Length:>0})
        {
            TaskText.Visibility=Visibility.Visible;
            TaskText.Text=string.Join("\n",marks.Take(4).Select(x=>"◆ "+x))+(marks.Length>4?$"\n另有 {marks.Length-4} 项需求":"");
        }
        FleaText.Text = Money(item.FleaPrice);
        FleaChangeText.Text = showVolatility
            ? PriceVolatilityFormatter.Format(stats?.Change24h, volatilityThresholdPercent) ?? ""
            : "";
        TraderText.Text = Money(item.TraderPrice);
        TraderNameText.Text = item.TraderName ?? "—";
        SaleEstimateText.Text = FleaFeeCalculator.Describe(item, intelligenceCenter, hideoutManagement);
        PerSlotText.Text = $"每格 {Money(item.PricePerSlot)} · {item.Width}×{item.Height}";
        UsageText.Text = marks is {Length:>0} ? "物资追踪" : "";
        SourceInitialized += (_, _) =>
            DpiWindowPositioning.MakeClickThrough(this);
    }

    public void ShowNearCursor()
    {
        var cursor = WinForms.Cursor.Position;
        var area = WinForms.Screen.FromPoint(cursor).WorkingArea;
        Show();
        PositionNear(cursor, area);
        Dispatcher.BeginInvoke(() => PositionNear(cursor, area), DispatcherPriority.Loaded);
        StartTimer();
    }

    public void ShowAtConfiguredPosition(AppSettings settings)
    {
        var screen = WinForms.Screen.AllScreens.FirstOrDefault(candidate =>
                         candidate.DeviceName.Equals(settings.FixedOverlayScreen,
                             StringComparison.OrdinalIgnoreCase))
                     ?? WinForms.Screen.PrimaryScreen
                     ?? WinForms.Screen.AllScreens[0];
        var area = screen.WorkingArea;
        var xRatio = Math.Clamp(settings.FixedOverlayXRatio, 0d, 1d);
        var yRatio = Math.Clamp(settings.FixedOverlayYRatio, 0d, 1d);
        Show();
        PositionAtRatio(area, xRatio, yRatio);
        Dispatcher.BeginInvoke(() => PositionAtRatio(area, xRatio, yRatio), DispatcherPriority.Loaded);
        StartTimer();
    }

    private void PositionNear(System.Drawing.Point cursor, System.Drawing.Rectangle area)
    {
        var bounds = DpiWindowPositioning.GetPhysicalBounds(this);
        var left = Math.Clamp(cursor.X + 24, area.Left + 8,
            Math.Max(area.Left + 8, area.Right - bounds.Width - 8));
        var top = Math.Clamp(cursor.Y + 24, area.Top + 8,
            Math.Max(area.Top + 8, area.Bottom - bounds.Height - 8));
        DpiWindowPositioning.MovePhysical(this, left, top);
    }

    private void PositionAtRatio(System.Drawing.Rectangle area, double xRatio, double yRatio)
    {
        var bounds = DpiWindowPositioning.GetPhysicalBounds(this);
        var left = Math.Clamp((int)Math.Round(area.Left + area.Width * xRatio), area.Left + 8,
            Math.Max(area.Left + 8, area.Right - bounds.Width - 8));
        var top = Math.Clamp((int)Math.Round(area.Top + area.Height * yRatio), area.Top + 8,
            Math.Max(area.Top + 8, area.Bottom - bounds.Height - 8));
        DpiWindowPositioning.MovePhysical(this, left, top);
    }

    private void StartTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_durationMs) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
    }

    private static string Money(int? value) => value is > 0
        ? $"{value.Value / 10_000d:0.##}万 ₽"
        : "--";
}
