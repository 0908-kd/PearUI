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
/// The close and minimise animations of the red and yellow buttons, and the genie back out of the Dock on restore.
/// The window is photographed and the picture is animated in a click-through overlay while the real close or minimise happens underneath,
/// with Windows' own transition switched off for that window. Anything that fails falls back to a plain close or minimise.
/// </summary>
public static class WindowAnimator
{
    private const int Rows = 120;   // mesh rows: enough for a smooth funnel edge
    private const double CloseMs = 170, MinimizeMs = 410, RestoreMs = 370;
    private static readonly HashSet<IntPtr> Busy = new();

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetWindowRectNative(IntPtr hwnd, out Win32.RECT r);

    public static void Close(IntPtr hwnd) => Run(hwnd, minimize: false);
    public static void Minimize(IntPtr hwnd)
    {
        if (StageManager.StageManager.Instance.Enabled && StageManager.StageManager.Instance.IsManagedScreen(hwnd) && !GameDetector.IsGameWindow(hwnd))
        {
            StageManager.StageManager.Instance.MinimizeToStrip(hwnd);
            return;
        }
        Run(hwnd, minimize: true);
    }

    internal static BitmapSource CaptureSnapshot(IntPtr hwnd, Win32.RECT frame)
    {
        try { return CaptureFast(hwnd, frame); }
        catch { return null; }
    }

