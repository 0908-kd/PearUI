using System.Diagnostics;
using System.IO;
using System.Windows;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>Helpers to start apps, open URIs and perform power actions.</summary>
public static class Launch
{
    public static void Open(string target, string args = null)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
                return;
            }
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            if (File.Exists(target)) psi.WorkingDirectory = Path.GetDirectoryName(target);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("Couldn't open \"{0}\".\n\n{1}", target, ex.Message), "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The program file an app is started from (null for Store apps, which have none Windows can elevate).</summary>
    public static string AdminExe(string exePath, string aumid = null)
    {
        string exe = exePath ?? (aumid != null ? AppCatalog.ResolveAppsFolderPath(aumid) : null);
        return !string.IsNullOrEmpty(exe) && File.Exists(exe) ? exe : null;
    }

    /// <summary>Starts a program with administrator rights (Windows asks for permission). Cancelling that is not an error.</summary>
    public static void RunAsAdmin(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }   // the permission prompt was cancelled
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("Couldn't start \"{0}\" as administrator.\n\n{1}", exe, ex.Message), "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Opens PearUI Terminal (in <paramref name="directory"/> when given, as a new tab if it is already open); if it can't start, falls back to Command Prompt.</summary>
    public static void Terminal(bool newTab = false, string directory = null)
    {
        try { global::PearUI.Terminal.TerminalWindow.ShowOrActivate(newTab, directory); }
        catch { try { Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true }); } catch { } }
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch { }
    }

    public static void Settings(string page = "") => Open("ms-settings:" + page);

    public static void Sleep() => Win32.SetSuspendState(false, false, false);

    public static void Lock() => Win32.LockWorkStation();

    public static void Restart()
    {
        if (Confirm("Are you sure you want to restart your computer now?", "Restart"))
            Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    public static void ShutDown()
    {
        if (Confirm("Are you sure you want to shut down your computer now?", "Shut Down"))
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    public static void LogOut()
    {
        if (Confirm(Loc.F("Are you sure you want to sign out {0}?", Environment.UserName), Loc.T("Log Out")))
            Process.Start(new ProcessStartInfo("shutdown", "/l") { CreateNoWindow = true, UseShellExecute = false });
    }

    private static bool Confirm(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
}
