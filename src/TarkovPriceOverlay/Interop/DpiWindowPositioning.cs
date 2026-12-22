using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TarkovPriceOverlay.Interop;

internal static class DpiWindowPositioning
{
    private const int ExtendedStyleIndex = -20;
    private const int TransparentStyle = 0x00000020;
    private const int NoActivateStyle = 0x08000000;
    private const uint NoActivate = 0x0010;
    private const uint ShowWindow = 0x0040;

    public static IntPtr Handle(Window window) => new WindowInteropHelper(window).Handle;

    public static void MakeClickThrough(Window window)
    {
        var handle = Handle(window);
        var style = GetWindowLongPtr(handle, ExtendedStyleIndex).ToInt64();
        SetWindowLongPtr(handle, ExtendedStyleIndex,
            new IntPtr(style | TransparentStyle | NoActivateStyle));
    }

    public static void SetPhysicalBounds(Window window, Rectangle bounds)
    {
        SetWindowPos(Handle(window), new IntPtr(-1), bounds.Left, bounds.Top,
            Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), NoActivate | ShowWindow);
    }

    public static void MovePhysical(Window window, int left, int top)
    {
        var bounds = GetPhysicalBounds(window);
        SetWindowPos(Handle(window), new IntPtr(-1), left, top,
            Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), NoActivate | ShowWindow);
    }

    public static Rectangle GetPhysicalBounds(Window window)
    {
        if (!GetWindowRect(Handle(window), out var rect)) return Rectangle.Empty;
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    public static Matrix DeviceToDip(Window window)
    {
        var source = HwndSource.FromHwnd(Handle(window));
        return source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    private static IntPtr GetWindowLongPtr(IntPtr window, int index) => IntPtr.Size == 8
        ? GetWindowLongPtr64(window, index)
        : new IntPtr(GetWindowLong32(window, index));

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value) => IntPtr.Size == 8
        ? SetWindowLongPtr64(window, index, value)
        : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
