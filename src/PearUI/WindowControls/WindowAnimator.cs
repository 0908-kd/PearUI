using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using GdiRect = System.Drawing.Rectangle;
using ImageLockMode = System.Drawing.Imaging.ImageLockMode;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Image = System.Windows.Controls.Image;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.WindowControls;

/// <summary>
/// The macOS close and minimise animations for the red and yellow buttons.
///
/// The window is photographed (PrintWindow), the picture is shown in a click-through overlay exactly where the window is, and the real
/// close or minimise happens underneath it: Windows' own animation for that window is switched off for a moment so the two do not
/// play on top of each other. Close fades and shrinks a little. Minimise is a genie: the picture is cut into thin strips that are pulled
/// towards the app's Dock icon (the bottom strips first), like on a Mac.
///
/// If anything cannot be done (animations off in Settings or in Windows, no picture, a tiny window, an exception) the close or
/// minimise simply happens without it, so the buttons never stop working.
/// </summary>
public static class WindowAnimator
{
    private const int Rows = 120;   // mesh rows: the funnel edge is straight between them, so this many is smooth
    private const double CloseMs = 170, MinimizeMs = 420;
    private static readonly HashSet<IntPtr> Busy = new();

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetWindowRectNative(IntPtr hwnd, out Win32.RECT r);

    public static void Close(IntPtr hwnd) => Run(hwnd, minimize: false);
    public static void Minimize(IntPtr hwnd) => Run(hwnd, minimize: true);

    private static void Plain(IntPtr hwnd, bool minimize)
    {
        if (minimize) WindowTracker.Minimize(hwnd); else WindowTracker.Close(hwnd);
    }


    // ---------- the animation thread
    // Closing or minimising a window makes PearUI's own thread busy (the Dock, Stage Manager and menu bar all update), which would make
    // the animation stutter. It runs on a thread of its own instead, so that work cannot hold a frame back.
    private static readonly object Gate = new();
    private static System.Windows.Threading.Dispatcher _disp;

