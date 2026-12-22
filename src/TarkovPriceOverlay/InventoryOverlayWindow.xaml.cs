using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TarkovPriceOverlay.Interop;
using TarkovPriceOverlay.Models;
using TarkovPriceOverlay.Services;
using WinForms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace TarkovPriceOverlay;

public partial class InventoryOverlayWindow : Window
{
    private readonly IReadOnlyList<DetectedInventoryItem> _items;
    private readonly IReadOnlyDictionary<string,string[]> _marks;
    private readonly int _durationMs;
    private readonly int _minimumDisplayPrice;
    private readonly IReadOnlyList<LootSwapSuggestion> _suggestions;
    private readonly IReadOnlyDictionary<string, PriceStats> _priceStats;
    private readonly bool _showVolatility;
    private readonly int _volatilityThresholdPercent;

    public InventoryOverlayWindow(IReadOnlyList<DetectedInventoryItem> items, int durationMs,
        int minimumDisplayPrice = 0,
        IReadOnlyList<LootSwapSuggestion>? suggestions = null,
        IReadOnlyDictionary<string, PriceStats>? priceStats = null,
        bool showVolatility = true, int volatilityThresholdPercent = 10, IReadOnlyDictionary<string,string[]>? marks=null)
    {
        InitializeComponent();
        _marks=marks??new Dictionary<string,string[]>();
        (_items, _durationMs, _minimumDisplayPrice) = (items, durationMs, minimumDisplayPrice);
        _suggestions = suggestions ?? [];
        _priceStats = priceStats ?? new Dictionary<string, PriceStats>(StringComparer.OrdinalIgnoreCase);
        _showVolatility = showVolatility;
        _volatilityThresholdPercent = volatilityThresholdPercent;
        var point = items.Count > 0
            ? new System.Drawing.Point(items[0].ScreenBounds.X, items[0].ScreenBounds.Y)
            : WinForms.Cursor.Position;
        var screen = WinForms.Screen.FromPoint(point).Bounds;
        SourceInitialized += (_, _) =>
        {
            DpiWindowPositioning.MakeClickThrough(this);
            DpiWindowPositioning.SetPhysicalBounds(this, screen);
        };
        Loaded += (_, _) =>
        {
            DpiWindowPositioning.SetPhysicalBounds(this, screen);
            UpdateLayout();
            Populate(screen.Left, screen.Top, DpiWindowPositioning.DeviceToDip(this));
        };
    }

    private void Populate(int originX, int originY, Matrix deviceToDip)
    {
        AddSwapSuggestions(originX, originY, deviceToDip);
        foreach (var detected in _items)
        {
            var tracked=_marks.TryGetValue(detected.Item.Id,out var labels);
            if (!tracked && (detected.Item.BestPrice ?? 0) < _minimumDisplayPrice) continue;
            var lines = new StackPanel();
            if(tracked)lines.Children.Add(PriceLine(labels!.Length>1?$"◆ 追踪 {labels.Length}":"◆ 追踪",MediaColor.FromRgb(114,229,208)));
            var change = _showVolatility && _priceStats.TryGetValue(detected.Item.Id, out var stats)
                ? PriceVolatilityFormatter.Format(stats.Change24h, _volatilityThresholdPercent)
                : null;
            if (detected.Item.FleaPrice is int flea && flea > 0)
                lines.Children.Add(PriceLine($"跳 {FormatPrice(flea)} {change ?? ""}".TrimEnd(),
                    MediaColor.FromRgb(217, 189, 119)));
            if (detected.Item.TraderPrice is int trader && trader > 0)
                lines.Children.Add(PriceLine($"商 {FormatPrice(trader)}", MediaColor.FromRgb(181, 185, 162)));
            if (lines.Children.Count == 0) continue;
            var label = new Border
            {
                Background = new SolidColorBrush(MediaColor.FromArgb(232, 10, 12, 11)),
                BorderBrush = new SolidColorBrush(tracked?MediaColor.FromRgb(114,229,208):MediaColor.FromArgb(215, 141, 123, 85)),
                BorderThickness = new Thickness(2, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(3, 1, 4, 1),
                Child = tracked ? null : lines
            };
            if(tracked)label.Child=new Viewbox {Child=lines,StretchDirection=StretchDirection.DownOnly,MaxHeight=Math.Max(10,detected.ScreenBounds.Height*deviceToDip.M22-8),MaxWidth=Math.Max(15,detected.ScreenBounds.Width*deviceToDip.M11-12)};
            label.Measure(new System.Windows.Size(
                double.PositiveInfinity, double.PositiveInfinity));
            var anchor = deviceToDip.Transform(new WpfPoint(
                detected.ScreenBounds.Left - originX + 2,
                detected.ScreenBounds.Bottom - originY - 2));
            Canvas.SetLeft(label, anchor.X);
            Canvas.SetTop(label, anchor.Y - label.DesiredSize.Height);
            OverlayCanvas.Children.Add(label);
        }
        AddSummary(deviceToDip);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_durationMs) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
    }

