using PearUI.Core;
using PearUI.Native;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PearUI.StageManager;

/// <summary>
/// Stage Manager: the app you're using stays "on stage"; every other app is tucked away (minimized)
/// and shown as a live thumbnail in a strip on the left. Clicking a thumbnail swaps it onto the stage.
/// Works on the primary display; windows on other displays are left alone.
/// </summary>
public sealed class StageManager
{
    public static StageManager Instance { get; } = new();

    private const int SW_SHOWMINNOACTIVE = 7;
    private readonly List<string> _recent = new();        // app keys, most recent first
    private readonly HashSet<IntPtr> _minimizedByUs = new();
    private readonly Dictionary<IntPtr, Win32.RECT> _lastRects = new();
    private string _stageKey;                              // the app in front
    private HashSet<string> _stageKeys = new();            // every app on stage (several when windows are snapped side by side)
    private StageStripWindow _strip;
    private DispatcherTimer _settle;

    public bool Enabled { get; private set; }
    public event Action StripChanged;

    private static WindowTracker Tracker => WindowTracker.Instance;
    private static Forms.Screen Screen => Forms.Screen.PrimaryScreen;

    public bool IsManagedScreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return false;
        if (!Win32.IsIconic(hwnd)) return Win32.IsOnMonitor(hwnd, Screen);
        if (_lastRects.TryGetValue(hwnd, out var r) && r.Width > 0 && r.Height > 0)
            return Screen.Bounds.Contains((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        if (_minimizedByUs.Contains(hwnd)) return true;
        if (WindowTracker.TryGetLastKnownRect(hwnd, out var lr))
            return Screen.Bounds.Contains((lr.Left + lr.Right) / 2, (lr.Top + lr.Bottom) / 2);
        return true;
    }

    public void Toggle() => SetEnabled(!Enabled);

    public void SetEnabled(bool on, bool animate = true)
    {
        if (on == Enabled) return;
        Enabled = on;
        if (SettingsStore.Current.StageManager != on)
        {
            SettingsStore.Current.StageManager = on;
            SettingsStore.Save(raiseEvent: false);
        }

        if (on)
        {
            Tracker.Refresh();
            _recent.Clear();
            _recent.AddRange(Tracker.Apps.OrderBy(a => a.ZOrder).Select(a => a.Key));
            _stageKey = Tracker.ForegroundApp?.Key ?? _recent.FirstOrDefault();
            _stageKeys = _stageKey == null ? new() : new() { _stageKey };

            var toTuck = new List<IntPtr>();
            foreach (var key in _recent)
            {
                if (key == _stageKey) continue;
                var app = Tracker.Apps.FirstOrDefault(a => a.Key == key);
                if (app == null) continue;
                foreach (var w in app.Windows)
                {
                    if (w.Minimized || Win32.IsIconic(w.Hwnd) || !Win32.IsOnMonitor(w.Hwnd, Screen)) continue;
                    if (!Tracker.IsStageWindow(w.Hwnd)) continue;
                    toTuck.Add(w.Hwnd);
                }
            }

            _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _settle.Tick += (_, _) => { _settle.Stop(); ApplyForeground(); };
            Tracker.ForegroundChanged += OnForeground;
            Tracker.AppsChanged += OnAppsChanged;
            _strip = new StageStripWindow(this);
            if (animate) _strip.SuppressNextEnterAnimation();
            _strip.Show();

            // Distinct ON animation: background windows gather & fold into their left-strip slots in a gentle cascade.
            for (int i = 0; i < toTuck.Count; i++)
            {
                IntPtr hwnd = toTuck[i];
                var fromPx = Win32.GetFrameBounds(hwnd);
                if (fromPx.Width > 0 && fromPx.Height > 0) _lastRects[hwnd] = fromPx;
                WindowTracker.SuppressNextMinimizeAnimation(hwnd);

                if (PearAnimNative.Available && PearAnimNative.CaptureWindow(hwnd))
                {
                    var fast = Shell.WindowMotionOverlay.CaptureThumbnail(hwnd, 360);
                    if (fast != null) _snapshots[hwnd] = fast;
                }
                else
                {
                    TakeSnapshot(hwnd);
                }

                Win32.ShowWindowAsync(hwnd, SW_SHOWMINNOACTIVE);
                _minimizedByUs.Add(hwnd);

                if (animate && fromPx.Width > 0 && PearAnimNative.HasCache(hwnd))
                    FlyIntoStrip(hwnd, fromPx, i, toTuck.Count, durationMs: 390, delayMs: Math.Min(i, 5) * 35, zPeak: -0.06f, zOrder: toTuck.Count - i);
            }
        }
        else
        {
            Tracker.ForegroundChanged -= OnForeground;
            Tracker.AppsChanged -= OnAppsChanged;
            _settle?.Stop();
            _settle = null;

            var toRestore = _minimizedByUs.Where(h => Win32.IsWindow(h) && Win32.IsIconic(h)).ToList();
            _minimizedByUs.Clear();

            var fromRects = new Dictionary<IntPtr, Win32.RECT>();
            for (int i = 0; i < toRestore.Count; i++)
            {
                IntPtr h = toRestore[i];
                fromRects[h] = _strip != null
                    ? _strip.GetCardScreenRect(h, i, toRestore.Count)
                    : StageStripWindow.ComputeSlotScreenRect(i, toRestore.Count);
            }

            _strip?.Close();
            _strip = null;

            if (!animate || !PearAnimNative.Available)
            {
                foreach (var h in toRestore)
                    Win32.ShowWindowAsync(h, Win32.SW_SHOWNOACTIVATE);
            }
            else
            {
                // Distinct OFF animation: tucked cards unfold & fan back out to their desktop positions behind foreground.
                for (int i = 0; i < toRestore.Count; i++)
                {
                    IntPtr h = toRestore[i];
                    if (ResolveLastRect(h, out var toPx) && PearAnimNative.HasCache(h))
                    {
                        var fromPx = fromRects[h];
                        IntPtr targetHwnd = h;
                        Shell.WindowMotionOverlay.PlayStageCard(targetHwnd, fromPx, toPx,
                            fromTiltDeg: 26f, toTiltDeg: 0f, zPeak: 0.045f, zOrder: i + 1,
                            durationMs: 350, fadeOnReveal: true, easingKind: 0, delayMs: Math.Min(i, 5) * 28,
                            onReveal: () =>
                            {
                                if (Win32.IsWindow(targetHwnd) && Win32.IsIconic(targetHwnd))
                                    Win32.ShowWindowAsync(targetHwnd, Win32.SW_SHOWNOACTIVATE);
                            });
                    }
                    else
                    {
                        Win32.ShowWindowAsync(h, Win32.SW_SHOWNOACTIVATE);
                    }
                }
            }
        }
        StripChanged?.Invoke();
    }

    /// <summary>Recent apps shown in the strip (not the one on stage).</summary>
    public IReadOnlyList<RunningApp> StripApps
    {
        get
        {
            var apps = Tracker.Apps;
            return _recent.Where(k => k != _stageKey)
                .Select(k => apps.FirstOrDefault(a => a.Key == k))
                .Where(a => a != null && a.Windows.Any(w => w.Minimized || Win32.IsOnMonitor(w.Hwnd, Screen)))
                .Take(6).ToList();
        }
    }

    /// <summary>
    /// One card per window: every window of the apps off stage, plus the tucked-away windows of the app on stage,
    /// so several windows of the same app can each be picked directly.
    /// </summary>
    public IReadOnlyList<(RunningApp App, AppWindow Window)> StripWindows
    {
        get
        {
            var apps = Tracker.Apps;
            var list = new List<(RunningApp, AppWindow)>();
            foreach (var key in _recent)
            {
                var app = apps.FirstOrDefault(a => a.Key == key);
                if (app == null) continue;
                foreach (var w in app.Windows)
                {
                    bool offStage = !_stageKeys.Contains(key);
                    if (!Tracker.IsStageWindow(w.Hwnd)) continue; // dialogs and popups are not cards
                    if ((offStage && (w.Minimized || Win32.IsOnMonitor(w.Hwnd, Screen))) || (!offStage && w.Minimized && Win32.IsIconic(w.Hwnd)))
                        list.Add((app, w));
                }
            }
            return list;
        }
    }

    private bool ResolveLastRect(IntPtr hwnd, out Win32.RECT rect)
    {
        if (_lastRects.TryGetValue(hwnd, out rect) && rect.Width > 0 && rect.Height > 0) return true;
        if (WindowTracker.TryGetLastKnownRect(hwnd, out rect)) return true;
        if (PearAnimNative.TryGetCachedRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0) return true;
        rect = default;
        return false;
    }

    private void FlyIntoStrip(IntPtr hwnd, Win32.RECT fromPx, int slotIndex, int totalSlots,
        int durationMs = 340, int delayMs = 0, float zPeak = -0.09f, int zOrder = 0)
    {
        if (_strip == null) return;
        var toPx = StageStripWindow.ComputeSlotScreenRect(slotIndex, totalSlots);
        _strip.BeginGpuLanding(hwnd);
        Shell.WindowMotionOverlay.PlayStageCard(hwnd, fromPx, toPx,
            fromTiltDeg: 0f, toTiltDeg: 26f, zPeak: zPeak, zOrder: zOrder,
            durationMs: durationMs, fadeOnReveal: false, easingKind: 0, delayMs: delayMs,
            onComplete: () => _strip?.FinishGpuLanding(hwnd));
    }

    private void DropStageKeyIfEmpty(IntPtr minimizedHwnd)
    {
        foreach (var app in Tracker.Apps)
        {
            if (!app.Windows.Any(w => w.Hwnd == minimizedHwnd)) continue;
            bool anyRemaining = app.Windows.Any(w => w.Hwnd != minimizedHwnd && !w.Minimized && !Win32.IsIconic(w.Hwnd) && Win32.IsOnMonitor(w.Hwnd, Screen));
            if (!anyRemaining) _stageKeys.Remove(app.Key);
            if (_stageKey == app.Key && !anyRemaining) _stageKey = _stageKeys.FirstOrDefault();
            break;
        }
    }

    private void LiftOntoStage(RunningApp app, AppWindow window, bool replaceStage)
    {
        if (window == null || !Win32.IsWindow(window.Hwnd)) return;

        if (replaceStage)
        {
            var outgoing = Tracker.Apps.Where(a => _stageKeys.Contains(a.Key)).ToList();
            _stageKeys = new HashSet<string> { app.Key };
            foreach (var outApp in outgoing) TuckAway(outApp, new HashSet<IntPtr> { window.Hwnd });
        }
        else
        {
            _stageKeys.Add(app.Key);
        }

        _recent.Remove(app.Key);
        _recent.Insert(0, app.Key);
        _stageKey = app.Key;

        if (_strip != null && ResolveLastRect(window.Hwnd, out var toPx) && PearAnimNative.HasCache(window.Hwnd))
        {
            var fromPx = _strip.GetCardScreenRect(window.Hwnd);
            Shell.WindowMotionOverlay.PlayStageCard(window.Hwnd, fromPx, toPx,
                fromTiltDeg: 26f, toTiltDeg: 0f, zPeak: 0.07f, zOrder: 1,
                durationMs: replaceStage ? 320 : 310, fadeOnReveal: true,
                onReveal: () =>
                {
                    if (!Win32.IsWindow(window.Hwnd)) return;
                    if (Win32.IsIconic(window.Hwnd)) Win32.ShowWindow(window.Hwnd, Win32.SW_RESTORE);
                    _minimizedByUs.Remove(window.Hwnd);
                    Win32.ActivateWindow(window.Hwnd);
                });
            StripChanged?.Invoke();
            return;
        }

        if (Win32.IsIconic(window.Hwnd)) Win32.ShowWindow(window.Hwnd, Win32.SW_RESTORE);
        _minimizedByUs.Remove(window.Hwnd);
        Win32.ActivateWindow(window.Hwnd);
        StripChanged?.Invoke();
    }

    /// <summary>Puts one window from the strip onto the stage (its app's other windows stay in the strip).</summary>
    public void Bring(RunningApp app, AppWindow window) => LiftOntoStage(app, window, replaceStage: true);

    /// <summary>Adds a window from the strip onto the current stage alongside already-open apps (macOS drag-to-stage / Shift+Click).</summary>
    public void AddToStage(RunningApp app, AppWindow window) => LiftOntoStage(app, window, replaceStage: false);

    public bool TryGetPreferredSize(IntPtr hwnd, out int w, out int h)
    {
        if (ResolveLastRect(hwnd, out var r))
        {
            w = r.Width;
            h = r.Height;
            return true;
        }
        w = 1100;
        h = 720;
        return false;
    }

    /// <summary>
    /// Drops a dragged strip card freely onto any monitor (primary stage group or a secondary display).
    /// </summary>
    public void AddToStageFromDrag(RunningApp app, AppWindow window, Win32.RECT dropCardRect, float dropTiltDeg, Win32.POINT dropPtPx)
    {
        if (window == null || !Win32.IsWindow(window.Hwnd)) return;

        var dropScreen = Forms.Screen.FromPoint(new System.Drawing.Point(dropPtPx.X, dropPtPx.Y));
        var wa = dropScreen.WorkingArea;
        TryGetPreferredSize(window.Hwnd, out int prefW, out int prefH);
        int w = Math.Clamp(prefW, 320, wa.Width);
        int h = Math.Clamp(prefH, 240, wa.Height);

        bool onPrimary = string.Equals(dropScreen.DeviceName, Screen.DeviceName, StringComparison.OrdinalIgnoreCase);
        int minLeft = wa.Left;
        if (onPrimary && wa.Width > w + 180)
            minLeft = Math.Max(wa.Left, dropScreen.Bounds.Left + (int)Math.Round(160 * Win32.GetScaleForScreen(dropScreen)));

        int left = Math.Clamp(dropPtPx.X - w / 2, minLeft, Math.Max(minLeft, wa.Right - w));
        int top = Math.Clamp(dropPtPx.Y - h / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
        var targetRect = new Win32.RECT(left, top, left + w, top + h);

        if (onPrimary)
        {
            _stageKeys.Add(app.Key);
            _recent.Remove(app.Key);
            _recent.Insert(0, app.Key);
            _stageKey = app.Key;
        }
        else
        {
            DropStageKeyIfEmpty(window.Hwnd);
        }

        _lastRects[window.Hwnd] = targetRect;

        void RevealAtTarget()
        {
            if (!Win32.IsWindow(window.Hwnd)) return;
            if (Win32.IsIconic(window.Hwnd) || !onPrimary)
                Win32.ShowWindow(window.Hwnd, 1 /*SW_SHOWNORMAL*/);
            Win32.SetWindowPos(window.Hwnd, IntPtr.Zero, targetRect.Left, targetRect.Top, targetRect.Width, targetRect.Height,
                0x0004 /*SWP_NOZORDER*/ | Win32.SWP_NOACTIVATE);
            _minimizedByUs.Remove(window.Hwnd);
            Win32.ActivateWindow(window.Hwnd);
        }

        if (PearAnimNative.HasCache(window.Hwnd) && dropCardRect.Width > 0 && dropCardRect.Height > 0)
        {
            Shell.WindowMotionOverlay.PlayStageCard(window.Hwnd, dropCardRect, targetRect,
                fromTiltDeg: dropTiltDeg, toTiltDeg: 0f, zPeak: 0.05f, zOrder: 2,
                durationMs: 260, fadeOnReveal: true, onReveal: RevealAtTarget);
        }
        else
        {
            RevealAtTarget();
        }

        StripChanged?.Invoke();
    }

    public void CancelStripDrag(IntPtr hwnd, Win32.RECT fromDragRect, float fromTiltDeg, int slotIndex, int totalSlots)
    {
        if (hwnd == IntPtr.Zero || _strip == null || !PearAnimNative.HasCache(hwnd) || fromDragRect.Width <= 0)
        {
            _strip?.FinishGpuLanding(hwnd);
            return;
        }
        var toPx = StageStripWindow.ComputeSlotScreenRect(slotIndex, totalSlots);
        _strip.BeginGpuLanding(hwnd);
        Shell.WindowMotionOverlay.PlayStageCard(hwnd, fromDragRect, toPx,
            fromTiltDeg: fromTiltDeg, toTiltDeg: 26f, zPeak: -0.04f, zOrder: 2,
            durationMs: 220, fadeOnReveal: false, easingKind: 0,
            onComplete: () => _strip?.FinishGpuLanding(hwnd));
    }

    /// <summary>Minimizes a window while Stage Manager is ON: glides 3D into the left strip instead of Genie to Dock.</summary>
    public void MinimizeToStrip(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || Win32.IsIconic(hwnd)) return;
        WindowTracker.SuppressNextMinimizeAnimation(hwnd);
        var fromPx = Win32.GetFrameBounds(hwnd);
        if (fromPx.Width > 0 && fromPx.Height > 0) _lastRects[hwnd] = fromPx;

        if (PearAnimNative.Available && PearAnimNative.CaptureWindow(hwnd))
        {
            var fast = Shell.WindowMotionOverlay.CaptureThumbnail(hwnd, 360);
            if (fast != null) _snapshots[hwnd] = fast;
        }

        DropStageKeyIfEmpty(hwnd);
        if (fromPx.Width > 0 && _strip != null && PearAnimNative.HasCache(hwnd))
        {
            Win32.ShowWindowAsync(hwnd, Win32.SW_MINIMIZE);
            FlyIntoStrip(hwnd, fromPx, 0, Math.Max(1, StripWindows.Count + 1));
        }
        else
        {
            Win32.ShowWindowAsync(hwnd, Win32.SW_MINIMIZE);
        }
    }

    /// <summary>Handles an external minimize (yellow Mac button / Win+Down) while Stage Manager is ON.</summary>
    public void OnExternalMinimize(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !PearAnimNative.HasCache(hwnd)) return;
        if (!ResolveLastRect(hwnd, out var fromPx)) return;
        _lastRects[hwnd] = fromPx;

        if (!_snapshots.ContainsKey(hwnd))
        {
            var fast = Shell.WindowMotionOverlay.CaptureThumbnail(hwnd, 360);
            if (fast != null) _snapshots[hwnd] = fast;
        }

        DropStageKeyIfEmpty(hwnd);
        FlyIntoStrip(hwnd, fromPx, 0, Math.Max(1, StripWindows.Count + 1));
    }

