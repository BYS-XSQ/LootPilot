using System.Drawing;
using TarkovPriceOverlay.Configuration;

namespace TarkovPriceOverlay.Services;

public readonly record struct ScreenCaptureScale(double X, double Y)
{
    public static ScreenCaptureScale Create(Rectangle contentBounds, AppSettings settings)
    {
        var rawX = Math.Max(1, contentBounds.Width) / 1920d;
        var rawY = Math.Max(1, contentBounds.Height) / 1080d;
        double scaleX;
        double scaleY;
        if (settings.DisplayScalingMode.Equals("Stretched", StringComparison.OrdinalIgnoreCase))
        {
            scaleX = rawX;
            scaleY = rawY;
        }
        else
        {
            // Tarkov's regular UI keeps its aspect ratio on 16:9, 16:10 and
            // ultrawide displays. Only explicit Stretched mode is anisotropic.
            scaleX = scaleY = Math.Min(rawX, rawY);
        }
        var gameUiScale = Math.Clamp(settings.GameUiScalePercent, 70, 130) / 100d;
        return new ScreenCaptureScale(
            Math.Clamp(scaleX * gameUiScale, 0.5, 4.0),
            Math.Clamp(scaleY * gameUiScale, 0.5, 4.0));
    }

    public int Xpx(double referencePixels) => Math.Max(1, (int)Math.Round(referencePixels * X));
    public int Ypx(double referencePixels) => Math.Max(1, (int)Math.Round(referencePixels * Y));

    public int OcrScale(int requestedScale)
    {
        var geometryScale = Math.Max(0.5, Math.Min(X, Y));
        var adjusted = requestedScale / geometryScale;
        // Preserve detail when a low-resolution frame is enlarged, but avoid
        // enlarging already-large 1440p/4K text more than necessary.
        var rounded = geometryScale < 1d ? Math.Ceiling(adjusted) : Math.Floor(adjusted);
        return Math.Clamp((int)rounded, 1, 4);
    }
}

public readonly record struct TooltipCapturePlan(
    Rectangle Bounds, ScreenCaptureScale Scale, string Placement);

public static class ScreenCaptureGeometry
{
    private const int ReferenceTooltipWidth = 520;
    private const int ReferenceTooltipHeight = 88;
    private const int ReferenceHorizontalOffset = 6;
    private const int ReferenceBottomAllowance = 8;
    private const int ReferenceMinimumUsefulWidth = 120;

    public static TooltipCapturePlan CreateTooltipPlan(
        Rectangle contentBounds, Point cursor, AppSettings settings)
    {
        var scale = ScreenCaptureScale.Create(contentBounds, settings);
        var desiredWidth = Math.Min(contentBounds.Width, scale.Xpx(ReferenceTooltipWidth));
        var desiredHeight = Math.Min(contentBounds.Height, scale.Ypx(ReferenceTooltipHeight));
        var horizontalOffset = scale.Xpx(ReferenceHorizontalOffset);
        var bottomAllowance = scale.Ypx(ReferenceBottomAllowance);
        var minimumUsefulWidth = Math.Min(desiredWidth, scale.Xpx(ReferenceMinimumUsefulWidth));

        var rightStart = cursor.X + horizontalOffset;
        var rightSpace = Math.Max(0, contentBounds.Right - rightStart);
        var useRight = rightSpace >= minimumUsefulWidth;
        int left;
        int width;
        var horizontalPlacement = "right";
        if (useRight)
        {
            left = Math.Clamp(rightStart, contentBounds.Left, contentBounds.Right - 1);
            width = Math.Max(1, Math.Min(desiredWidth, contentBounds.Right - left));
        }
        else
        {
            var right = Math.Clamp(cursor.X - horizontalOffset,
                contentBounds.Left + 1, contentBounds.Right);
            width = Math.Max(1, Math.Min(desiredWidth, right - contentBounds.Left));
            left = right - width;
            horizontalPlacement = "left";
        }

        var preferredTop = cursor.Y - desiredHeight + bottomAllowance;
        var useUpper = preferredTop >= contentBounds.Top;
        var top = useUpper
            ? preferredTop
            : Math.Min(cursor.Y + bottomAllowance, contentBounds.Bottom - desiredHeight);
        top = Math.Clamp(top, contentBounds.Top, contentBounds.Bottom - desiredHeight);
        var verticalPlacement = useUpper ? "upper" : "lower";

        return new TooltipCapturePlan(
            new Rectangle(left, top, width, desiredHeight), scale,
            $"{verticalPlacement}-{horizontalPlacement}");
    }
}
