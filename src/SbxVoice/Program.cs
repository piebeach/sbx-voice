using System.Reflection;
using SbxVoice;

#if SERVER
return Server.Run();
#else
try
{
    return Cli.Run(args);
}
catch (CliException e)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}
#endif

namespace SbxVoice
{
    sealed class CliException(string message) : Exception(message);

    static class Program
    {
        public static string Version =>
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";
    }

    static class Cli
    {
        const string Usage = """
            sbx-voice - Claude Code /voice in Docker Sandboxes (sbx) on Windows

            Usage:
              sbx-voice enable [SANDBOX...] [--all]   set up /voice in sandboxes (default: the sandbox of the current folder)
              sbx-voice disable [SANDBOX...] [--all]  remove it again
              sbx-voice check                         show server, autostart and sandbox status
              sbx-voice devices                       list microphones
              sbx-voice device <N|default>            choose the microphone
              sbx-voice start | stop | restart        control the background server (sbx-voiced)
              sbx-voice autostart on|off              start sbx-voiced at sign-in (on after the first enable)
              sbx-voice serve                         run the server in this console (for troubleshooting)
              sbx-voice uninstall                     disable all sandboxes, stop the server, remove autostart and settings
              sbx-voice --version

            Then in Claude Code inside the sandbox: /voice, hold Space while speaking.
            """;

        public static int Run(string[] args)
        {
            var cmd = args.FirstOrDefault() ?? "help";
            var rest = args.Skip(1).ToArray();
            switch (cmd)
            {
                case "enable": return Enable(rest);
                case "disable": return Disable(rest);
                case "check" or "status": return Check();
                case "devices": return Devices();
                case "device": return Device(rest);
                case "start": return Start();
                case "stop": Stopped(Autostart.StopServer()); return 0;
                case "restart": Autostart.StopServer(); return Start();
                case "autostart": return AutostartCmd(rest);
                case "serve": Log.ToConsole = true; return Server.Run();
                case "uninstall": return Uninstall();
                case "--version" or "-v" or "version": Console.WriteLine(Program.Version); return 0;
                case "help" or "--help" or "-h" or "/?": Console.WriteLine(Usage); return 0;
                default:
                    Console.Error.WriteLine($"unknown command '{cmd}'\n");
                    Console.WriteLine(Usage);
                    return 2;
            }
        }

        static List<Sandbox> Targets(string[] args, Func<List<Sandbox>, List<Sandbox>> all, string verb)
        {
            var sandboxes = Sandboxes.List();
            if (args.Contains("--all")) return all(sandboxes);
            var names = args.Where(a => !a.StartsWith('-')).ToList();
            if (names.Count > 0)
            {
                var missing = names.Where(n => sandboxes.All(s => s.Name != n)).ToList();
                if (missing.Count > 0) throw new CliException($"no such sandbox: {string.Join(", ", missing)} (see: sbx ls)");
                return sandboxes.Where(s => names.Contains(s.Name)).ToList();
            }
            var here = Sandboxes.ForCurrentFolder(sandboxes);
            if (here.Count > 0) return here;
            Console.Error.WriteLine($"No sandbox for the current folder. Name one or use --all. Sandboxes:");
            foreach (var s in sandboxes) Console.Error.WriteLine($"  {s.Name,-30} {s.Status}");
            throw new CliException($"usage: sbx-voice {verb} <SANDBOX...> | --all");
        }

        static int Enable(string[] args)
        {
            var targets = Targets(args, all => all, "enable");
            var cfg = Config.Load();
            var token = Token.LoadOrCreate();
            int failed = 0;
            foreach (var sb in targets)
            {
                try
                {
                    Sandboxes.Enable(sb.Name, token, cfg.Port);
                    if (!sb.Running) Sandboxes.Stop(sb.Name); // sbx exec started it
                    Ok($"{sb.Name}: /voice enabled");
                }
                catch (CliException e) { Console.Error.WriteLine($"error: {e.Message}"); failed++; }
            }

            if (Autostart.Current() != $"\"{Paths.ServerExe}\"")
            {
                Autostart.On();
                Ok("sbx-voiced starts at sign-in (turn off: sbx-voice autostart off)");
            }
            if (Autostart.StartServer()) Ok("sbx-voiced is running");
            else Console.Error.WriteLine($"warning: sbx-voiced did not answer, see {Paths.LogFile}");

            Console.WriteLine();
            Console.WriteLine("In Claude Code inside the sandbox: /voice, then hold Space while speaking.");
            Console.WriteLine("Restart Claude Code first if it was already running.");
            return failed == 0 ? 0 : 1;
        }