    private static BitmapSource CaptureFast(IntPtr hwnd, Win32.RECT frame)
    {
        if (frame.Width > 0 && frame.Height > 0 && hwnd == Win32.GetForegroundWindow())
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen != IntPtr.Zero)
            {
                try
                {
                    using var bmp = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        IntPtr dc = g.GetHdc();
                        try { BitBlt(dc, 0, 0, frame.Width, frame.Height, screen, frame.Left, frame.Top, 0x40CC0020 /*SRCCOPY | CAPTUREBLT*/); }
                        finally { g.ReleaseHdc(dc); }
                    }
                    var data = bmp.LockBits(new GdiRect(0, 0, frame.Width, frame.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        var src = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * frame.Height, data.Stride);
                        src.Freeze();
                        return src;
                    }
                    finally { bmp.UnlockBits(data); }
                }
                catch { }
                finally { ReleaseDC(IntPtr.Zero, screen); }
            }
        }
        return Capture(hwnd, frame);
    }

    internal static void RunStageTuck(
        IntPtr hwnd, Win32.RECT fromPx, Win32.RECT toPx, int minimizeCmd,
        int durationMs, int delayMs, Action<BitmapSource> onCaptured, Action onComplete = null)
    {
        if (hwnd == IntPtr.Zero || fromPx.Width <= 0 || fromPx.Height <= 0 || toPx.Width <= 0 || toPx.Height <= 0)
        {
            if (hwnd != IntPtr.Zero) Win32.ShowWindowAsync(hwnd, minimizeCmd);
            onComplete?.Invoke();
            return;
        }

        if (!SettingsStore.Current.WindowAnimations || GameDetector.IsGameInFront())
        {
            Win32.ShowWindowAsync(hwnd, minimizeCmd);
            onComplete?.Invoke();
            return;
        }

        try
        {
            if (hwnd == Win32.GetForegroundWindow())
            {
                var fgPic = CaptureFast(hwnd, fromPx);
                StartTuck(fgPic);
                return;
            }
            Task.Run(() => Capture(hwnd, fromPx)).ContinueWith(t =>
            {
                var pic = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                StartTuck(pic);
            }, TaskScheduler.Default);
        }
        catch
        {
            Win32.ShowWindowAsync(hwnd, minimizeCmd);
            onComplete?.Invoke();
        }

        void StartTuck(BitmapSource pic)
        {
            if (pic == null)
            {
                Win32.ShowWindowAsync(hwnd, minimizeCmd);
                InvokeMain(onComplete);
                return;
            }
            if (onCaptured != null) InvokeMain(() => onCaptured(pic));
            try
            {
                AnimDispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        new StageCardPlayer(pic, fromPx, toPx, 0, 26, durationMs, delayMs, fadeOnReveal: false,
                            onReveal: null, onComplete: onComplete, minimizeHwnd: hwnd, minimizeCmd: minimizeCmd).Start();
                    }
                    catch
                    {
                        Win32.ShowWindowAsync(hwnd, minimizeCmd);
                        InvokeMain(onComplete);
                    }
                });
            }
            catch
            {
                Win32.ShowWindowAsync(hwnd, minimizeCmd);
                InvokeMain(onComplete);
            }
        }
    }

    internal static void RunStageCard(
        ImageSource picture, Win32.RECT fromPx, Win32.RECT toPx,
        double fromTiltDeg, double toTiltDeg, int durationMs, int delayMs,
        bool fadeOnReveal, Action onReveal = null, Action onComplete = null)
    {
        if (picture == null || fromPx.Width <= 0 || fromPx.Height <= 0 || toPx.Width <= 0 || toPx.Height <= 0
            || !SettingsStore.Current.WindowAnimations || GameDetector.IsGameInFront())
        {
            onReveal?.Invoke();
            onComplete?.Invoke();
            return;
        }

        var frozen = picture.IsFrozen ? picture : picture.CloneCurrentValue();
        if (frozen.CanFreeze) frozen.Freeze();

        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try { new StageCardPlayer(frozen, fromPx, toPx, fromTiltDeg, toTiltDeg, durationMs, delayMs, fadeOnReveal, onReveal, onComplete).Start(); }
                catch { InvokeMain(onReveal); InvokeMain(onComplete); }
            });
        }
        catch { onReveal?.Invoke(); onComplete?.Invoke(); }
    }

    internal static StageDragPreview StartStageDrag(ImageSource picture, Win32.RECT startPx, double startTiltDeg)
    {
        if (picture == null || startPx.Width <= 0 || startPx.Height <= 0 || GameDetector.IsGameInFront()) return null;
        var frozen = picture.IsFrozen ? picture : picture.CloneCurrentValue();
        if (frozen.CanFreeze) frozen.Freeze();
        return new StageDragPreview(frozen, startPx, startTiltDeg);
    }

    private static void InvokeMain(Action action)
    {
        if (action == null) return;
        try
        {
            var app = System.Windows.Application.Current;
            if (app != null) app.Dispatcher.BeginInvoke(action);
            else action();
        }
        catch { }
    }

    private static Window CreateClearOverlayWindow(Win32.RECT rectPx, UIElement content, out double scale)
    {
        scale = Win32.GetScaleForMonitorRect(rectPx);
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            IsHitTestVisible = false,
            Background = Brushes.Transparent,
            Width = Math.Max(1, rectPx.Width / scale),
            Height = Math.Max(1, rectPx.Height / scale),
            Content = content,
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
        {
            GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        var handle = new System.Windows.Interop.WindowInteropHelper(win).EnsureHandle();
        Win32.AddExStyle(handle, 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/ | 0x20 /*TRANSPARENT*/);
        var source = System.Windows.Interop.HwndSource.FromHwnd(handle);
        if (source?.CompositionTarget != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
        var margins = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Win32.DwmExtendFrameIntoClientArea(handle, ref margins);
        Backdrop.EnableClear(handle);
        Backdrop.SetCorners(handle, false, null);
        source?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == 0x0084 /*WM_NCHITTEST*/) { handled = true; return new IntPtr(-1) /*HTTRANSPARENT*/; }
            return IntPtr.Zero;
        });
        Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, rectPx.Left, rectPx.Top, rectPx.Width, rectPx.Height, Win32.SWP_NOACTIVATE);
        win.Show();
        Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, rectPx.Left, rectPx.Top, rectPx.Width, rectPx.Height, Win32.SWP_NOACTIVATE);
        return win;
    }

    /// <summary>
    /// Fixed-size 3D viewport with a true PerspectiveCamera and GPU Transform3DGroup so Stage Manager transitions
    /// never rebuild mesh vertices or suffer diagonal affine shearing.
    /// </summary>
    private sealed class StageQuad
    {
        public readonly Viewport3D Viewport;
        private readonly ScaleTransform3D _scale = new(1, 1, 1);
        private readonly AxisAngleRotation3D _rot = new(new Vector3D(0, 1, 0), 0);
        private readonly TranslateTransform3D _trans = new();

        public StageQuad(ImageSource img, double viewW, double viewH)
        {
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection { new(-0.5, -0.5, 0), new(0.5, -0.5, 0), new(0.5, 0.5, 0), new(-0.5, 0.5, 0) },
                TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
                TextureCoordinates = new PointCollection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            };
            var brush = new ImageBrush(img) { Stretch = Stretch.Fill };
            brush.Freeze();
            var mat = new DiffuseMaterial(brush);
            var model = new GeometryModel3D(mesh, mat)
            {
                BackMaterial = mat,
                Transform = new Transform3DGroup
                {
                    Children = { _scale, new RotateTransform3D(_rot), _trans },
                },
            };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            group.Children.Add(model);

            double camZ = Math.Max(1800.0, viewW * 1.5);
            double fovDeg = 2.0 * Math.Atan((viewW * 0.5) / camZ) * 180.0 / Math.PI;
            Viewport = new Viewport3D
            {
                Width = viewW, Height = viewH, ClipToBounds = true, IsHitTestVisible = false,
                Camera = new PerspectiveCamera(new Point3D(viewW * 0.5, -viewH * 0.5, camZ), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), fovDeg)
                {
                    NearPlaneDistance = 1,
                    FarPlaneDistance = camZ * 4,
                },
                Children = { new ModelVisual3D { Content = group } },
            };
        }

        public void Set(double cx, double cy, double w, double h, double tiltDeg)
        {
            _scale.ScaleX = w;
            _scale.ScaleY = h;
            _rot.Angle = tiltDeg;
            _trans.OffsetX = cx;
            _trans.OffsetY = -cy;
        }
    }

    private sealed class StageCardPlayer
    {
        private readonly ImageSource _img;
        private readonly Win32.RECT _from, _to, _bounds;
        private readonly double _fromTilt, _toTilt, _durationMs, _delayMs;
        private readonly bool _fadeOnReveal;
        private readonly Action _onReveal, _onComplete;
        private readonly IntPtr _minHwnd;
        private readonly int _minCmd;
        private readonly System.Diagnostics.Stopwatch _clock = new();
        private Window _win;
        private StageQuad _quad;
        private double _scale;
        private bool _revealed, _minimized;

        public StageCardPlayer(ImageSource img, Win32.RECT from, Win32.RECT to, double fromTilt, double toTilt,
            int durationMs, int delayMs, bool fadeOnReveal, Action onReveal, Action onComplete,
            IntPtr minimizeHwnd = default, int minimizeCmd = 0)
        {
            _img = img; _from = from; _to = to; _fromTilt = fromTilt; _toTilt = toTilt;
            _durationMs = Math.Max(80, durationMs); _delayMs = Math.Max(0, delayMs);
            _fadeOnReveal = fadeOnReveal; _onReveal = onReveal; _onComplete = onComplete;
            _minHwnd = minimizeHwnd; _minCmd = minimizeCmd;
            const int pad = 32;
            _bounds = new Win32.RECT(
                Math.Min(from.Left, to.Left) - pad, Math.Min(from.Top, to.Top) - pad,
                Math.Max(from.Right, to.Right) + pad, Math.Max(from.Bottom, to.Bottom) + pad);
        }

        public void Start()
        {
            _scale = Win32.GetScaleForMonitorRect(_bounds);
            _quad = new StageQuad(_img, Math.Max(1, _bounds.Width / _scale), Math.Max(1, _bounds.Height / _scale));
            Apply(0);
            _win = CreateClearOverlayWindow(_bounds, _quad.Viewport, out _scale);
            _clock.Start();
            CompositionTarget.Rendering += OnFrame;
        }

        private void Apply(double t)
        {
            double e = 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 4);
            double fl = (_from.Left - _bounds.Left) / _scale, ft = (_from.Top - _bounds.Top) / _scale;
            double fw = _from.Width / _scale, fh = _from.Height / _scale;
            double tl = (_to.Left - _bounds.Left) / _scale, tt = (_to.Top - _bounds.Top) / _scale;
            double tw = _to.Width / _scale, th = _to.Height / _scale;

            double fcx = fl + fw * 0.5, fcy = ft + fh * 0.5;
            double tcx = tl + tw * 0.5, tcy = tt + th * 0.5;

            double cx = fcx + (tcx - fcx) * e;
            double cy = fcy + (tcy - fcy) * e;
            double w = Math.Max(8, fw + (tw - fw) * e);
            double h = Math.Max(8, fh + (th - fh) * e);
            double tilt = _fromTilt + (_toTilt - _fromTilt) * e;

            _quad.Set(cx, cy, w, h, tilt);
            _quad.Viewport.Opacity = _fadeOnReveal && t > 0.84 ? Math.Clamp((1 - t) / 0.16, 0, 1) : 1;
        }

        private void OnFrame(object sender, EventArgs e)
        {
            if (!_minimized && _minHwnd != IntPtr.Zero)
            {
                _minimized = true;
                Win32.ShowWindowAsync(_minHwnd, _minCmd);
            }
            double el = _clock.Elapsed.TotalMilliseconds;
            if (el < _delayMs) { Apply(0); return; }
            double t = Math.Min((el - _delayMs) / _durationMs, 1);
            if (_fadeOnReveal && !_revealed && t >= 0.84) { _revealed = true; InvokeMain(_onReveal); }
            Apply(t);
            if (t >= 1)
            {
                CompositionTarget.Rendering -= OnFrame;
                if (!_revealed) { _revealed = true; InvokeMain(_onReveal); }
                try { _win.Close(); } catch { }
                InvokeMain(_onComplete);
            }
        }
    }

    internal sealed class StageDragPreview : IDisposable
    {
        private const int BoxDip = 520;
        private readonly object _gate = new();
        private Window _win;
        private IntPtr _hwnd;
        private StageQuad _quad;
        private double _scale, _tilt;
        private Win32.RECT _targetRect;
        private bool _dirty, _closed;

        public StageDragPreview(ImageSource img, Win32.RECT startPx, double startTilt)
        {
            _targetRect = startPx;
            _tilt = startTilt;
            _dirty = true;
            AnimDispatcher.BeginInvoke(() =>
            {
                if (_closed) return;
                _scale = Win32.GetScaleForMonitorRect(startPx);
                int boxPx = (int)Math.Ceiling(BoxDip * _scale);
                int cx = (startPx.Left + startPx.Right) / 2;
                int cy = (startPx.Top + startPx.Bottom) / 2;
                var box = new Win32.RECT(cx - boxPx / 2, cy - boxPx / 2, cx + boxPx / 2, cy + boxPx / 2);
                double viewDip = boxPx / _scale;
                _quad = new StageQuad(img, viewDip, viewDip);
                _quad.Set(BoxDip * 0.5, BoxDip * 0.5, Math.Max(8, startPx.Width / _scale), Math.Max(8, startPx.Height / _scale), startTilt);
                _win = CreateClearOverlayWindow(box, _quad.Viewport, out _scale);
                _hwnd = new System.Windows.Interop.WindowInteropHelper(_win).Handle;
                CompositionTarget.Rendering += OnFrame;
            });
        }

        public void Update(Win32.RECT rectPx, double tiltDeg)
        {
            lock (_gate)
            {
                if (_closed) return;
                _targetRect = rectPx;
                _tilt = tiltDeg;
                _dirty = true;
            }
        }

        private void OnFrame(object sender, EventArgs e)
        {
            Win32.RECT r;
            double tilt;
            lock (_gate)
            {
                if (_closed) { CompositionTarget.Rendering -= OnFrame; return; }
                if (!_dirty || _win == null || _hwnd == IntPtr.Zero) return;
                _dirty = false;
                r = _targetRect;
                tilt = _tilt;
            }
            int boxPx = (int)Math.Ceiling(BoxDip * _scale);
            int cx = (r.Left + r.Right) / 2;
            int cy = (r.Top + r.Bottom) / 2;
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, cx - boxPx / 2, cy - boxPx / 2, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            _quad.Set(BoxDip * 0.5, BoxDip * 0.5, Math.Max(8, r.Width / _scale), Math.Max(8, r.Height / _scale), tilt);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
            }
            AnimDispatcher.BeginInvoke(() =>
            {
                CompositionTarget.Rendering -= OnFrame;
                try { _win?.Close(); } catch { }
                _win = null;
            });
        }
    }

    private static void Plain(IntPtr hwnd, bool minimize)
    {
        if (minimize) WindowTracker.Minimize(hwnd); else WindowTracker.Close(hwnd);
    }


    // ---------- the animation thread
    // Runs on its own thread: closing or minimising makes PearUI's UI thread busy (the Dock, Stage Manager and menu bar refresh), which
    // would stall the frames.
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

    /// <summary>Starts the thread and warms up WPF on it, so the first animation is as quick as the others.</summary>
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

    /// <summary>True while an animation is playing; PearUI holds back its own window refresh until it ends.</summary>
    public static bool IsPlaying { get { lock (Busy) return Busy.Count > 0; } }

    private static void Release(IntPtr hwnd)
    {
        bool last;
        lock (Busy) { Busy.Remove(hwnd); last = Busy.Count == 0; }
        // The window list was not refreshed during the animation: catch up once.
        if (last) try { System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => WindowTracker.Instance.Refresh()); } catch { }
    }

    // ---------- opening a minimised window again: the genie in reverse
    // A minimised window can't be photographed, so the picture from when it was minimised is kept and played backwards.
    private sealed record Snap(BitmapSource Picture, Win32.RECT Frame, DateTime At);
    private static readonly Dictionary<IntPtr, Snap> Snaps = new();

    private static void Remember(IntPtr hwnd, BitmapSource picture, Win32.RECT frame)
    {
        lock (Snaps)
        {
            Snaps[hwnd] = new Snap(picture, frame, DateTime.Now);
            while (Snaps.Count > 8) Snaps.Remove(Snaps.OrderBy(kv => kv.Value.At).First().Key);   // pictures are big: keep a few
        }
    }

    /// <summary>Brings a minimised window back out of its Dock icon; a plain restore when there is no picture to play.</summary>
    public static void Restore(IntPtr hwnd, bool activate = true)
    {
        void PlainRestore()
        {
            // A game is never restored with SW_RESTORE (it would come back windowed): ActivateWindow does it the way Alt+Tab does.
            if (!GameDetector.IsGameProcess(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            if (activate || GameDetector.IsGameProcess(hwnd)) Win32.ActivateWindow(hwnd);
        }

        Snap snap = null;
        if (SettingsStore.Current.WindowAnimations && Win32.IsWindow(hwnd) && Win32.IsIconic(hwnd) && !WindowHookInjector.IsAboveUs(hwnd))
            lock (Snaps)
                if (Snaps.TryGetValue(hwnd, out snap)) Snaps.Remove(hwnd);
        if (snap == null || DateTime.Now - snap.At > TimeSpan.FromHours(6)) { PlainRestore(); return; }

        lock (Busy) { if (!Busy.Add(hwnd)) return; }
        bool hasDock = App.Instance.TryGetDockIconCenter(hwnd, out var dock, out double dockWidth);   // UI thread only
        IntPtr anchor = App.Instance.DockZAnchor();
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try { new Player(hwnd, false, snap.Frame, snap.Picture, hasDock, dock, () => Release(hwnd), restore: true, activate: activate, anchor: anchor, dockWidthPx: dockWidth).Start(); }
                catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
            });
        }
        catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
    }

    /// <summary>A click on an app's Dock icon: bring its minimised windows back and put the app in front.</summary>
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
        double dockWidth = 0;
        bool hasDock = minimize && App.Instance.TryGetDockIconCenter(hwnd, out dock, out dockWidth);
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
                    new Player(hwnd, minimize, frame, picture, hasDock, dock, () => Release(hwnd), anchor: anchor, dockWidthPx: dockWidth).Start();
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

    // Fall back to the plain action, and leave a trace in the error log.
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
    /// PrintWindow doesn't include PearUI's own button windows, so the Windows buttons would show instead while the window shrinks. The title
    /// bar band is therefore copied from the screen as it really looks.
    /// </summary>
    private static void PasteTitleBarFromScreen(IntPtr dstDc, Win32.RECT windowRect, Win32.RECT frame)
    {
        int band = Math.Min(frame.Height, (int)Math.Ceiling(40 * Win32.GetScaleForMonitorRect(frame)));
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;
        try
        {
            // CAPTUREBLT includes layered windows such as the buttons.
            BitBlt(dstDc, frame.Left - windowRect.Left, frame.Top - windowRect.Top, frame.Width, band, screen, frame.Left, frame.Top, 0x00CC0020 | 0x40000000);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>A picture of the window's visible area, or null when it can't be taken.</summary>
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

        // The window rectangle includes the invisible resize border and shadow: keep only what is drawn.
        int x = Math.Clamp(frame.Left - wr.Left, 0, bmp.Width - 1), y = Math.Clamp(frame.Top - wr.Top, 0, bmp.Height - 1);
        int w = Math.Min(frame.Width, bmp.Width - x), h = Math.Min(frame.Height, bmp.Height - y);
        if (w < 50 || h < 50) return null;
        var cropped = new CroppedBitmap(full, new Int32Rect(x, y, w, h));
        // PrintWindow leaves alpha at 0: make the picture opaque, or the genie's 3D surface draws it see-through.
        var opaque = new FormatConvertedBitmap(cropped, PixelFormats.Pbgra32, null, 0);
        opaque.Freeze();
        return opaque;
    }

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
            // Not AllowsTransparency: a layered window copies every frame back from the GPU, far too slow for a big window. A glass-frame window is
            // just as see-through and stays on the GPU.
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
        private readonly IntPtr _anchor;   // the animation sits just below this window (the Dock); topmost when zero
        private bool _restoreIssued, _shownSeen;
        private double _issuedAt, _shownAt;

        private readonly double _dockWidthPx;
        private double _tw = 44, _slow = 1;   // Dock icon width in DIPs; 4.3 while Shift is held (slow motion)

        public Player(IntPtr hwnd, bool minimize, Win32.RECT frame, BitmapSource picture, bool hasDock, System.Windows.Point dock, Action done,
                      bool restore = false, bool activate = false, IntPtr anchor = default, double dockWidthPx = 0)
        {
            _dockWidthPx = dockWidthPx;
            _anchor = anchor;
            _restore = restore; _activate = activate;
            _hwnd = hwnd; _minimize = minimize || restore; _frame = frame; _picture = picture; _hasDock = hasDock; _dock = dock; _done = done;
        }

        public void Start()
        {
            _s = Win32.GetScaleForMonitorRect(_frame);
            var rect = _frame;
            double fw = _frame.Width / _s, fh = _frame.Height / _s;

            // A minimised window goes to its Dock icon, otherwise the bottom centre of the screen.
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
            _tw = (_hasDock && _dockWidthPx > 0 ? _dockWidthPx : 44 * _s) / _s;
            if ((GetAsyncKeyState(0x10 /*VK_SHIFT*/) & 0x8000) != 0) _slow = 1750.0 / 410.0;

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
            Backdrop.EnableClear(handle);                    // see-through, nothing blurred
            Backdrop.SetCorners(handle, false, null);        // no corners, no border
            // Clicks go through: the window answers the hit test as transparent.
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
                    Clip = new RectangleGeometry(new Rect(0, 0, fw, fh), 8, 8),   // Windows 11 corners
                };
                Canvas.SetLeft(_image, _ox);
                Canvas.SetTop(_image, _oy);
                _canvas.Children.Add(_image);
                return;
            }

            // One textured mesh: its edges are straight between rows, so the funnel is smooth.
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
            var material = new DiffuseMaterial(brush);    // with a white ambient light: the picture as it is, alpha included
            var model = new GeometryModel3D(_mesh, material) { BackMaterial = material };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            group.Children.Add(model);
            _viewport = new Viewport3D
            {
                Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false,
                // World x/y are the overlay's DIP coordinates (y up); the camera looks straight at it.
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

            double ms = _minimize ? MinimizeMs * _slow : CloseMs;
            double t = Math.Min(_clock.Elapsed.TotalMilliseconds / ms, 1);
            if (_minimize) Layout(t); else Fade(t);

            if (t >= 1) Finish();
        }

        /// <summary>The genie backwards: the funnel opens out of the Dock icon, then the real window comes back under the full picture.</summary>
        private void OnRestoreFrame()
        {
            double el = _clock.Elapsed.TotalMilliseconds;
            if (!_restoreIssued)
            {
                double t = Math.Min(el / (RestoreMs * _slow), 1);
                Layout(1 - EaseOutCubic(t));   // opens fast, settles gently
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

            // The picture stays until the window is back and has painted, or a second has gone by.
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
            double e = t * t;                       // ease in
            double k = 1 - 0.07 * e;
            var st = (ScaleTransform)_image.RenderTransform;
            st.ScaleX = st.ScaleY = k;
            _image.Opacity = 1 - e;
        }

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;
        private static double Clamp01(double t) => Math.Clamp(t, 0, 1);
        private static double EaseInCubic(double t) { t = Clamp01(t); return t * t * t; }
        private static double EaseOutCubic(double t) { t = Clamp01(t); return 1 - Math.Pow(1 - t, 3); }
        private static double EaseInOutCubic(double t) { t = Clamp01(t); return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; }

        /// <summary>
        /// The genie. p: 0 = the window as it is, 1 = swallowed by the Dock icon. The bottom edge reaches the icon first and the top follows;
        /// each row narrows towards the icon's width along a cosine of its height, ending in a thin neck.
        /// </summary>
        private void Layout(double p)
        {
            double fw = _frame.Width / _s, fh = _frame.Height / _s;
            double x0 = _ox, x1 = _ox + fw, y0 = _oy, y1 = _oy + fh;

            double tBottom = EaseInOutCubic(p / 0.62);
            double tTop = EaseInCubic((p - 0.26) / 0.74);
            double curTop = Lerp(y0, _ty, tTop);
            double curBottom = Lerp(y1, _ty, tBottom);
            double pinch = EaseOutCubic(p / 0.38);
            double span = Math.Max(_ty - y0, 80);

            var pts = new Point3DCollection(2 * (Rows + 1));
            double prevY = double.NegativeInfinity;
            for (int j = 0; j <= Rows; j++)
            {
                double v = (double)j / Rows;                       // 0 = top of the picture, 1 = bottom
                double sy = Lerp(curTop, curBottom, v);
                sy = Math.Max(sy, prevY + 0.01);                   // rows never cross, even if the Dock is above the window's bottom
                prevY = sy;
                double h = Clamp01((sy - y0) / span);              // how far down towards the icon this row is
                double narrow = (0.5 - 0.5 * Math.Cos(Math.PI * h)) * pinch;
                double left = Lerp(x0, _tx - _tw / 2, narrow);
                double right = Lerp(x1, _tx + _tw / 2, narrow);
                pts.Add(new Point3D(left, -sy, 0));
                pts.Add(new Point3D(right, -sy, 0));
            }
            _mesh.Positions = pts;
            _viewport.Opacity = p > 0.88 ? Clamp01((1 - p) / 0.12) : 1;
        }

        private bool _hiddenFirst;

        private void DoAction()
        {
            try
            {
                // Windows' own close/minimise animation would play under ours: switch it off for this window for a moment.
                int on = 1;
                Win32.DwmSetWindowAttribute(_hwnd, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, sizeof(int));
            }
            catch { }
            // A Windows app (Calculator, Settings: ApplicationFrameWindow) hides with a ghost of the window that fades out above everything,
            // ours included. The ghost has the app's own minimise, maximise and close buttons and none of ours, so they showed for a moment.
            // Hiding the window first, with Windows' animation switched off, leaves no ghost; then the close goes to it as usual.
            if (!_minimize && IsAppFrame(_hwnd))
            {
                try { Win32.ShowWindowAsync(_hwnd, Win32.SW_HIDE); _hiddenFirst = true; } catch { }
            }
            Plain(_hwnd, _minimize);
        }

        private static bool IsAppFrame(IntPtr hwnd)
        {
            try
            {
                var cls = new System.Text.StringBuilder(64);
                Win32.GetClassName(hwnd, cls, 64);
                return cls.ToString() == "ApplicationFrameWindow";
            }
            catch { return false; }
        }

        private void Finish()
        {
            CompositionTarget.Rendering -= OnFrame;
            try { _win.Close(); } catch { }
            _done();

            // Give the window time to go (or to refuse, e.g. a "save changes?" box), then restore Windows' transitions.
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
                        // The app did not close (e.g. "save changes?"): it must not stay hidden. A Windows app takes a while to go.
                        if (_hiddenFirst)
                        {
                            var again = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
                            again.Tick += (_, _) =>
                            {
                                again.Stop();
                                try { if (Win32.IsWindow(_hwnd)) Win32.ShowWindowAsync(_hwnd, 8 /*SW_SHOWNA*/); } catch { }
                            };
                            again.Start();
                        }
                    }
                }
                catch { }
            };
            timer.Start();
        }
    }
}
