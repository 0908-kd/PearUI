using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using PearUI.Core;

namespace PearUI.Native;

internal static class PearAnimNative
{
    private const string DllName = "PearAnim.dll";
    public const uint EventReveal = 1;
    public const uint EventComplete = 2;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void AnimCallbackDelegate(ulong callbackId, uint eventKind);

    private static readonly AnimCallbackDelegate CallbackDelegate = OnNativeEvent;
    private static readonly ConcurrentDictionary<ulong, (Action OnReveal, Action OnComplete)> Callbacks = new();
    private static long _nextId;
    private static int _initialized;

    public static bool Available { get; private set; }

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_init();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void pear_anim_shutdown();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void pear_anim_set_callback(AnimCallbackDelegate cb);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_capture_window(IntPtr hwnd);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_has_cache(IntPtr hwnd);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_get_cached_rect(IntPtr hwnd, out Win32.RECT outRect);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_get_thumbnail(IntPtr hwnd, int maxWidth, byte[] outBuf, int bufLen, out int outW, out int outH);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_play_genie(
        IntPtr hwnd,
        int fromL, int fromT, int fromR, int fromB,
        int targetX, int targetY, int targetW,
        int durationMs, int reverse, ulong callbackId);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_play_stage_card(
        IntPtr hwnd,
        int fromL, int fromT, int fromR, int fromB,
        int toL, int toT, int toR, int toB,
        float fromTiltDeg, float toTiltDeg, float zPeak,
        int zOrder, int durationMs, int easingKind, int fadeOnReveal, int delayMs, ulong callbackId);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int pear_anim_drag_begin(IntPtr hwnd, int x, int y, int w, int h, float tiltDeg);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void pear_anim_drag_update(int x, int y, int w, int h, float tiltDeg, float opacity);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void pear_anim_drag_end();

    public static bool Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 1) return Available;
        try
        {
            pear_anim_set_callback(CallbackDelegate);
            Available = pear_anim_init() != 0;
        }
        catch
        {
            Available = false;
        }
        return Available;
    }

    public static void Shutdown()
    {
        if (!Available) return;
        try
        {
            pear_anim_set_callback(null);
            pear_anim_shutdown();
        }
        catch { }
        Available = false;
        Callbacks.Clear();
    }

    public static bool CaptureWindow(IntPtr hwnd)
    {
        if (!Available || hwnd == IntPtr.Zero) return false;
        try { return pear_anim_capture_window(hwnd) != 0; }
        catch { return false; }
    }

    public static bool HasCache(IntPtr hwnd)
    {
        if (!Available || hwnd == IntPtr.Zero) return false;
        try { return pear_anim_has_cache(hwnd) != 0; }
        catch { return false; }
    }

    public static bool TryGetCachedRect(IntPtr hwnd, out Win32.RECT rect)
    {
        rect = default;
        if (!Available || hwnd == IntPtr.Zero) return false;
        try { return pear_anim_get_cached_rect(hwnd, out rect) != 0; }
        catch { return false; }
    }

    public static bool TryGetThumbnail(IntPtr hwnd, int maxWidth, out byte[] bgra, out int width, out int height)
    {
        bgra = null;
        width = 0;
        height = 0;
        if (!Available || hwnd == IntPtr.Zero || maxWidth <= 0) return false;
        try
        {
            // Max possible thumbnail buffer (maxWidth x maxWidth * 4) is small (~500 KB for 360px)
            int maxH = Math.Max(maxWidth, 640);
            var buf = new byte[maxWidth * maxH * 4];
            if (pear_anim_get_thumbnail(hwnd, maxWidth, buf, buf.Length, out width, out height) == 0)
                return false;
            int needed = width * height * 4;
            if (needed <= 0 || needed > buf.Length) return false;
            if (needed < buf.Length)
            {
                bgra = new byte[needed];
                Buffer.BlockCopy(buf, 0, bgra, 0, needed);
            }
            else
            {
                bgra = buf;
            }
            return true;
        }
        catch { return false; }
    }

    public static bool PlayGenie(
        IntPtr hwnd, Win32.RECT from, int targetX, int targetY, int targetW,
        int durationMs, bool reverse, Action onReveal = null, Action onComplete = null)
    {
        if (!Available || hwnd == IntPtr.Zero) return false;
        ulong id = RegisterCallbacks(onReveal, onComplete);
        try
        {
            int ok = pear_anim_play_genie(hwnd, from.Left, from.Top, from.Right, from.Bottom,
                targetX, targetY, targetW, durationMs, reverse ? 1 : 0, id);
            if (ok != 0) return true;
        }
        catch { }
        if (id != 0) Callbacks.TryRemove(id, out _);
        return false;
    }

    public static bool PlayStageCard(
        IntPtr hwnd, Win32.RECT from, Win32.RECT to,
        float fromTiltDeg, float toTiltDeg, float zPeak,
        int zOrder, int durationMs, int easingKind, bool fadeOnReveal,
        int delayMs = 0, Action onReveal = null, Action onComplete = null)
    {
        if (!Available || hwnd == IntPtr.Zero) return false;
        ulong id = RegisterCallbacks(onReveal, onComplete);
        try
        {
            int ok = pear_anim_play_stage_card(
                hwnd,
                from.Left, from.Top, from.Right, from.Bottom,
                to.Left, to.Top, to.Right, to.Bottom,
                fromTiltDeg, toTiltDeg, zPeak,
                zOrder, durationMs, easingKind, fadeOnReveal ? 1 : 0, delayMs, id);
            if (ok != 0) return true;
        }
        catch { }
        if (id != 0) Callbacks.TryRemove(id, out _);
        return false;
    }

    public static bool DragBegin(IntPtr hwnd, Win32.RECT rect, float tiltDeg)
    {
        if (!Available || hwnd == IntPtr.Zero) return false;
        try { return pear_anim_drag_begin(hwnd, rect.Left, rect.Top, rect.Width, rect.Height, tiltDeg) != 0; }
        catch { return false; }
    }

    public static void DragUpdate(Win32.RECT rect, float tiltDeg, float opacity = 1f)
    {
        if (!Available) return;
        try { pear_anim_drag_update(rect.Left, rect.Top, rect.Width, rect.Height, tiltDeg, opacity); }
        catch { }
    }

    public static void DragEnd()
    {
        if (!Available) return;
        try { pear_anim_drag_end(); }
        catch { }
    }

    private static ulong RegisterCallbacks(Action onReveal, Action onComplete)
    {
        if (onReveal == null && onComplete == null) return 0;
        ulong id = (ulong)Interlocked.Increment(ref _nextId);
        Callbacks[id] = (onReveal, onComplete);
        return id;
    }

    private static void OnNativeEvent(ulong callbackId, uint eventKind)
    {
        if (callbackId == 0) return;
        if (!Callbacks.TryGetValue(callbackId, out var pair)) return;

        if (eventKind == EventComplete)
            Callbacks.TryRemove(callbackId, out _);

        Action action = eventKind == EventReveal ? pair.OnReveal : pair.OnComplete;
        if (action == null) return;

        var app = Application.Current;
        if (app != null)
            app.Dispatcher.BeginInvoke(action);
        else
            action();
    }
}