        static int Disable(string[] args)
        {
            var cfg = Config.Load();
            var targets = Targets(args, all => all.Where(s => Sandboxes.IsRegistered(s.Name, cfg.Port)).ToList(), "disable");
            if (targets.Count == 0) Console.WriteLine("No sandbox has /voice enabled.");
            foreach (var sb in targets)
            {
                Sandboxes.Disable(sb.Name, cfg.Port);
                if (!sb.Running) Sandboxes.Stop(sb.Name);
                Ok($"{sb.Name}: /voice removed");
            }
            return 0;
        }

        static int Check()
        {
            var cfg = Config.Load();
            var token = Token.LoadOrCreate();
            Console.WriteLine($"sbx-voice {Program.Version}");
            Console.WriteLine($"  settings:   {Paths.Home}");
            Console.WriteLine($"  microphone: {DeviceName(cfg.Device)}");
            var running = Server.Running().Length > 0;
            var answers = running && Server.Ping(cfg.Port, token);
            Console.WriteLine($"  server:     {(answers ? $"running on 127.0.0.1:{cfg.Port}" : running ? "running but not answering (see log)" : "not running (sbx-voice start)")}");
            Console.WriteLine($"  autostart:  {(Autostart.IsOn ? "on" : "off (sbx-voice autostart on)")}");
            Console.WriteLine($"  log:        {Paths.LogFile}");

            var enabled = Sandboxes.List().Where(s => Sandboxes.IsRegistered(s.Name, cfg.Port)).ToList();
            Console.WriteLine(enabled.Count == 0 ? "  sandboxes:  none enabled (sbx-voice enable)" : "  sandboxes:");
            int bad = answers ? 0 : 1;
            foreach (var sb in enabled)
            {
                string state;
                if (!sb.Running) state = "stopped (not checked)";
                else if (Sandboxes.PingFrom(sb.Name)) state = "OK";
                else { state = "no answer from sbx-voiced (run: sbx-voice enable " + sb.Name + ")"; bad++; }
                Console.WriteLine($"    {sb.Name,-30} {state}");
            }
            return bad == 0 ? 0 : 1;
        }

        static int Devices()
        {
            var cfg = Config.Load();
            var list = WaveIn.Devices();
            var sel = WaveIn.Find(cfg.Device, list);
            Console.WriteLine($"  default: Windows default input{(cfg.Device == "" ? "   <- selected" : "")}");
            for (int i = 0; i < list.Count; i++)
                Console.WriteLine($"  {i}: {list[i]}{(cfg.Device != "" && sel == i ? "   <- selected" : "")}");
            if (cfg.Device != "" && sel is null)
                Console.WriteLine($"  selected \"{cfg.Device}\" is not connected: Windows default input is used meanwhile");
            Console.WriteLine("Choose with: sbx-voice device <N|name|default>  (the name is kept, numbers can shift)");
            return 0;
        }

        static string DeviceName(string device)
        {
            if (device == "") return "Windows default input";
            return WaveIn.Find(device) is int i && i >= 0 ? device : $"{device} (not connected: Windows default input is used)";
        }

        static int Device(string[] args)
        {
            var cfg = Config.Load();
            if (args.Length == 0) throw new CliException("usage: sbx-voice device <N|name|default>");
            var arg = string.Join(' ', args).Trim();
            var list = WaveIn.Devices();
            if (arg == "default") cfg.Device = "";
            else if (int.TryParse(arg, out var n) && n >= 0 && n < list.Count) cfg.Device = list[n];
            else if (WaveIn.Find(arg, list) is int i && i >= 0) cfg.Device = list[i];
            else throw new CliException($"no unique microphone matches '{arg}' (see: sbx-voice devices)");
            cfg.Save();
            Ok($"microphone: {DeviceName(cfg.Device)}");
            if (Server.Running().Length > 0) { Autostart.StopServer(); Start(); }
            return 0;
        }

        static int Start()
        {
            if (Autostart.StartServer()) { Ok("sbx-voiced is running"); return 0; }
            Console.Error.WriteLine($"error: sbx-voiced did not start, see {Paths.LogFile}");
            return 1;
        }

        static void Stopped(int n) => Ok(n > 0 ? "sbx-voiced stopped" : "sbx-voiced was not running");

        static int AutostartCmd(string[] args)
        {
            switch (args.FirstOrDefault())
            {
                case "on": Autostart.On(); Ok("autostart on"); return 0;
                case "off": Autostart.Off(); Ok("autostart off"); return 0;
                default: Console.WriteLine($"autostart: {(Autostart.IsOn ? "on" : "off")}"); return 0;
            }
        }

        static int Uninstall()
        {
            Disable(["--all"]);
            Autostart.Off();
            Ok("autostart off");
            Stopped(Autostart.StopServer());
            if (Directory.Exists(Paths.Home)) { Directory.Delete(Paths.Home, recursive: true); Ok($"removed {Paths.Home}"); }
            Console.WriteLine("Now remove the program itself: winget uninstall sbx-voice");
            return 0;
        }

        static void Ok(string msg)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("OK  ");
            Console.ResetColor();
            Console.WriteLine(msg);
        }
    }
}
