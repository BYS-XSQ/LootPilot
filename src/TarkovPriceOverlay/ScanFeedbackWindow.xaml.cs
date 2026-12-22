using System.Windows;
using TarkovPriceOverlay.Interop;
using WinForms = System.Windows.Forms;

namespace TarkovPriceOverlay;

public partial class ScanFeedbackWindow : Window
{
    public ScanFeedbackWindow(string message = "正在扫描…")
    {
        InitializeComponent();
        MessageText.Text = message;
        var screen = WinForms.Screen.FromPoint(WinForms.Cursor.Position).Bounds;
        // Empty strip immediately above the headset slot in Tarkov's
        // equipment layout. This keeps feedback visible without covering loot.
        var left = screen.Left + (int)Math.Round(screen.Width * (66d / 1920d));
        var top = screen.Top + (int)Math.Round(screen.Height * (88d / 1080d));
        SourceInitialized += (_, _) =>
        {
            DpiWindowPositioning.MakeClickThrough(this);
            DpiWindowPositioning.MovePhysical(this, left, top);
        };
        Loaded += (_, _) => DpiWindowPositioning.MovePhysical(this, left, top);
    }

    public void SetMessage(string message) => MessageText.Text = message;
}
