using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TarkovPriceOverlay.Configuration;

namespace TarkovPriceOverlay.Services;

public sealed class ScreenCaptureService
{
    private readonly AppSettings _settings;
    public ScreenCaptureService(AppSettings settings) => _settings = settings;

    public IReadOnlyList<CapturedRegion> CaptureCandidates()
    {
        return string.Equals(_settings.CaptureMode, "InspectWindow", StringComparison.OrdinalIgnoreCase)
            ? [CaptureInspectTitleRegion()]
            : [CaptureTooltipRegion(), CaptureAroundCursor()];
    }

    public CapturedRegion CaptureCurrentScreen()
    {
        var bounds = Screen.FromPoint(Cursor.Position).Bounds;
        return new("当前完整屏幕", Capture(bounds.Left, bounds.Top, bounds.Width, bounds.Height),
            new Point(bounds.Left, bounds.Top), Kind: CapturedRegionKind.FullScreen);
    }

    private CapturedRegion CaptureTooltipRegion()
    {
        // Measured against the in-game tooltip at 1920x1080: the tooltip's
        // lower-left corner sits roughly 8-15 px to the right of the pointer
        // and its height is about 40-44 px. Capture only that upper-right area;
        // a cursor-centred strip also contains neighbouring item labels and was
        // the main source of convincing but displaced matches.
        var cursor = Cursor.Position;
        var screen = Screen.FromPoint(cursor).Bounds;
        var contentBounds = TryGetForegroundClientBounds(cursor) ?? screen;
        var plan = ScreenCaptureGeometry.CreateTooltipPlan(contentBounds, cursor, _settings);
        return new($"鼠标物品提示窗 ({plan.Placement})",
            Capture(plan.Bounds.Left, plan.Bounds.Top, plan.Bounds.Width, plan.Bounds.Height),
            plan.Bounds.Location, cursor, CapturedRegionKind.Tooltip,
            plan.Scale.X, plan.Scale.Y);
    }

    private CapturedRegion CaptureAroundCursor()
    {
        var width = Math.Min(_settings.CaptureWidth, SystemInformation.VirtualScreen.Width);
        var height = Math.Min(_settings.CaptureHeight, SystemInformation.VirtualScreen.Height);
        var cursor = Cursor.Position;
        var bounds = SystemInformation.VirtualScreen;
        var contentBounds = TryGetForegroundClientBounds(cursor)
            ?? Screen.FromPoint(cursor).Bounds;
        var scale = ScreenCaptureScale.Create(contentBounds, _settings);
        width = Math.Min(bounds.Width, Math.Max(1, (int)Math.Round(width * scale.X)));
        height = Math.Min(bounds.Height, Math.Max(1, (int)Math.Round(height * scale.Y)));
        var left = Math.Clamp(cursor.X - width / 2, bounds.Left, bounds.Right - width);
        var top = Math.Clamp(cursor.Y - height / 2, bounds.Top, bounds.Bottom - height);
        return new("鼠标附近", Capture(left, top, width, height),
            new Point(left, top), cursor, CapturedRegionKind.Cursor, scale.X, scale.Y);
    }

    private CapturedRegion CaptureInspectTitleRegion()
    {
        var screen = Screen.FromPoint(Cursor.Position).Bounds;
        var width = Math.Min(_settings.CaptureWidth, screen.Width);
        var height = Math.Min(_settings.CaptureHeight, screen.Height);
        var left = screen.Left + (screen.Width - width) / 2;
        var top = screen.Top + Math.Max(0, (int)(screen.Height * 0.08));
        return new("检查窗口标题区", Capture(left, top, width, height),
            new Point(left, top), Kind: CapturedRegionKind.InspectWindow);
    }

    private static Bitmap Capture(int left, int top, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(left, top, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    private static Rectangle? TryGetForegroundClientBounds(Point cursor)
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || !GetClientRect(window, out var client))
            return null;

        var topLeft = new NativePoint { X = client.Left, Y = client.Top };
        if (!ClientToScreen(window, ref topLeft)) return null;

        var bounds = new Rectangle(topLeft.X, topLeft.Y,
            client.Right - client.Left, client.Bottom - client.Top);
        return bounds.Width >= 640 && bounds.Height >= 480 && bounds.Contains(cursor)
            ? bounds : null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

public sealed record CapturedRegion(
    string Name,
    Bitmap Image,
    Point Origin = default,
    Point? TargetScreenPoint = null,
    CapturedRegionKind Kind = CapturedRegionKind.Cursor,
    double GeometryScaleX = 1d,
    double GeometryScaleY = 1d) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

public enum CapturedRegionKind
{
    Cursor,
    Tooltip,
    InspectWindow,
    FullScreen
}
