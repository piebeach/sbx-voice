using System.Diagnostics;
using Microsoft.Win32;

namespace SbxVoice;

/// <summary>Per-user autostart via HKCU\...\Run (no admin rights, runs in the user's session with the user's microphone consent).</summary>
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "sbx-voiced";

    public static string? Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) as string;
    }

    public static bool IsOn => Current() is not null;

    public static void On()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, $"\"{Paths.ServerExe}\"");
    }

    public static void Off()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Starts sbx-voiced in the background unless it is already running.</summary>
    public static bool StartServer()
    {
        if (Server.Running().Length > 0) return true;
        if (!File.Exists(Paths.ServerExe)) throw new CliException($"{Paths.ServerExe} not found.");
        Process.Start(new ProcessStartInfo(Paths.ServerExe) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        var cfg = Config.Load();
        var token = Token.LoadOrCreate();
        for (int i = 0; i < 30; i++)
        {
            if (Server.Ping(cfg.Port, token)) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    public static int StopServer()
    {
        int n = 0;
        foreach (var p in Server.Running())
        {
            using (p)
            {
                try { p.Kill(); p.WaitForExit(3000); n++; } catch (Exception) { }
            }
        }
        return n;
    }
}
