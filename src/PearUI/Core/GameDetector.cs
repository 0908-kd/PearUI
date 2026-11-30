using System.IO;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>
/// "Is this a game?" Used wherever PearUI would otherwise move, resize, minimise or draw over another program's window: a game must be
/// left completely alone, because anything that changes its window or puts another window over it can knock it out of full screen.
/// </summary>
public static class GameDetector
{
    private static readonly string[] GameFolders =
    {
        @"\steamapps\", @"\epic games\", @"\xboxgames\", @"\gog galaxy\games\", @"\gog games\", @"\riot games\",
        @"\ubisoft game launcher\games\", @"\ea games\", @"\origin games\", @"\battle.net\games\",
    };

    private static readonly string[] GameFiles =
    {
        "UnityPlayer.dll", "GameAssembly.dll", "steam_api64.dll", "steam_api.dll", "EOSSDK-Win64-Shipping.dll",
        "EasyAntiCheat", "BattlEye", "BEService.exe", "EasyAntiCheat_Launcher.exe", "Galaxy64.dll",
    };

    private static readonly Dictionary<uint, bool> ByProcess = new();

    /// <summary>Raised (UI thread) just before PearUI brings a game's window forward, so the bars can give up their reserved space first.</summary>
    public static event Action AboutToActivate;
    public static void RaiseAboutToActivate() => AboutToActivate?.Invoke();

    /// <summary>The program lives in a game store's folder, or has a game engine / anti-cheat / store SDK file next to it.</summary>
    public static bool IsGameExe(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return false;
        string lower = exePath.ToLowerInvariant();
        if (GameFolders.Any(f => lower.Contains(f))) return true;
        try
        {
            string dir = Path.GetDirectoryName(exePath);
            return dir != null && GameFiles.Any(f => File.Exists(Path.Combine(dir, f)) || Directory.Exists(Path.Combine(dir, f)));
        }
        catch { return false; }
    }

    /// <summary>
    /// A window of a game: the program is a game (see <see cref="IsGameExe"/>), or the window itself covers its display without a title
    /// bar. The store launchers (Steam, Epic) are ordinary apps and are not counted, only what they start.
    /// </summary>
    public static bool IsGameWindow(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return false;
            return IsGameProcess(hwnd) || FullScreenGuard.IsFullScreenWindow(hwnd);
        }
        catch { return false; }
    }

    /// <summary>
    /// The window belongs to a game program (by where it is installed), whatever the window looks like. Many games, DiRT Rally 2.0 among them,
    /// run full screen in an ordinary window that still has a title bar, so "no title bar" cannot be what recognises a game.
    /// </summary>
    public static bool IsGameProcess(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return false;
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            lock (ByProcess)
            {
                if (ByProcess.TryGetValue(pid, out bool known)) return known;
                string path = Win32.GetProcessPath(pid);
                string lower = path?.ToLowerInvariant() ?? "";
                bool launcher = lower.Contains(@"\epic games\launcher\") || Path.GetFileName(lower) is "steam.exe" or "steamwebhelper.exe";
                bool game = !launcher && IsGameExe(path);
                if (ByProcess.Count > 400) ByProcess.Clear();
                ByProcess[pid] = game;
                return game;
            }
        }
        catch { return false; }
    }

    /// <summary>A game or other full-screen program is in front right now.</summary>
    public static bool IsGameInFront() => FullScreenGuard.IsFullScreenAppActive() || IsGameWindow(Win32.GetForegroundWindow());
}