    // ---------- snapshots: DWM has no live image of a minimized window, so keep the last frame ----------
    private readonly Dictionary<IntPtr, System.Windows.Media.ImageSource> _snapshots = new();

    public System.Windows.Media.ImageSource Snapshot(IntPtr hwnd) => _snapshots.TryGetValue(hwnd, out var s) ? s : null;

    public void SetSnapshot(IntPtr hwnd, System.Windows.Media.ImageSource picture) => _snapshots[hwnd] = picture;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    public void TakeSnapshot(IntPtr hwnd)
    {
        try
        {
            if (PearAnimNative.Available)
            {
                if (PearAnimNative.CaptureWindow(hwnd))
                {
                    var fast = Shell.WindowMotionOverlay.CaptureThumbnail(hwnd, 360);
                    if (fast != null) { _snapshots[hwnd] = fast; return; }
                }
            }
            var r = Win32.GetFrameBounds(hwnd);
            Win32.GetWindowRect(hwnd, out var full);
            if (full.Width <= 0 || full.Height <= 0) return;
            using var bmp = new System.Drawing.Bitmap(full.Width, full.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(hwnd, hdc, 2 /*PW_RENDERFULLCONTENT: works for GPU-rendered apps*/); }
                finally { g.ReleaseHdc(hdc); }
            }
            // Crop the invisible resize borders, then downscale to thumbnail size.
            var crop = new System.Drawing.Rectangle(r.Left - full.Left, r.Top - full.Top, r.Width, r.Height);
            crop.Intersect(new System.Drawing.Rectangle(0, 0, full.Width, full.Height));
            if (crop.Width <= 0 || crop.Height <= 0) return;
            double k = Math.Min(1.0, 360.0 / crop.Width);
            int tw = Math.Max(1, (int)(crop.Width * k)), th = Math.Max(1, (int)(crop.Height * k));
            using var small = new System.Drawing.Bitmap(tw, th);
            using (var g = System.Drawing.Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, new System.Drawing.Rectangle(0, 0, tw, th), crop, System.Drawing.GraphicsUnit.Pixel);
            }
            // A blank picture (some windows only give black or white when they are minimized) is worse than none: the strip then shows the window itself.
            double sum = 0, sum2 = 0; int count = 0;
            for (int y = 0; y < th; y += Math.Max(1, th / 12))
                for (int x = 0; x < tw; x += Math.Max(1, tw / 12))
                {
                    var c = small.GetPixel(x, y);
                    double l = 0.3 * c.R + 0.59 * c.G + 0.11 * c.B;
                    sum += l; sum2 += l * l; count++;
                }
            double mean = count > 0 ? sum / count : 0, sd = count > 0 ? Math.Sqrt(Math.Max(0, sum2 / count - mean * mean)) : 0;
            if (sd < 2.5) return;   // keep any earlier good picture
            IntPtr hb = small.GetHbitmap();
            try
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                _snapshots[hwnd] = src;
            }
            finally { Win32.DeleteObject(hb); }
        }
        catch { /* a missing snapshot only means the app icon is shown instead */ }
    }

    private void TuckAway(RunningApp app, HashSet<IntPtr> except = null)
    {
        foreach (var w in app.Windows)
        {
            if (except != null && except.Contains(w.Hwnd)) continue;
            if (w.Minimized || Win32.IsIconic(w.Hwnd) || !Win32.IsOnMonitor(w.Hwnd, Screen)) continue;
            var fromPx = Win32.GetFrameBounds(w.Hwnd);
            if (fromPx.Width > 0 && fromPx.Height > 0) _lastRects[w.Hwnd] = fromPx;
            var hwnd = w.Hwnd;
            WindowTracker.SuppressNextMinimizeAnimation(hwnd);
            if (PearAnimNative.Available && PearAnimNative.CaptureWindow(hwnd))
            {
                var fast = Shell.WindowMotionOverlay.CaptureThumbnail(hwnd, 360);
                if (fast != null) _snapshots[hwnd] = fast;
            }
            else
            {
                TakeSnapshot(hwnd);
            }

            if (fromPx.Width > 0 && _strip != null && PearAnimNative.HasCache(hwnd))
            {
                Win32.ShowWindowAsync(hwnd, SW_SHOWMINNOACTIVE);
                _minimizedByUs.Add(hwnd);
                FlyIntoStrip(hwnd, fromPx, 0, Math.Max(1, StripWindows.Count + 1));
            }
            else
            {
                // SHOWMINNOACTIVE: minimizing must not hand focus to yet another app.
                Win32.ShowWindowAsync(hwnd, SW_SHOWMINNOACTIVE);
                _minimizedByUs.Add(hwnd);
            }
        }
    }

    /// <summary>
    /// The foreground flickers while windows open, dialogs pop up and menus appear. Wait a moment, then look at
    /// what is in front: this keeps transient windows from kicking the app off the stage.
    /// </summary>
    private void OnForeground()
    {
        if (_settle == null) return;
        _settle.Stop();
        _settle.Start();
    }

    private void ApplyForeground()
    {
        var app = Tracker.ForegroundApp;
        var fg = Tracker.ForegroundWindow;
        if (app == null || fg == IntPtr.Zero || !Win32.IsOnMonitor(fg, Screen)) return;

        // Popups, menus, tooltips, notifications, splash screens and tiny tool windows are not apps: never swap the stage for them.
        if (!Tracker.IsStageWindow(fg)) { StripChanged?.Invoke(); return; }

        // Switching focus among apps already grouped on stage keeps the whole group open together.
        if (_stageKeys.Contains(app.Key))
        {
            _recent.Remove(app.Key);
            _recent.Insert(0, app.Key);
            _stageKey = app.Key;
            StripChanged?.Invoke();
            return;
        }

        // A dialog or popup that belongs to a window of an app on stage is part of that app: leave the stage alone.
        IntPtr owner = Win32.GetAncestor(fg, Win32.GA_ROOTOWNER);
        if (owner != IntPtr.Zero && owner != fg &&
            Tracker.Apps.Any(a => _stageKeys.Contains(a.Key) && a.Windows.Any(w => w.Hwnd == owner)))
            return;

        _recent.Remove(app.Key);
        _recent.Insert(0, app.Key);

        // Windows that are snapped side by side (Snap Assist, Win+arrows, snap layouts) belong on stage together:
        // keep the other snapped windows that do not overlap the one you just picked.
        var keep = new HashSet<IntPtr>();
        var newKeys = new HashSet<string> { app.Key };
        if (IsSnapped(fg))
        {
            foreach (var a in Tracker.Apps.Where(a => _stageKeys.Contains(a.Key)))
                foreach (var w in a.Windows)
                    if (w.Hwnd != fg && !Win32.IsIconic(w.Hwnd) && Win32.IsOnMonitor(w.Hwnd, Screen)
                        && IsSnapped(w.Hwnd) && !Overlaps(w.Hwnd, fg))
                    {
                        keep.Add(w.Hwnd);
                        newKeys.Add(a.Key);
                    }
        }

        foreach (var a in Tracker.Apps.Where(a => _stageKeys.Contains(a.Key) && !newKeys.Contains(a.Key))) TuckAway(a);
        foreach (var a in Tracker.Apps.Where(a => newKeys.Contains(a.Key) && a.Key != app.Key)) TuckAway(a, keep);
        _stageKeys = newKeys;
        _stageKey = app.Key;
        StripChanged?.Invoke();
    }

    /// <summary>A window tiled to a half, third or quarter of the work area (not maximized).</summary>
    private static bool IsSnapped(IntPtr hwnd)
    {
        if (Win32.IsZoomed(hwnd) || Win32.IsIconic(hwnd)) return false;
        var f = Win32.GetFrameBounds(hwnd);
        var wa = Forms.Screen.FromHandle(hwnd).WorkingArea;
        const int tol = 28;
        bool left = Math.Abs(f.Left - wa.Left) <= tol, right = Math.Abs(f.Right - wa.Right) <= tol;
        bool top = Math.Abs(f.Top - wa.Top) <= tol, bottom = Math.Abs(f.Bottom - wa.Bottom) <= tol;
        bool fullW = f.Width >= wa.Width - tol, fullH = f.Height >= wa.Height - tol;
        bool narrow = f.Width <= wa.Width * 0.58 && f.Width >= wa.Width * 0.2;
        bool low = f.Height <= wa.Height * 0.58 && f.Height >= wa.Height * 0.2;
        return ((left || right) && narrow && (fullH || (low && (top || bottom))))
            || ((top || bottom) && low && fullW);
    }

    private static bool Overlaps(IntPtr a, IntPtr b)
    {
        var r1 = Win32.GetFrameBounds(a);
        var r2 = Win32.GetFrameBounds(b);
        long w = Math.Min(r1.Right, r2.Right) - Math.Max(r1.Left, r2.Left);
        long h = Math.Min(r1.Bottom, r2.Bottom) - Math.Max(r1.Top, r2.Top);
        if (w <= 0 || h <= 0) return false;
        long smaller = Math.Min((long)r1.Width * r1.Height, (long)r2.Width * r2.Height);
        return smaller > 0 && w * h > smaller * 0.08; // a few pixels of shared border do not count
    }

    private void OnAppsChanged()
    {
        var keys = Tracker.Apps.Select(a => a.Key).ToHashSet();
        _recent.RemoveAll(k => !keys.Contains(k));
        _stageKeys.RemoveWhere(k => !keys.Contains(k));
        foreach (var k in keys) if (!_recent.Contains(k)) _recent.Add(k);
        _minimizedByUs.RemoveWhere(h => !Win32.IsWindow(h));
        foreach (var dead in _snapshots.Keys.Where(h => !Win32.IsWindow(h)).ToList()) _snapshots.Remove(dead);
        foreach (var dead in _lastRects.Keys.Where(h => !Win32.IsWindow(h)).ToList()) _lastRects.Remove(dead);
        StripChanged?.Invoke();
    }
}
