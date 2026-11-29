using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PearUI.Core;
using PearUI.Themes;

namespace PearUI.Shell;

/// <summary>The window buttons (the red, yellow and green "traffic lights", at the top left like on a Mac) and drag-to-move that PearUI's own windows share.</summary>
internal static class GlassChrome
{
    private const double Dot = 14, Gap = 9;

    /// <summary>Close, minimise and, when <paramref name="toggleMaximize"/> is given, zoom.</summary>
    public static void AddCaptionButtons(Panel host, Window window, Action toggleMaximize = null) =>
        AddTrafficLights(host, canMinimize: true, toggleMaximize, window.Close);

    /// <summary>Only the close button works (for windows that cannot be minimised); the other two are shown greyed out, as on a Mac.</summary>
    public static void AddCloseButton(Panel host, Action close) => AddTrafficLights(host, canMinimize: false, null, close);

    /// <summary>
    /// Puts the three buttons into <paramref name="host"/> and the host in the top left corner. The symbols appear while the pointer is
    /// over the group, and all three go grey while the window is not the one in use, as on macOS.
    /// </summary>
    public static void AddTrafficLights(Panel host, bool canMinimize, Action toggleMaximize, Action close)
    {
        // The same side and order as the buttons PearUI puts on other apps' windows (Settings → General): on the right, green, yellow, red,
        // where the Windows buttons were; on the left, red, yellow, green, like a Mac.
        bool right = SettingsStore.Current.WindowControlsPosition == "Right";
        host.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        host.VerticalAlignment = VerticalAlignment.Top;
        host.Margin = right ? new Thickness(0, 19, 8, 0) : new Thickness(16, 19, 0, 0);
        if (host is StackPanel sp) sp.Orientation = Orientation.Horizontal;
        host.Background = Brushes.Transparent;

        var defs = new (Color Fill, Color Glyph, string Shape, bool Filled, Action Click)[]
        {
            (Color.FromRgb(0xFF, 0x5F, 0x57), Color.FromRgb(0x4D, 0x00, 0x00), "M3.6,3.6 L8.4,8.4 M8.4,3.6 L3.6,8.4", false, close),
            (Color.FromRgb(0xFE, 0xBC, 0x2E), Color.FromRgb(0x99, 0x57, 0x00), "M3,6 L9,6", false,
                canMinimize ? () => Window.GetWindow(host)?.SetCurrentValue(Window.WindowStateProperty, WindowState.Minimized) : null),
            (Color.FromRgb(0x28, 0xC8, 0x40), Color.FromRgb(0x00, 0x65, 0x00), "M3.4,3.4 L7.2,3.4 L3.4,7.2 Z M8.6,8.6 L4.8,8.6 L8.6,4.8 Z", true, toggleMaximize),
        };

        var circles = new List<(Ellipse Circle, Path Glyph, Color Fill, bool Enabled)>();
        bool active = true, hover = false;

        void Refresh()
        {
            bool dark = ThemeManager.IsDark;
            foreach (var (circle, glyph, fill, enabled) in circles)
            {
                circle.Fill = new SolidColorBrush(active && enabled ? fill : dark ? Color.FromRgb(0x5A, 0x5A, 0x5A) : Color.FromRgb(0xC6, 0xC6, 0xC6));
                glyph.Visibility = hover && active && enabled ? Visibility.Visible : Visibility.Hidden;
            }
        }

        var cells = new List<Grid>();
        foreach (var d in defs)
        {
            bool enabled = d.Click != null;
            var circle = new Ellipse { Width = Dot, Height = Dot, Stroke = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), StrokeThickness = 0.6 };
            var glyph = new Path
            {
                Data = Geometry.Parse(d.Shape), Width = 12, Height = 12, Stretch = Stretch.None,
                Stroke = d.Filled ? null : new SolidColorBrush(d.Glyph), StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Fill = d.Filled ? new SolidColorBrush(d.Glyph) : null, Visibility = Visibility.Hidden, IsHitTestVisible = false,
            };
            var cell = new Grid { Width = Dot, Height = Dot, Margin = new Thickness(0, 0, Gap, 0), Tag = "nodrag", Background = Brushes.Transparent };
            cell.Children.Add(circle);
            cell.Children.Add(glyph);
            circles.Add((circle, glyph, d.Fill, enabled));
            var click = d.Click;
            if (enabled)
            {
                cell.MouseLeftButtonDown += (_, e) => { circle.Fill = new SolidColorBrush(Color.FromRgb((byte)(d.Fill.R * 0.78), (byte)(d.Fill.G * 0.78), (byte)(d.Fill.B * 0.78))); e.Handled = true; };
                cell.MouseLeftButtonUp += (_, e) => { Refresh(); click(); e.Handled = true; };
                cell.MouseLeave += (_, _) => Refresh();
            }
            cells.Add(cell);
        }
        if (right) cells.Reverse();
        foreach (var c in cells) host.Children.Add(c);

        host.MouseEnter += (_, _) => { hover = true; Refresh(); };
        host.MouseLeave += (_, _) => { hover = false; Refresh(); };
        host.Loaded += (_, _) =>
        {
            var window = Window.GetWindow(host);
            if (window != null)
            {
                active = window.IsActive;
                window.Activated += (_, _) => { active = true; Refresh(); };
                window.Deactivated += (_, _) => { active = false; Refresh(); };
            }
            Refresh();
        };
        Refresh();
    }

    /// <summary>Lets the window be dragged by the empty parts of <paramref name="area"/>.</summary>
    public static void EnableDrag(Window window, FrameworkElement area, Action doubleClick = null)
    {
        area.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.OriginalSource is not DependencyObject d || IsInteractive(d)) return;
            if (e.ClickCount == 2 && doubleClick != null) { doubleClick(); return; }
            try { window.DragMove(); } catch { }
        };
    }

    private static bool IsInteractive(DependencyObject d)
    {
        while (d != null)
        {
            if (d is ListBoxItem || d is Button || d is TextBox || (d is FrameworkElement fe && fe.Tag as string == "nodrag")) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}
