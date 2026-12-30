using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TarkovPriceOverlay.Models;
using TarkovPriceOverlay.Services;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Button = System.Windows.Controls.Button;

namespace TarkovPriceOverlay;

public partial class MainWindow
{
    private bool _syncingMode;
    private bool _waitingForCapture;

    private void SyncModeChoices()
    {
        var mode = _settings.GameMode;
        (mode == "Season" ? SeasonMode : mode == "PvE" ? PveMode : PvpMode).IsChecked = true;
    }

    private async void ChooseMode(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingMode || !IsLoaded || ModePicker.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        if (_busy || _waitingForCapture) { UpdateModeBadge(); return; }
        if (mode == _settings.GameMode) return;
        ModePicker.IsEnabled = PricePage.IsEnabled = false;
        try { await ApplySettingsAsync(mode); }
        finally { ModePicker.IsEnabled = PricePage.IsEnabled = true; }
    }

    private async void StartSingle(object sender, RoutedEventArgs e) => await CaptureFromPanel(false);
    private async void StartInventory(object sender, RoutedEventArgs e) => await CaptureFromPanel(true);

    private async Task CaptureFromPanel(bool inventory)
    {
        if (_busy || _waitingForCapture) return;
        var previous = WindowState;
        var activated = ShowActivated;
        _waitingForCapture = true;
        WindowState = WindowState.Minimized;
        try
        {
            // Let the game regain focus. Reopening the panel cancels a pending scan.
            await Task.Delay(2000, _marketStop.Token);
            if (WindowState != WindowState.Minimized || _busy) return;
            _waitingForCapture = false;
            if (inventory) await ScanInventoryAsync();
            else await ScanAsync();
        }
        catch (OperationCanceledException) when (_marketStop.IsCancellationRequested) { }
        finally
        {
            _waitingForCapture = false;
            if (IsLoaded && WindowState == WindowState.Minimized)
            {
                ShowActivated = false;
                WindowState = previous;
                ShowActivated = activated;
            }
        }
    }

    private static void Reveal(FrameworkElement element)
    {
        if (SystemParameters.ClientAreaAnimation && element.IsLoaded)
            element.BeginAnimation(OpacityProperty,new DoubleAnimation(.5,1, TimeSpan.FromMilliseconds(160))
                { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase() });
    }

    private void ShowScanRows(IReadOnlyList<ItemPrice> items)
    {
        var marks = QuestBook.Marks(_settings.GameMode);
        static string Money(int? amount) => amount is > 0 ? amount.Value.ToString("N0") : "—";
        var sum = items.Sum(item => (long)(item.BestPrice ?? 0));
        TotalValue.Text = sum > 0 ? $"{sum:N0} ₽" : "— ₽";
        ScanMeta.Text = items.Count == 0 ? GameModeText() : $"{items.Count} 件 · {GameModeText()}";
        EmptyMessage.Text = "等待识别物资";
        ScanEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScanResults.ItemsSource = items.Select(item => new {
            Item = item, Market = Money(item.FleaPrice), Trader = Money(item.TraderPrice),
            Slot = Money(item.PricePerSlot),
            Detail = marks.ContainsKey(item.Id) ? $"◆ 追踪 · {item.Slots} 格" : $"{item.Slots} 格",
            Tip = item.Name + " · 查看行情" + (marks.TryGetValue(item.Id, out var tasks)
                ? Environment.NewLine + string.Join(Environment.NewLine,tasks) : "")
        }).ToArray();
        ResultScroll.ScrollToTop();
        Reveal(Contours);
        Reveal(ScanResults);
    }

    private void ViewMarketItem(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ItemPrice item }) return;
        ManualInput.Text = item.Name;
        MarketView.SelectItem(item);
        MarketNav.IsChecked = true;
    }
}

// The contour is decorative. Build its paths once, then scale with the card.
public sealed class Terrain : FrameworkElement
{
    private static readonly StreamGeometry[] Ridges = Enumerable.Range(0,30).Select(BuildRidge).ToArray();

    public Terrain()
    {
        SetResourceReference(TintProperty,"AccentBrush");
    }

    private static readonly DependencyProperty TintProperty = DependencyProperty.Register("Tint",
        typeof(Brush),typeof(Terrain),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));

    private static StreamGeometry BuildRidge(int index)
    {
        double t = index / 30d;
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            for (int x = 0; x <= 460; x += 2)
            {
                double Peak(double center, double width) => Math.Exp(-Math.Pow((x-center)/width,2));
                var y = 56+46*t-(1-.63*t)*(45*Peak(292-52*t,33)+23*Peak(364+25*t,50)+12*Peak(222,29))
                    +5*Math.Sin(x/29d+t*6)+2*Math.Sin(x/11d+t*5);
                var p = new Point(x,y);
                if (x==0) path.BeginFigure(p,false,false);
                else path.LineTo(p,true,true);
            }
        }
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (GetValue(TintProperty) is not SolidColorBrush tint) return;
        var line = new LinearGradientBrush { EndPoint = new Point(1,0) };
        foreach (var (offset,alpha) in new[] { (0d,0),(.3,6),(.5,146),(.7,238),(1d,42) })
        {
            var color = tint.Color;
            color.A = (byte)alpha;
            line.GradientStops.Add(new GradientStop(color,offset));
        }
        line.Freeze();
        dc.PushTransform(new ScaleTransform(ActualWidth/460,ActualHeight/92));
        dc.PushClip(new RectangleGeometry(new Rect(0,0,460,92),10,10));
        for (int i=0;i<Ridges.Length;i++)
        {
            dc.PushOpacity(.93-i*.018);
            dc.DrawGeometry(null,new Pen(line,i%5==0?1.2:.68),Ridges[i]);
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
    }
}
