using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.MenuBar;

/// <summary>The look of one notification, shared by the banner that slides in and by the list in the menu bar popup.</summary>
internal static class NotificationCards
{
    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 45) return Loc.T("now");
        if (d.TotalMinutes < 60) return Loc.T((int)Math.Max(1, d.TotalMinutes) + "m ago");
        if (d.TotalHours < 24) return Loc.T((int)d.TotalHours + "h ago");
        return t.ToString("d MMM");
    }

    /// <summary>Opens the app a notification came from.</summary>
    public static void OpenApp(NotificationItem n)
    {
        if (string.IsNullOrEmpty(n.Aumid)) return;
        Launch.Open(@"shell:AppsFolder\" + n.Aumid);
    }

    /// <summary>
    /// One notification card. A click opens its app; the x (or a swipe to the right) dismisses it. When <paramref name="swipe"/> is given it
    /// moves the card itself (the banner moves its whole window); otherwise the card slides within its list.
    /// </summary>
    public static UIElement Build(NotificationItem n, Action click, Action close, Action<double, bool> swipe = null)
    {
        var icon = new Image { Width = 34, Height = 34 };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        if (!string.IsNullOrEmpty(n.IconSource) && (n.IconSource.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || File.Exists(n.IconSource)))
            ShellIcons.LoadInto(icon, n.IconSource, 96);

        var app = new TextBlock { Text = n.AppName, FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis };
        var time = new TextBlock { Text = Ago(n.Arrived), FontSize = 11, Opacity = 0.5, Margin = new Thickness(8, 0, 0, 0) };
        var head = new DockPanel();
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
        head.Children.Add(time);
        head.Children.Add(app);

        var title = new TextBlock { Text = n.Title, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        var body = new TextBlock { Text = n.Body, FontSize = 12.5, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        body.Visibility = n.Body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The app's icon; a tile with its first letter shows until (or unless) the icon is there.
        var letter = new TextBlock { Text = (n.AppName ?? "?").Trim().Length > 0 ? n.AppName.Trim()[..1].ToUpperInvariant() : "?", FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tile = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Child = letter };
        tile.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
        var iconHost = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        iconHost.Children.Add(tile);
        iconHost.Children.Add(icon);
        var tileRef = tile;
        var dp = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image));
        dp.AddValueChanged(icon, (_, _) => { if (icon.Source != null) tileRef.Visibility = Visibility.Collapsed; });
        if (icon.Source != null) tileRef.Visibility = Visibility.Collapsed;
        var col = new StackPanel();
        col.Children.Add(head); col.Children.Add(title); col.Children.Add(body);

        var x = new TextBlock { Text = "✕", FontSize = 10, Width = 18, Height = 18, TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 3, 0, 0), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, ToolTip = "Close", Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        x.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
        x.MouseLeftButtonDown += (_, e) => e.Handled = true;
        x.MouseLeftButtonUp += (_, e) => { e.Handled = true; close(); };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(iconHost);
        Grid.SetColumn(col, 1);
        grid.Children.Add(col);
        Grid.SetColumn(x, 1);
        grid.Children.Add(x);

        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid };
        card.MouseEnter += (_, _) => { card.SetResourceReference(Border.BackgroundProperty, "Brush.Hover"); x.Visibility = Visibility.Visible; time.Visibility = Visibility.Collapsed; };
        card.MouseLeave += (_, _) => { card.Background = Brushes.Transparent; x.Visibility = Visibility.Collapsed; time.Visibility = Visibility.Visible; };
        // ---- press, drag right to dismiss, release: a short press is a click ----
        var slide = new TranslateTransform();
        if (swipe == null) card.RenderTransform = slide;
        double startX = 0, lastDx = 0;
        bool dragging = false, pressed = false;
        double Dpi() => VisualTreeHelper.GetDpi(card).DpiScaleX;
        double CursorX() { Win32.GetCursorPos(out var pt); return pt.X / Dpi(); }

        card.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true; dragging = false; lastDx = 0; startX = CursorX();
            card.CaptureMouse();
        };
        card.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
            double dx = CursorX() - startX;
            if (!dragging && Math.Abs(dx) < 6) return;
            dragging = true;
            lastDx = dx;
            if (swipe != null) swipe(dx, false);
            else { slide.X = Math.Max(-20, dx); card.Opacity = Math.Clamp(1 - Math.Max(0, dx) / 320, 0.25, 1); }
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            card.ReleaseMouseCapture();
            if (!dragging) { click(); return; }
            e.Handled = true;
            if (swipe != null) { swipe(lastDx, true); return; }
            if (lastDx > 90)
            {
                var gone = new DoubleAnimation(slide.X, 420, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                gone.Completed += (_, _) => close();
                slide.BeginAnimation(TranslateTransform.XProperty, gone);
                card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(card.Opacity, 0, TimeSpan.FromMilliseconds(170)));
            }
            else
            {
                var back = new DoubleAnimation(slide.X, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 } };
                back.Completed += (_, _) => { slide.BeginAnimation(TranslateTransform.XProperty, null); slide.X = 0; };
                slide.BeginAnimation(TranslateTransform.XProperty, back);
                card.BeginAnimation(UIElement.OpacityProperty, null);
                card.Opacity = 1;
            }
        };
        return card;
    }
}

/// <summary>PearUI's own notification pop-ups: they slide in at the top right under the menu bar, and leave after a few seconds.</summary>
internal static class NotificationBanners
{
    private sealed class Banner : OverlayWindow
    {
        public readonly NotificationItem Item;
        public bool Hovered;
        public DateTime Until = DateTime.Now.AddSeconds(7);
        public double HeightPx;
        public double BaseLeft;   // where it rests (DIPs)

