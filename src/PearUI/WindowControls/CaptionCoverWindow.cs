using System.Runtime.InteropServices;
using System.Windows.Media;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.WindowControls;

/// <summary>
/// Covers the Windows caption buttons of the active window when the app draws them itself
/// (Chrome, Edge, VS Code, File Explorer, Store apps…), painted in the title bar's own color so the
/// title bar looks clean. Clicks on the hidden buttons are blocked; use the macOS buttons instead.
/// </summary>
public sealed class CaptionCoverWindow : OverlayWindow
{
    /// <summary>Standard Windows 11 caption buttons: 3 × 46 DIP wide, ~32 DIP tall.</summary>
    public const double CoverW = 140, CoverH = 31;

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Win32.POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    // The colour lives on a border, not on the window, so its top-right corner can be rounded like the window's own.
    private readonly System.Windows.Controls.Border _fill = new();

    public CaptionCoverWindow()
    {
        Title = "PearUI Caption Cover";
        Width = CoverW;
        Height = CoverH;
        Background = Brushes.Transparent;
        WrapContent = false;
        Content = _fill;
    }

    /// <summary>
    /// Positions over the target's top-right corner and repaints with the sampled title-bar color. Returns false when the title bar
    /// could not be read because something else is in front of it (the Alt+Tab switcher, a menu): try again shortly.
    /// </summary>
    public bool Cover(Win32.RECT frame, double scale, IntPtr target)
    {
        int w = (int)Math.Ceiling(CoverW * scale), h = (int)Math.Ceiling(CoverH * scale);
        int x = frame.Right - w - 1, y = frame.Top + 1;

        // Sample the title bar just left of the buttons (outside the cover itself), but only where the window really is on top:
        // the Alt+Tab switcher would hand us its dimmed, blurred colour, and the cover would keep it.
        int sx = x - (int)(6 * scale), sy = y + (int)(4 * scale);
        bool onTop = Win32.GetAncestor(WindowFromPoint(new Win32.POINT { X = sx, Y = sy }), 2 /*GA_ROOT*/) == target;
        if (onTop && Sample(sx, sy) is Color color) _fill.Background = new SolidColorBrush(color);
        // Windows 11 rounds a window's corners (not a maximised one's): the cover reaches the top-right corner, so it is rounded too.
        _fill.CornerRadius = Win32.IsZoomed(target) ? new System.Windows.CornerRadius(0) : new System.Windows.CornerRadius(0, 8, 0, 0);
        if (!IsVisible) Show();
        PlacePx(x, y, w, h);
        return onTop;
    }

    private static Color? Sample(int x, int y)
    {
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            uint p = GetPixel(dc, x, y);
            if (p == 0xFFFFFFFF) return null; // CLR_INVALID
            return Color.FromRgb((byte)(p & 0xFF), (byte)((p >> 8) & 0xFF), (byte)((p >> 16) & 0xFF));
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }
}
