using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>
/// Zero-lag macOS animation facade backed by native Rust GPU engine (<c>PearAnim.dll</c>).
/// </summary>
internal static class WindowMotionOverlay
{
    private static readonly object CaptureLock = new();
    private static IntPtr _pendingCaptureHwnd;
    private static bool _captureWorkerRunning;

    public static bool Initialize() => PearAnimNative.Initialize();
    public static void Shutdown() => PearAnimNative.Shutdown();

    private static bool IsShiftDown() =>
        (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    /// <summary>
    /// Coalesced off-thread window capture so proactive caching never stalls the WPF UI thread.
    /// </summary>
    public static void CacheWindowAsync(IntPtr hwnd)
    {
        if (!PearAnimNative.Available || hwnd == IntPtr.Zero) return;
        lock (CaptureLock)
        {
            _pendingCaptureHwnd = hwnd;
            if (_captureWorkerRunning) return;
            _captureWorkerRunning = true;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            while (true)
            {
                IntPtr next;
                lock (CaptureLock)
                {
                    next = _pendingCaptureHwnd;
                    _pendingCaptureHwnd = IntPtr.Zero;
                    if (next == IntPtr.Zero)
                    {
                        _captureWorkerRunning = false;
                        return;
                    }
                }
                PearAnimNative.CaptureWindow(next);
            }
        });
    }

    public static ImageSource CaptureThumbnail(IntPtr hwnd, int maxWidth = 360)
    {
        if (!PearAnimNative.Available || hwnd == IntPtr.Zero) return null;
        if (!PearAnimNative.HasCache(hwnd)) PearAnimNative.CaptureWindow(hwnd);
        if (!PearAnimNative.TryGetThumbnail(hwnd, maxWidth, out var bgra, out int w, out int h)) return null;
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bgra, w * 4);
        bmp.Freeze();
        return bmp;
    }

    public static void PlayGenieMinimize(
        IntPtr hwnd, Win32.RECT fromPx, System.Drawing.Point targetPx, int targetWidthPx = 44,
        Action onStart = null, Action onComplete = null)
    {
        if (!PearAnimNative.Available || fromPx.Width <= 0 || fromPx.Height <= 0)
        {
            onStart?.Invoke();
            onComplete?.Invoke();
            return;
        }

        if (!PearAnimNative.CaptureWindow(hwnd) && !PearAnimNative.HasCache(hwnd))
        {
            onStart?.Invoke();
            onComplete?.Invoke();
            return;
        }

        int dur = IsShiftDown() ? 1750 : 410;
        onStart?.Invoke();
        if (!PearAnimNative.PlayGenie(hwnd, fromPx, targetPx.X, targetPx.Y, targetWidthPx, durationMs: dur, reverse: false, onComplete: onComplete))
            onComplete?.Invoke();
    }

    public static void PlayGenieFromCache(
        IntPtr hwnd, System.Drawing.Point targetPx, int targetWidthPx = 44, Action onComplete = null)
    {
        if (!PearAnimNative.Available || !PearAnimNative.HasCache(hwnd))
        {
            onComplete?.Invoke();
            return;
        }
        if (!PearAnimNative.TryGetCachedRect(hwnd, out var fromPx) || fromPx.Width <= 0 || fromPx.Height <= 0)
        {
            onComplete?.Invoke();
            return;
        }
        int dur = IsShiftDown() ? 1750 : 410;
        if (!PearAnimNative.PlayGenie(hwnd, fromPx, targetPx.X, targetPx.Y, targetWidthPx, durationMs: dur, reverse: false, onComplete: onComplete))
            onComplete?.Invoke();
    }

    public static void PlayGenieRestore(
        IntPtr hwnd, System.Drawing.Point fromDockPx, Win32.RECT toPx, int targetWidthPx = 44,
        Action onReveal = null, Action onComplete = null)
    {
        if (!PearAnimNative.Available || !PearAnimNative.HasCache(hwnd) || toPx.Width <= 0 || toPx.Height <= 0)
        {
            onReveal?.Invoke();
            onComplete?.Invoke();
            return;
        }

        int dur = IsShiftDown() ? 1750 : 370;
        if (!PearAnimNative.PlayGenie(hwnd, toPx, fromDockPx.X, fromDockPx.Y, targetWidthPx, durationMs: dur, reverse: true,
            onReveal: onReveal, onComplete: onComplete))
        {
            onReveal?.Invoke();
            onComplete?.Invoke();
        }
    }

    public static void PlayStageCard(
        IntPtr hwnd, Win32.RECT fromPx, Win32.RECT toPx,
        float fromTiltDeg, float toTiltDeg, float zPeak,
        int zOrder, int durationMs, bool fadeOnReveal,
        int easingKind = 0, int delayMs = 0,
        Action onReveal = null, Action onComplete = null)
    {
        if (!PearAnimNative.Available || fromPx.Width <= 0 || fromPx.Height <= 0 || toPx.Width <= 0 || toPx.Height <= 0)
        {
            onReveal?.Invoke();
            onComplete?.Invoke();
            return;
        }

        if (!PearAnimNative.HasCache(hwnd)) PearAnimNative.CaptureWindow(hwnd);
        if (!PearAnimNative.PlayStageCard(hwnd, fromPx, toPx, fromTiltDeg, toTiltDeg, zPeak, zOrder, durationMs,
            easingKind: easingKind, fadeOnReveal: fadeOnReveal, delayMs: delayMs, onReveal: onReveal, onComplete: onComplete))
        {
            onReveal?.Invoke();
            onComplete?.Invoke();
        }
    }

    public static bool DragBegin(IntPtr hwnd, Win32.RECT rect, float tiltDeg) =>
        PearAnimNative.DragBegin(hwnd, rect, tiltDeg);

    public static void DragUpdate(Win32.RECT rect, float tiltDeg, float opacity = 1f) =>
        PearAnimNative.DragUpdate(rect, tiltDeg, opacity);

    public static void DragEnd() =>
        PearAnimNative.DragEnd();
}
