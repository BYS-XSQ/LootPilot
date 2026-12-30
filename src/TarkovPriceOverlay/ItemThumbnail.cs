using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace TarkovPriceOverlay;

// The price list remains usable when the public catalogue has no image.
public sealed class ItemThumbnail : System.Windows.Controls.Image
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 524288 };
    private static readonly SemaphoreSlim Slots = new(3);
    private static readonly Dictionary<string, BitmapSource> Cache = new();
    public static readonly DependencyProperty ItemIdProperty = DependencyProperty.Register(
        nameof(ItemId),typeof(string),typeof(ItemThumbnail), new PropertyMetadata(null,Changed));

    public string? ItemId
    {
        get => (string?)GetValue(ItemIdProperty);
        set => SetValue(ItemIdProperty,value);
    }

    private CancellationTokenSource? _request;
    public ItemThumbnail()
    {
        Loaded += (_,_) => LoadIcon();
        Unloaded += (_,_) => _request?.Cancel();
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
    }

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var image = (ItemThumbnail)sender;
        image.Source = null;
        image._request?.Cancel();
        if (image.IsLoaded) image.LoadIcon();
    }

    private async void LoadIcon()
    {
        var id = ItemId;
        if (id is not { Length: 24 } || !id.All(Uri.IsHexDigit)) return;
        if (Cache.TryGetValue(id,out var cached)) { Source = cached; return; }
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            await Slots.WaitAsync(request.Token);
            try
            {
                if (!Cache.TryGetValue(id,out var icon))
                {
                    var bytes = await Http.GetByteArrayAsync($"https://assets.tarkov.dev/{id}-icon.webp",request.Token);
                    icon = await Task.Run(() => Decode(bytes),request.Token);
                    if (icon is null || request.IsCancellationRequested) return;
                    if (Cache.Count >= 160) Cache.Remove(Cache.Keys.First());
                    Cache[id] = icon;
                }
                if (ItemId == id && IsLoaded) Source = icon;
            }
            finally { Slots.Release(); }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or ArgumentException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
        finally { if (ReferenceEquals(_request,request)) _request = null; }
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.Info.Width is < 1 or > 512 || codec.Info.Height is < 1 or > 512) return null;
        var info = new SKImageInfo(codec.Info.Width,codec.Info.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        using var image = SKBitmap.Decode(codec,info);
        if (image == null) return null;
        var result = BitmapSource.Create(image.Width,image.Height,96,96,PixelFormats.Pbgra32,null,
            image.GetPixels(),image.ByteCount,image.RowBytes);
        result.Freeze();
        return result;
    }
}
