using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using TarkovPriceOverlay.Models;
using TarkovPriceOverlay.Services;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using WpfListBox = System.Windows.Controls.ListBox;
using WpfPoint = System.Windows.Point;

namespace TarkovPriceOverlay;

public partial class PriceMarketWindow : Window
{
    private readonly ItemCatalogService _catalog;
    private readonly PriceHistoryService _history;
    private TimeSpan _range = TimeSpan.FromHours(24);
    private string? _selectedItemId;

    public PriceMarketWindow(ItemCatalogService catalog, PriceHistoryService history)
    {
        InitializeComponent();
        (_catalog, _history) = (catalog, history);
        Loaded += async (_, _) => await LoadMarketAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        => await LoadMarketAsync();

    private async void Range24Button_Click(object sender, RoutedEventArgs e)
    {
        _range = TimeSpan.FromHours(24);
        await LoadMarketAsync();
    }

    private async void Range7Button_Click(object sender, RoutedEventArgs e)
    {
        _range = TimeSpan.FromDays(7);
        await LoadMarketAsync();
    }

    private async Task LoadMarketAsync()
    {
        RefreshButton.IsEnabled = false;
        try
        {
            await _history.LoadAsync();
            var gainers = _history.GetMovers(_catalog.Items, _range, true)
                .Select(mover => PriceMoverViewModel.From(mover, _range)).ToList();
            var losers = _history.GetMovers(_catalog.Items, _range, false)
                .Select(mover => PriceMoverViewModel.From(mover, _range)).ToList();
            GainersList.ItemsSource = gainers;
            LosersList.ItemsSource = losers;
            var rangeName = _range.TotalHours >= 24 * 7 ? "7d" : "24h";
            HistoryStatusText.Text = gainers.Count == 0 && losers.Count == 0
                ? "样本不足，至少需要两次有效价格采样"
                : $"本地统计 · {rangeName}";
            UpdateRangeButtons();
            RenderTrend();
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private void TrendItem_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not WpfListBox list || list.SelectedItem is not PriceMoverViewModel item)
            return;
        _selectedItemId = item.Id;
        TrendTitle.Text = $"{item.Name} · 历史趋势";
        RenderTrend();
    }

    private void TrendCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderTrend();

    private void RenderTrend()
    {
        TrendCanvas.Children.Clear();
        if (string.IsNullOrWhiteSpace(_selectedItemId))
        {
            TrendTitle.Text = "选择物品查看历史趋势";
            TrendMetaText.Text = "";
            return;
        }
        var points = _history.GetTrend(_selectedItemId, _range);
        if (points.Count < 2)
        {
            TrendMetaText.Text = "样本不足";
            AddCanvasText("该物品在当前范围内还没有足够的历史样本。", 16, 48);
            return;
        }

        var left = 48d;
        var right = Math.Max(left + 40, TrendCanvas.ActualWidth - 18);
        var top = 14d;
        var bottom = Math.Max(top + 30, TrendCanvas.ActualHeight - 28);
        var min = points.Min(point => point.Price);
        var max = points.Max(point => point.Price);
        var span = Math.Max(1, max - min);
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(MediaColor.FromRgb(217, 189, 119)),
            StrokeThickness = 2,
            SnapsToDevicePixels = true
        };
        for (var index = 0; index < points.Count; index++)
        {
            var x = left + (right - left) * index / Math.Max(1, points.Count - 1);
            var y = bottom - (bottom - top) * (points[index].Price - min) / span;
            line.Points.Add(new WpfPoint(x, y));
        }
        TrendCanvas.Children.Add(line);
        AddCanvasText($"{max:N0} ₽", 4, top - 2);
        AddCanvasText($"{min:N0} ₽", 4, bottom - 12);
        TrendMetaText.Text = $"{points.Count} 个点 · {points[0].Timestamp.ToLocalTime():MM-dd HH:mm} — {points[^1].Timestamp.ToLocalTime():MM-dd HH:mm}";
    }

    private void AddCanvasText(string text, double left, double top)
    {
        var label = new TextBlock { Text = text, Foreground = FindBrush("MutedBrush"), FontSize = 10 };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        TrendCanvas.Children.Add(label);
    }

    private void UpdateRangeButtons()
    {
        Range24Button.Opacity = _range <= TimeSpan.FromHours(24) ? 1 : 0.65;
        Range7Button.Opacity = _range > TimeSpan.FromHours(24) ? 1 : 0.65;
    }

    private MediaBrush FindBrush(string key) => TryFindResource(key) as MediaBrush ?? MediaBrushes.Gray;
}

public sealed record PriceMoverViewModel(
    string Id,
    string Name,
    string CurrentPriceText,
    string BaselineText,
    string ChangeText,
    MediaBrush ChangeBrush)
{
    public static PriceMoverViewModel From(PriceMover mover, TimeSpan range)
    {
        var value = mover.Change;
        var baseline = range <= TimeSpan.FromHours(24)
            ? mover.Stats.Median24h is int median
                ? $"24h 中位 {median:N0} ₽" : "历史基准不足"
            : mover.Stats.Avg7d is int average
                ? $"7d 均值 {average:N0} ₽" : "历史基准不足";
        return new(
            mover.Item.Id,
            mover.Item.Name,
            $"{mover.Stats.CurrentPrice:N0} ₽",
            baseline,
            $"{(value >= 0 ? "↑" : "↓")} {Math.Abs(value):0.0}%",
            value >= 0 ? new SolidColorBrush(MediaColor.FromRgb(145, 199, 143))
                      : new SolidColorBrush(MediaColor.FromRgb(205, 155, 112)));
    }
}
