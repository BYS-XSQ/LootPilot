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
using WpfUserControl = System.Windows.Controls.UserControl;

namespace TarkovPriceOverlay;

public partial class PriceMarketView : WpfUserControl
{
    private ItemCatalogService? _catalog;
    private PriceHistoryService? _history;
    private TimeSpan _range = TimeSpan.FromHours(24);
    private string? _selectedItemId;
    private bool _loading, _reload;

    public PriceMarketView() => InitializeComponent();

    public void Configure(ItemCatalogService catalog, PriceHistoryService history)
        => (_catalog, _history) = (catalog, history);

    public void SelectItem(ItemPrice? item)
    {
        GainersList.SelectedIndex = LosersList.SelectedIndex = -1;
        _selectedItemId = item?.Id;
        TrendTitle.Text = item?.Name ?? "";
        TrendTitle.ToolTip = item?.Name;
        RenderTrend();
    }

    public void Activate()
    {
        if(_loading){_reload=true;return;}
        if (_catalog is not null && _history is not null)
            _ = LoadMarketAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        => await LoadMarketAsync(true);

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

    private async Task LoadMarketAsync(bool force=false)
    {
        if (_catalog is null || _history is null || _loading) return;
        _loading = true;
        RefreshButton.IsEnabled = false;
        try
        {
            HistorySource.Text="正在同步行情…";
            await _history.LoadAsync();
            await _history.SyncAsync(force);
            HistorySource.Text=_history.SourceLabel;
            var gainers = _history.GetMovers(_catalog.Items, _range, true)
                .Select(mover => PriceMoverViewModel.From(mover, _range)).ToList();
            var losers = _history.GetMovers(_catalog.Items, _range, false)
                .Select(mover => PriceMoverViewModel.From(mover, _range)).ToList();
            GainersList.ItemsSource = gainers;
            LosersList.ItemsSource = losers;
            var rangeName = _range.TotalHours >= 24 * 7 ? "7d" : "24h";
            HistoryStatusText.Text = gainers.Count == 0 && losers.Count == 0
                ? (_history.SourceLabel.Contains("失败")?"暂无可用趋势":"等待有效价格变化")
                : $"统计范围 · {rangeName}";
            UpdateRangeButtons();
            if(_selectedItemId==null && gainers.Count>0)GainersList.SelectedIndex=0;
            RenderTrend();
        }
        catch(Exception){HistorySource.Text="读取失败，请重试";}
        finally
        {
            RefreshButton.IsEnabled = true;
            _loading = false;
            if(_reload){_reload=false;Activate();}
        }
    }

    private void TrendItem_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not WpfListBox list || list.SelectedItem is not PriceMoverViewModel item)
            return;
        _selectedItemId = item.Id;
        TrendTitle.Text = item.Name;
        TrendTitle.ToolTip=item.Name;
        RenderTrend();
    }

    private void TrendCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderTrend();

    private void RenderTrend()
    {
        TrendCanvas.Children.Clear();
        if (_history is null || string.IsNullOrWhiteSpace(_selectedItemId))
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

        var left = 78d;
        var right = Math.Max(left + 40, TrendCanvas.ActualWidth - 18);
        var top = 14d;
        var bottom = Math.Max(top + 30, TrendCanvas.ActualHeight - 28);
        var min = points.Min(point => point.Price);
        var max = points.Max(point => point.Price);
        var span = Math.Max(1, max - min);
        var line = new Polyline
        {
            Stroke = FindBrush("AccentBrush"),
            StrokeThickness = 2,
            SnapsToDevicePixels = true
        };
        for (var index = 0; index < points.Count; index++)
        {
            var x = left + (right - left) * (points[index].Timestamp-points[0].Timestamp).TotalSeconds / Math.Max(1,(points[^1].Timestamp-points[0].Timestamp).TotalSeconds);
            var y = bottom - (bottom - top) * (points[index].Price - min) / span;
            line.Points.Add(new WpfPoint(x, y));
        }
        line.SetResourceReference(Shape.StrokeProperty,"AccentBrush");
        TrendCanvas.Children.Add(line);
        AddCanvasText($"{max:N0} ₽", 4, top - 2);
        AddCanvasText($"{min:N0} ₽", 4, bottom - 12);
        TrendMetaText.Text = $"{points.Count} 点 · {points[0].Timestamp.ToLocalTime():MM/dd HH:mm} – {points[^1].Timestamp.ToLocalTime():MM/dd HH:mm}";
    }

    private void AddCanvasText(string text, double left, double top)
    {
        var label = new TextBlock { Text = text, Foreground = FindBrush("MutedBrush"), FontSize = 10 };
        label.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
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