        public Banner(NotificationItem n, Action<Banner, bool> done, Action<Banner, double, bool> swipe) : base(SurfaceKind.Popup, noActivate: true)
        {
            Item = n;
            FallbackCornerRadius = 14;
            Width = 350;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            Content = new Border
            {
                Padding = new Thickness(4),
                Child = NotificationCards.Build(n, () => done(this, true), () => done(this, false), (dx, final) => swipe(this, dx, final)),
            };
            MouseEnter += (_, _) => Hovered = true;
            MouseLeave += (_, _) => { Hovered = false; Until = DateTime.Now.AddSeconds(3); };
        }
    }

    private static readonly List<Banner> Open = new();
    private static readonly DispatcherTimer Tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        NotificationService.Instance.Arrived += Show;
        Tick.Tick += (_, _) =>
        {
            foreach (var b in Open.ToList())
                if (!b.Hovered && DateTime.Now > b.Until) Remove(b, false);
        };
        Tick.Start();
    }

    public static void Stop()
    {
        if (!_started) return;
        _started = false;
        NotificationService.Instance.Arrived -= Show;
        Tick.Stop();
        foreach (var b in Open.ToList()) { try { b.Close(); } catch { } }
        Open.Clear();
    }

    private static void Show(NotificationItem n)
    {
        if (SystemStatus.GetDoNotDisturb() || !SettingsStore.Current.CustomNotifications) return;   // Focus: nothing pops up (it is still in the list)
        if (GameDetector.IsGameInFront()) return;   // never a banner over a game: it is still in the list afterwards
        var b = new Banner(n, (banner, clicked) =>
        {
            if (clicked) { NotificationCards.OpenApp(n); NotificationService.Instance.Dismiss(n.Id); }
            Remove(banner, clicked);
        }, Swipe);
        Open.Insert(0, b);
        while (Open.Count > 4) Remove(Open[^1], false);

        b.Opacity = 0;
        b.Show();
        b.UpdateLayout();
        Layout(newest: b);
    }

    /// <summary>Dragging a banner to the right: it follows the pointer and fades; let go past a short distance and it flies off, otherwise it springs back.</summary>
    private static void Swipe(Banner b, double dx, bool final)
    {
        if (!final)
        {
            b.Hovered = true;
            b.BeginAnimation(Window.LeftProperty, null);
            b.BeginAnimation(Window.OpacityProperty, null);
            b.Left = b.BaseLeft + Math.Max(-24, dx);
            b.Opacity = Math.Clamp(1 - Math.Max(0, dx) / 320, 0.25, 1);
            return;
        }
        if (dx > 90)
        {
            Open.Remove(b);
            var fly = new DoubleAnimation(b.Left, b.BaseLeft + 420, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            var fade = new DoubleAnimation(b.Opacity, 0, TimeSpan.FromMilliseconds(170));
            fade.Completed += (_, _) => { try { b.Close(); } catch { } };
            b.BeginAnimation(Window.LeftProperty, fly);
            b.BeginAnimation(Window.OpacityProperty, fade);
            Layout(null);   // the ones below move up
        }
        else
        {
            double from = b.Left;
            var back = new DoubleAnimation(from, b.BaseLeft, TimeSpan.FromMilliseconds(200)) { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 } };
            back.Completed += (_, _) => { b.BeginAnimation(Window.LeftProperty, null); b.Left = b.BaseLeft; };
            b.BeginAnimation(Window.LeftProperty, back);
            b.BeginAnimation(Window.OpacityProperty, null);
            b.Opacity = 1;
            b.Hovered = false;
            b.Until = DateTime.Now.AddSeconds(3);
        }
    }

    private static void Remove(Banner b, bool _)
    {
        if (!Open.Remove(b)) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => { try { b.Close(); } catch { } };
        b.BeginAnimation(Window.OpacityProperty, fade);
        Layout(null);
    }

    /// <summary>Stacks the banners under the menu bar at the right edge; the newest one slides in.</summary>
    private static void Layout(Banner newest)
    {
        var screen = Forms.Screen.PrimaryScreen;
        var wa = screen.WorkingArea;
        double s = Win32.GetScaleForScreen(screen);
        int gap = (int)(8 * s);
        int y = wa.Top + gap;
        foreach (var b in Open)
        {
            if (b.Content is FrameworkElement fe)
            {
                fe.Measure(new Size(b.Width, double.PositiveInfinity));
                b.Height = Math.Ceiling(fe.DesiredSize.Height);
            }
            int w = (int)Math.Ceiling(b.Width * s), h = (int)Math.Ceiling(b.Height * s);
            int x = wa.Right - w - (int)(12 * s);
            b.PlacePx(x, y, w, h);
            b.BaseLeft = x / s;
            if (b == newest)
            {
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                fade.Completed += (_, _) => { b.BeginAnimation(Window.OpacityProperty, null); b.Opacity = 1; };
                b.BeginAnimation(Window.OpacityProperty, fade);
                double left = x / s;
                var slide = new DoubleAnimation(left + 40, left, TimeSpan.FromMilliseconds(260)) { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 } };
                slide.Completed += (_, _) => { b.BeginAnimation(Window.LeftProperty, null); b.Left = left; };
                b.BeginAnimation(Window.LeftProperty, slide);
            }
            y += h + gap;
        }
    }
}