    private static System.Windows.Threading.Dispatcher AnimDispatcher
    {
        get
        {
            lock (Gate)
            {
                if (_disp != null) return _disp;
                using var ready = new ManualResetEventSlim();
                var t = new Thread(() =>
                {
                    _disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                }) { IsBackground = true, Name = "PearUI window animations" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.Wait();
                return _disp;
            }
        }
    }

    /// <summary>Starts the thread and gets WPF ready on it, so the first animation is as quick as the others.</summary>
    public static void Warm()
    {
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                var w = new Window { Width = 1, Height = 1, WindowStyle = WindowStyle.None, AllowsTransparency = true, ShowInTaskbar = false };
                new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
                w.Close();
            });
        }
        catch { }
    }

    /// <summary>True while an animation is playing. PearUI holds back its own refresh of the Dock, Stage Manager and menu bar until it ends.</summary>
    public static bool IsPlaying { get { lock (Busy) return Busy.Count > 0; } }

    private static void Release(IntPtr hwnd)
    {
        bool last;
        lock (Busy) { Busy.Remove(hwnd); last = Busy.Count == 0; }
        // The window list was not refreshed while the animation played: catch up now, once.
        if (last) try { System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => WindowTracker.Instance.Refresh()); } catch { }
    }

    // ---------- opening a minimised window again: the genie in reverse
    // A minimised window cannot be photographed, so the picture taken when it was minimised is kept and played backwards.
    private sealed record Snap(BitmapSource Picture, Win32.RECT Frame, DateTime At);
    private static readonly Dictionary<IntPtr, Snap> Snaps = new();

    private static void Remember(IntPtr hwnd, BitmapSource picture, Win32.RECT frame)
    {
        lock (Snaps)
        {
            Snaps[hwnd] = new Snap(picture, frame, DateTime.Now);
            while (Snaps.Count > 8) Snaps.Remove(Snaps.OrderBy(kv => kv.Value.At).First().Key);   // pictures are big: keep the latest few
        }
    }

    /// <summary>Brings a minimised window back out of its Dock icon (and activates it); a plain restore when it has no picture to play.</summary>
    public static void Restore(IntPtr hwnd, bool activate = true)
    {
        void PlainRestore()
        {
            // A game is never restored with SW_RESTORE (it would come back windowed): ActivateWindow brings it back the way Alt+Tab does.
            if (!GameDetector.IsGameProcess(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            if (activate || GameDetector.IsGameProcess(hwnd)) Win32.ActivateWindow(hwnd);
        }

        Snap snap = null;
        if (SettingsStore.Current.WindowAnimations && Win32.IsWindow(hwnd) && Win32.IsIconic(hwnd) && !WindowHookInjector.IsAboveUs(hwnd))
            lock (Snaps)
                if (Snaps.TryGetValue(hwnd, out snap)) Snaps.Remove(hwnd);
        if (snap == null || DateTime.Now - snap.At > TimeSpan.FromHours(6)) { PlainRestore(); return; }

        lock (Busy) { if (!Busy.Add(hwnd)) return; }
        bool hasDock = App.Instance.TryGetDockIconCenter(hwnd, out var dock);   // UI thread only
        IntPtr anchor = App.Instance.DockZAnchor();
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try { new Player(hwnd, false, snap.Frame, snap.Picture, hasDock, dock, () => Release(hwnd), restore: true, activate: activate, anchor: anchor).Start(); }
                catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
            });
        }
        catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
    }

    /// <summary>A click on an app's Dock icon: bring all its minimised windows back and put the app in front.</summary>
    public static void ShowApp(RunningApp app)
    {
        if (app.Windows.Count == 0) return;
        var first = app.Windows[0].Hwnd;   // the most recently used window
        foreach (var w in app.Windows.Where(w => w.Minimized)) Restore(w.Hwnd, activate: w.Hwnd == first);
        bool animating;
        lock (Busy) animating = Busy.Contains(first);
        if (!animating) WindowTracker.ActivateApp(app);   // an animating window is activated by the animation when it ends
    }

    private static void Run(IntPtr hwnd, bool minimize)
    {
        if (!CanAnimate(hwnd)) { Plain(hwnd, minimize); return; }
        lock (Busy) { if (!Busy.Add(hwnd)) return; }   // a second click while it is still playing

        // Only the UI thread may ask the Dock where the icon is.
        System.Windows.Point dock = default;
        bool hasDock = minimize && App.Instance.TryGetDockIconCenter(hwnd, out dock);
        IntPtr anchor = App.Instance.DockZAnchor();
        Win32.RECT frame;
        try { frame = Win32.GetFrameBounds(hwnd); }
        catch { Release(hwnd); Plain(hwnd, minimize); return; }

        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try
                {
                    var picture = Capture(hwnd, frame);
                    if (picture == null) { Release(hwnd); Plain(hwnd, minimize); return; }
                    if (minimize) Remember(hwnd, picture, frame);
                    new Player(hwnd, minimize, frame, picture, hasDock, dock, () => Release(hwnd), anchor: anchor).Start();
                }
                catch (Exception ex)
                {
                    Log(ex);
                    Release(hwnd);
                    Plain(hwnd, minimize);
                }
            });
        }
        catch (Exception ex)
        {
            Log(ex);
            Release(hwnd);
            Plain(hwnd, minimize);
        }
    }

    // Fall back to the plain action, but leave a trace so a broken animation can be found.
    private static void Log(Exception ex)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(SettingsStore.Folder, "error.log"), $"[{DateTime.Now:O}] window animation: {ex}{Environment.NewLine}{Environment.NewLine}"); } catch { }
    }

    private static bool CanAnimate(IntPtr hwnd)
    {
        try
        {
            if (!SettingsStore.Current.WindowAnimations) return false;
            if (GameDetector.IsGameProcess(hwnd)) return false;   // games are left alone
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
            if (WindowHookInjector.IsAboveUs(hwnd)) return false;   // Windows would refuse the close/minimise anyway
            var f = Win32.GetFrameBounds(hwnd);
            return f.Width >= 160 && f.Height >= 80;
        }
        catch { return false; }
    }

    /// <summary>
    /// PrintWindow draws the window alone. The red, yellow and green buttons (and the cover that hides the Windows buttons behind them) are
    /// separate windows of PearUI, so they are missing from it, and the Windows buttons would show instead while the window shrinks.
    /// The title bar band is therefore copied from the screen as it really looks, buttons included.
    /// </summary>
    private static void PasteTitleBarFromScreen(IntPtr dstDc, Win32.RECT windowRect, Win32.RECT frame)
    {
        int band = Math.Min(frame.Height, (int)Math.Ceiling(40 * Win32.GetScaleForMonitorRect(frame)));
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;
        try
        {
            // SRCCOPY | CAPTUREBLT: CAPTUREBLT also takes in layered windows such as PearUI's buttons.
            BitBlt(dstDc, frame.Left - windowRect.Left, frame.Top - windowRect.Top, frame.Width, band, screen, frame.Left, frame.Top, 0x00CC0020 | 0x40000000);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>A picture of the window's visible area, or null when it cannot be taken.</summary>
    private static BitmapSource Capture(IntPtr hwnd, Win32.RECT frame)
    {
        if (!GetWindowRectNative(hwnd, out var wr) || wr.Width <= 0 || wr.Height <= 0) return null;
        using var bmp = new Bitmap(wr.Width, wr.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr dc = g.GetHdc();
            bool ok;
            try
            {
                ok = PrintWindow(hwnd, dc, 2 /*PW_RENDERFULLCONTENT: includes GPU-drawn content*/);
                if (ok) PasteTitleBarFromScreen(dc, wr, frame);
            }
            finally { g.ReleaseHdc(dc); }
            if (!ok) return null;
        }

        var data = bmp.LockBits(new GdiRect(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        BitmapSource full;
        try { full = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * data.Height, data.Stride); }
        finally { bmp.UnlockBits(data); }
        full.Freeze();

        // The window rectangle includes the invisible resize border and shadow area; keep only what is drawn.
        int x = Math.Clamp(frame.Left - wr.Left, 0, bmp.Width - 1), y = Math.Clamp(frame.Top - wr.Top, 0, bmp.Height - 1);
        int w = Math.Min(frame.Width, bmp.Width - x), h = Math.Min(frame.Height, bmp.Height - y);
        if (w < 50 || h < 50) return null;
        var cropped = new CroppedBitmap(full, new Int32Rect(x, y, w, h));
        // PrintWindow leaves the alpha bytes at 0: make the picture opaque, or the 3D surface of the genie draws it see-through.
        var opaque = new FormatConvertedBitmap(cropped, PixelFormats.Pbgra32, null, 0);
        opaque.Freeze();
        return opaque;
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    private sealed class Player
    {
        private readonly IntPtr _hwnd;
        private readonly bool _minimize;
        private readonly Win32.RECT _frame;
        private readonly BitmapSource _picture;
        private readonly Action _done;
        private readonly bool _hasDock;
        private readonly System.Windows.Point _dock;
        private readonly Window _win = new()
        {
            // Not AllowsTransparency: a layered window has to copy every frame back from the graphics card, which is far too slow for a
            // big window. A normal window with a glass frame over its whole area is see-through just the same and stays on the GPU.
            WindowStyle = WindowStyle.None, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, ResizeMode = ResizeMode.NoResize, Focusable = false,
        };
        private readonly Canvas _canvas = new();
        private readonly System.Diagnostics.Stopwatch _clock = new();
        private MeshGeometry3D _mesh;
        private Viewport3D _viewport;
        private Image _image;
        private double _s = 1, _ox, _oy, _tx, _ty;
        private int _frames;

        private readonly bool _restore, _activate;
        private readonly IntPtr _anchor;   // the animation sits just below this window (the Dock), or at the top when zero
        private bool _restoreIssued, _shownSeen;
        private double _issuedAt, _shownAt;

        public Player(IntPtr hwnd, bool minimize, Win32.RECT frame, BitmapSource picture, bool hasDock, System.Windows.Point dock, Action done,
                      bool restore = false, bool activate = false, IntPtr anchor = default)
        {
            _anchor = anchor;
            _restore = restore; _activate = activate;
            _hwnd = hwnd; _minimize = minimize || restore; _frame = frame; _picture = picture; _hasDock = hasDock; _dock = dock; _done = done;
        }

        public void Start()
        {
            _s = Win32.GetScaleForMonitorRect(_frame);
            var rect = _frame;
            double fw = _frame.Width / _s, fh = _frame.Height / _s;

            // Where a minimised window goes: its app's Dock icon, otherwise the bottom centre of the screen.
            double tx = (_frame.Left + _frame.Right) / 2.0, ty;
            if (_minimize)
            {
                if (_hasDock) { tx = _dock.X; ty = _dock.Y; }
                else { var mon = Win32.GetMonitorInfoFor(_hwnd).rcMonitor; ty = mon.Bottom - 24 * _s; }
                // The overlay covers the window and the target.
                rect = new Win32.RECT(Math.Min(rect.Left, (int)tx - 40), Math.Min(rect.Top, (int)ty - 40),
                                      Math.Max(rect.Right, (int)tx + 40), Math.Max(rect.Bottom, (int)ty + 40));
            }
            else ty = 0;

            _ox = (_frame.Left - rect.Left) / _s;
            _oy = (_frame.Top - rect.Top) / _s;
            _tx = (tx - rect.Left) / _s;
            _ty = (ty - rect.Top) / _s;

            _win.Width = rect.Width / _s;
            _win.Height = rect.Height / _s;
            _win.Content = _canvas;
            BuildContent(fw, fh);

            System.Windows.Shell.WindowChrome.SetWindowChrome(_win, new System.Windows.Shell.WindowChrome
            {
                GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
            var handle = new System.Windows.Interop.WindowInteropHelper(_win).EnsureHandle();
            Win32.AddExStyle(handle, 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/);
            var source = System.Windows.Interop.HwndSource.FromHwnd(handle);
            if (source?.CompositionTarget != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32.DwmExtendFrameIntoClientArea(handle, ref margins);
            Backdrop.EnableClear(handle);                    // fully see-through, nothing blurred behind it
            Backdrop.SetCorners(handle, false, null);        // no rounded corners, no border
            // Clicks go through to whatever is underneath (a layered window would do this with an extended style; this one answers the hit test).
            source?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0084 /*WM_NCHITTEST*/) { handled = true; return new IntPtr(-1) /*HTTRANSPARENT*/; }
                return IntPtr.Zero;
            });
            Win32.SetWindowPos(handle, _anchor != IntPtr.Zero ? _anchor : Win32.HWND_TOPMOST, rect.Left, rect.Top, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            _win.Show();
            Win32.SetWindowPos(handle, _anchor != IntPtr.Zero ? _anchor : Win32.HWND_TOPMOST, rect.Left, rect.Top, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

            CompositionTarget.Rendering += OnFrame;
        }

        private void BuildContent(double fw, double fh)
        {
            if (!_minimize)
            {
                _image = new Image
                {
                    Source = _picture, Width = fw, Height = fh, Stretch = Stretch.Fill,
                    RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1, 1),
                    Clip = new RectangleGeometry(new Rect(0, 0, fw, fh), 8, 8),   // Windows 11's rounded corners
                };
                Canvas.SetLeft(_image, _ox);
                Canvas.SetTop(_image, _oy);
                _canvas.Children.Add(_image);
                return;
            }

            // One textured mesh instead of many rectangles: its edges are straight lines between rows, so the funnel is smooth.
            double w = _win.Width, h = _win.Height;
            _mesh = new MeshGeometry3D();
            for (int j = 0; j <= Rows; j++)
            {
                double v = (double)j / Rows;
                _mesh.TextureCoordinates.Add(new System.Windows.Point(0, v));
                _mesh.TextureCoordinates.Add(new System.Windows.Point(1, v));
            }
            for (int i = 0; i < Rows; i++)
            {
                int a = 2 * i, b = a + 1, c = a + 2, d = a + 3;   // top-left, top-right, bottom-left, bottom-right
                _mesh.TriangleIndices.Add(a); _mesh.TriangleIndices.Add(c); _mesh.TriangleIndices.Add(d);
                _mesh.TriangleIndices.Add(a); _mesh.TriangleIndices.Add(d); _mesh.TriangleIndices.Add(b);
            }
            var brush = new ImageBrush(_picture) { Stretch = Stretch.Fill };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);    // with a full white ambient light below it is the picture as it is, and it keeps the alpha
            var model = new GeometryModel3D(_mesh, material) { BackMaterial = material };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            group.Children.Add(model);
            _viewport = new Viewport3D
            {
                Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false,
                // World x/y are the window's DIP coordinates (y up), so the camera looks straight at it from the front.
                Camera = new OrthographicCamera(new Point3D(w / 2, -h / 2, 10), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), w),
            };
            _viewport.Children.Add(new ModelVisual3D { Content = group });
            _canvas.Children.Add(_viewport);
            Layout(0);
        }

        private void OnFrame(object sender, EventArgs e)
        {
            // The first frame has drawn the picture over the window: only now do the real thing, so nothing flashes.
            if (_frames++ == 0)
            {
                _clock.Start();
                if (!_restore) DoAction();
                return;
            }

            if (_restore) { OnRestoreFrame(); return; }

            double ms = _minimize ? MinimizeMs : CloseMs;
            double t = Math.Min(_clock.Elapsed.TotalMilliseconds / ms, 1);
            if (_minimize) Layout(t); else Fade(t);

            if (t >= 1) Finish();
        }

        /// <summary>The genie backwards: the funnel opens up out of the Dock icon; only then does the real window come back, under the full picture.</summary>
        private void OnRestoreFrame()
        {
            double el = _clock.Elapsed.TotalMilliseconds;
            if (!_restoreIssued)
            {
                double t = Math.Min(el / MinimizeMs, 1);
                Layout(1 - t);
                if (t >= 1)
                {
                    _restoreIssued = true;
                    _issuedAt = el;
                    try
                    {
                        int on = 1;
                        Win32.DwmSetWindowAttribute(_hwnd, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, sizeof(int));
                    }
                    catch { }
                    Win32.ShowWindowAsync(_hwnd, Win32.SW_RESTORE);
                }
                return;
            }

            // The picture stays until the window is really back and has had a moment to paint, or a second has gone by.
            if (!_shownSeen && !Win32.IsIconic(_hwnd))
            {
                _shownSeen = true;
                _shownAt = el;
                if (_activate) Win32.ActivateWindow(_hwnd);
            }
            if ((_shownSeen && el - _shownAt > 120) || el - _issuedAt > 800) Finish();
        }

        private void Fade(double t)
        {
            double e = t * t;                       // ease in: starts gently, leaves quickly
            double k = 1 - 0.07 * e;
            var st = (ScaleTransform)_image.RenderTransform;
            st.ScaleX = st.ScaleY = k;
            _image.Opacity = 1 - e;
        }

        /// <summary>The genie: every row of the picture is pulled towards the target; the bottom rows lead, so the window narrows into a funnel.</summary>
        private void Layout(double t)
        {
            double fw = _frame.Width / _s, fh = _frame.Height / _s;
            const double lead = 0.7;
            var pts = new Point3DCollection(2 * (Rows + 1));
            double prevY = double.NegativeInfinity;
            for (int j = 0; j <= Rows; j++)
            {
                double y = (double)j / Rows;                                     // 0 = top edge of the window, 1 = bottom edge
                double u = Math.Clamp(t * (1 + lead) - (1 - y) * lead, 0, 1);    // the bottom is ahead of the top
                double e = u * u * (3 - 2 * u);
                double y0 = _oy + y * fh;
                double sy = y0 + (_ty - y0) * e;
                sy = Math.Max(sy, prevY + 0.01);                                 // rows never cross, even when the target is above the window's bottom
                prevY = sy;
                double c = (_ox + fw / 2) + (_tx - (_ox + fw / 2)) * e;
                double hw = fw * (1 - 0.95 * e) / 2;
                pts.Add(new Point3D(c - hw, -sy, 0));
                pts.Add(new Point3D(c + hw, -sy, 0));
            }
            _mesh.Positions = pts;
            _viewport.Opacity = t > 0.85 ? 1 - (t - 0.85) / 0.15 : 1;
        }

        private void DoAction()
        {
            try
            {
                // Windows' own close / minimise animation would play under ours: turn it off for this window for a moment.
                int on = 1;
                Win32.DwmSetWindowAttribute(_hwnd, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, sizeof(int));
            }
            catch { }
            Plain(_hwnd, _minimize);
        }

        private void Finish()
        {
            CompositionTarget.Rendering -= OnFrame;
            try { _win.Close(); } catch { }
            _done();

            // Give the window time to go (or to refuse: a "save changes?" box), then restore Windows' transitions for it.
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (Win32.IsWindow(_hwnd))
                    {
                        int off = 0;
                        Win32.DwmSetWindowAttribute(_hwnd, 3, ref off, sizeof(int));
                    }
                }
                catch { }
            };
            timer.Start();
        }
    }
}
