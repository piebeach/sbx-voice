using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SbxVoice;

/// <summary>Files and settings, all under %USERPROFILE%\.config\sbx-voice (override: SBX_VOICE_HOME).</summary>
static class Paths
{
    public static string Home =>
        Environment.GetEnvironmentVariable("SBX_VOICE_HOME") is { Length: > 0 } h
            ? h
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "sbx-voice");

    public static string TokenFile => Path.Combine(Home, "mic-token");
    public static string ConfigFile => Path.Combine(Home, "config");
    public static string LogFile => Path.Combine(Home, "sbx-voiced.log");

    /// <summary>Folder of the running exe, with symlinks resolved (winget puts a link into its Links folder).</summary>
    public static string ExeDir
    {
        get
        {
            var path = Environment.ProcessPath ?? AppContext.BaseDirectory;
            try
            {
                if (File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName;
            }
            catch (IOException) { }
            return Path.GetDirectoryName(path)!;
        }
    }

    public static string ServerExe => Path.Combine(ExeDir, "sbx-voiced.exe");
}

/// <summary>Plain key=value file: port, device.</summary>
sealed class Config
{
    public const int DefaultPort = 47130;
    public int Port { get; set; } = DefaultPort;
    /// <summary>Microphone name as Windows lists it; empty = Windows default input.
    /// Stored by name, not number, because numbers shift when a headset comes or goes.</summary>
    public string Device { get; set; } = "";

    public static Config Load()
    {
        var c = new Config();
        if (!File.Exists(Paths.ConfigFile)) return c;
        foreach (var line in File.ReadAllLines(Paths.ConfigFile))
        {
            var (key, value) = Split(line);
            if (key == "port" && int.TryParse(value, out var p) && p is > 0 and < 65536) c.Port = p;
            if (key == "device")
            {
                // 0.1.0 stored a number (-1 = default): convert once to the name
                if (int.TryParse(value, out var n))
                {
                    var list = WaveIn.Devices();
                    c.Device = n >= 0 && n < list.Count ? list[n] : "";
                }
                else c.Device = value;
            }
        }
        return c;
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.Home);
        File.WriteAllText(Paths.ConfigFile, $"port={Port}\ndevice={Device}\n");
    }

    static (string, string) Split(string line)
    {
        var i = line.IndexOf('=');
        return i < 0 ? ("", "") : (line[..i].Trim(), line[(i + 1)..].Trim());
    }
}

static class Token
{
    /// <summary>Format micToken=&lt;hex&gt;, the same as sbx --kit-args-file.</summary>
    public static string LoadOrCreate()
    {
        if (File.Exists(Paths.TokenFile))
        {
            foreach (var line in File.ReadAllLines(Paths.TokenFile))
                if (line.StartsWith("micToken=") && line.Length > 40) return line["micToken=".Length..].Trim();
        }
        Directory.CreateDirectory(Paths.Home);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        File.WriteAllText(Paths.TokenFile, $"micToken={token}\n");
        return token;
    }
}

static class Run
{
    public sealed record Result(int ExitCode, string Out, string Err)
    {
        public bool Ok => ExitCode == 0;
    }

    public static Result Exec(string file, IEnumerable<string> args, string? stdin = null, int timeoutMs = 120_000)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception e) { return new Result(127, "", $"{file}: {e.Message}"); }
        using (p)
        {
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (stdin is not null)
            {
                p.StandardInput.Write(stdin.Replace("\r\n", "\n"));
                p.StandardInput.Close();
            }
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return new Result(124, outTask.Result, "timeout");
            }
            return new Result(p.ExitCode, outTask.Result, errTask.Result);
        }
    }
}

static class Log
{
    static readonly Lock Gate = new();
    public static bool ToConsole { get; set; }

    public static void Write(string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}";
        lock (Gate)
        {
            if (ToConsole) { Console.WriteLine(line); return; }
            try
            {
                Directory.CreateDirectory(Paths.Home);
                var f = new FileInfo(Paths.LogFile);
                if (f.Exists && f.Length > 1_000_000) File.Move(f.FullName, f.FullName + ".1", overwrite: true);
                File.AppendAllText(Paths.LogFile, line + Environment.NewLine);
            }
            catch (IOException) { }
        }
    }
}