    private void AddSwapSuggestions(int originX, int originY, Matrix deviceToDip)
    {
        foreach (var suggestion in _suggestions)
        {
            AddSuggestionOutline(suggestion.Take.ScreenBounds, originX, originY,
                deviceToDip, MediaColor.FromRgb(91, 199, 137),
                $"{SuggestionNumber(suggestion.Number)} 换入 +{FormatPrice(suggestion.Gain)}");
            AddSuggestionOutline(suggestion.Drop.ScreenBounds, originX, originY,
                deviceToDip, MediaColor.FromRgb(205, 92, 79),
                $"{SuggestionNumber(suggestion.Number)} 换出");
        }
    }

    private void AddSuggestionOutline(System.Drawing.Rectangle bounds,
        int originX, int originY, Matrix deviceToDip, MediaColor color, string text)
    {
        var topLeft = deviceToDip.Transform(new WpfPoint(
            bounds.Left - originX, bounds.Top - originY));
        var bottomRight = deviceToDip.Transform(new WpfPoint(
            bounds.Right - originX, bounds.Bottom - originY));
        var outline = new Border
        {
            Width = Math.Max(1, bottomRight.X - topLeft.X),
            Height = Math.Max(1, bottomRight.Y - topLeft.Y),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(3),
            Background = System.Windows.Media.Brushes.Transparent,
            CornerRadius = new CornerRadius(2)
        };
        Canvas.SetLeft(outline, topLeft.X);
        Canvas.SetTop(outline, topLeft.Y);
        OverlayCanvas.Children.Add(outline);

        var badge = new Border
        {
            Background = new SolidColorBrush(MediaColor.FromArgb(242, 9, 12, 10)),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(2, 1, 1, 1),
            Padding = new Thickness(5, 2, 6, 2),
            Child = new TextBlock
            {
                Text = text,
                Foreground = new SolidColorBrush(color),
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
                FontSize = 10,
                FontWeight = FontWeights.Bold
            }
        };
        badge.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(badge, topLeft.X);
        Canvas.SetTop(badge, Math.Max(0, topLeft.Y - badge.DesiredSize.Height));
        OverlayCanvas.Children.Add(badge);
    }

    private static string SuggestionNumber(int number) => number switch
    {
        1 => "①", 2 => "②", 3 => "③", _ => number.ToString()
    };

    private void AddSummary(Matrix deviceToDip)
    {
        var fleaTotal = _items.Sum(item => (long)(item.Item.FleaPrice ?? 0));
        var traderTotal = _items.Sum(item => (long)(item.Item.TraderPrice ?? 0));
        var bestTotal = _items.Sum(item => (long)(item.Item.BestPrice ?? 0));
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = $"扫描估值 · {_items.Count} 件",
            Foreground = new SolidColorBrush(MediaColor.FromRgb(215, 210, 198)),
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 5)
        });
        var hits=_items.Count(i=>_marks.ContainsKey(i.Item.Id));
        if(hits>0)content.Children.Add(PriceLine($"◆ 追踪物资 · {hits} 处命中",MediaColor.FromRgb(114,229,208)));
        if (_suggestions.Count > 0)
            content.Children.Add(new TextBlock
            {
                Text = $"换包建议 {_suggestions.Count} 组 · 仅供参考",
                Foreground = new SolidColorBrush(MediaColor.FromRgb(91, 199, 137)),
                FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 5, 0, 0)
            });
        content.Children.Add(SummaryLine("最佳总价值", bestTotal,
            MediaColor.FromRgb(218, 190, 119)));
        content.Children.Add(SummaryLine("跳蚤合计", fleaTotal,
            MediaColor.FromRgb(194, 153, 218)));
        content.Children.Add(SummaryLine("商人合计", traderTotal,
            MediaColor.FromRgb(181, 185, 162)));
        content.Children.Add(new TextBlock
        {
            Text = "按已识别物品估算",
            Foreground = new SolidColorBrush(MediaColor.FromRgb(122, 126, 117)),
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 9,
            Margin = new Thickness(0, 4, 0, 0)
        });

        var summary = new Border
        {
            Background = new SolidColorBrush(MediaColor.FromArgb(242, 10, 12, 11)),
            BorderBrush = new SolidColorBrush(MediaColor.FromArgb(230, 141, 123, 85)),
            BorderThickness = new Thickness(2, 1, 1, 1),
            Padding = new Thickness(12, 9, 14, 9),
            Child = content
        };
        var margin = deviceToDip.Transform(new WpfPoint(12, 58));
        Canvas.SetLeft(summary, Math.Max(margin.X, OverlayCanvas.ActualWidth - 238 - margin.X));
        Canvas.SetTop(summary, margin.Y);
        OverlayCanvas.Children.Add(summary);
    }

    private static TextBlock SummaryLine(string label, long value, MediaColor color) => new()
    {
        Text = $"{label}  {FormatPrice(value)} ₽",
        Foreground = new SolidColorBrush(color),
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        LineHeight = 17
    };

    private static TextBlock PriceLine(string text, MediaColor color) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(color),
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
        FontSize = 9,
        FontWeight = FontWeights.SemiBold,
        LineHeight = 12
    };

    private static string FormatPrice(int value) => $"{value / 10_000d:0.##}万";
    private static string FormatPrice(long value) => $"{value / 10_000d:0.##}万";

}
