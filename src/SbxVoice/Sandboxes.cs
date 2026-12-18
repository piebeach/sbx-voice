using System.Text.Json;

namespace SbxVoice;

sealed record Sandbox(string Name, string Status, string[] Workspaces)
{
    public bool Running => Status == "running";
}

/// <summary>Everything that touches sbx. Uses only 'sbx ... --json' and 'sbx exec'.</summary>
static class Sandboxes
{
    const string Marker = "sbx-voice";

    public static List<Sandbox> List()
    {
        var r = Run.Exec("sbx", ["ls", "--json"]);
        if (!r.Ok) throw new CliException($"'sbx ls --json' failed: {r.Err.Trim()}{(r.ExitCode == 127 ? " (is sbx installed? winget install Docker.sbx)" : "")}");
        using var doc = JsonDocument.Parse(r.Out);
        var list = new List<Sandbox>();
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            var ws = s.TryGetProperty("workspaces", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Select(x => x.GetString() ?? "").ToArray()
                : [];
            list.Add(new Sandbox(s.GetProperty("name").GetString()!, s.GetProperty("status").GetString() ?? "", ws));
        }
        return list;
    }

    /// <summary>Sandboxes whose workspace is the current folder or contains it.</summary>
    public static List<Sandbox> ForCurrentFolder(List<Sandbox> all)
    {
        var cwd = Norm(Environment.CurrentDirectory);
        return all.Where(s => s.Workspaces.Any(w =>
        {
            var ws = Norm(w);
            return cwd.Equals(ws, StringComparison.OrdinalIgnoreCase) || cwd.StartsWith(ws + "/", StringComparison.OrdinalIgnoreCase);
        })).ToList();
    }

    static string Norm(string p) => p.Replace('\\', '/').TrimEnd('/');

    public static bool IsEnabled(string sb) =>
        Run.Exec("sbx", ["exec", sb, "sh", "-c", $"grep -q {Marker} ~/.local/bin/arecord 2>/dev/null"]).Ok;

    public static void Enable(string sb, string token, int port)
    {
        if (!Run.Exec("sbx", ["exec", sb, "sh", "-c", "command -v python3 >/dev/null"]).Ok)
            throw new CliException($"{sb}: python3 is missing in the sandbox, the arecord stand-in needs it.");

        var shim = ReadShim();
        var install = Run.Exec("sbx", ["exec", "-i", sb, "sh", "-c",
            "set -e; mkdir -p ~/.local/bin; cat > ~/.local/bin/arecord; chmod 755 ~/.local/bin/arecord"], stdin: shim);
        if (!install.Ok) throw new CliException($"{sb}: installing the arecord stand-in failed: {install.Err.Trim()}");

        var setup = $$"""
            set -e
            mkdir -p ~/.config/sbx-voice
            (umask 077; printf 'HOST=host.docker.internal\nPORT={{port}}\nTOKEN={{token}}\n' > ~/.config/sbx-voice/conf)
            python3 - <<'EOF'
            import json, os
            p = os.path.expanduser("~/.claude/settings.json")
            try:
                cfg = json.load(open(p))
            except FileNotFoundError:
                cfg = {}
            voice = cfg.get("voice") if isinstance(cfg.get("voice"), dict) else {}
            cfg["voiceEnabled"] = True
            voice["enabled"] = True
            voice.setdefault("mode", "hold")
            cfg["voice"] = voice
            os.makedirs(os.path.dirname(p), exist_ok=True)
            json.dump(cfg, open(p, "w"), indent=2)
            EOF
            """;
        var r = Run.Exec("sbx", ["exec", "-i", sb, "sh"], stdin: setup);
        if (!r.Ok) throw new CliException($"{sb}: configuring the sandbox failed: {r.Err.Trim()}");

        // A rule for this sandbox only, independent of the global policy.
        if (!IsRegistered(sb, port))
        {
            var pr = Run.Exec("sbx", ["policy", "allow", "network", $"localhost:{port}", "--sandbox", sb]);
            if (!pr.Ok) throw new CliException($"{sb}: allowing localhost:{port} failed: {pr.Err.Trim()}");
        }
    }

    public static void Disable(string sb, int port)
    {
        Run.Exec("sbx", ["exec", sb, "sh", "-c",
            $"grep -q {Marker} ~/.local/bin/arecord 2>/dev/null && rm -f ~/.local/bin/arecord; rm -rf ~/.config/sbx-voice; true"]);
        foreach (var id in PortRuleIds(sb, port))
            Run.Exec("sbx", ["policy", "rm", "network", "--id", id, "--sandbox", sb, "--force"]);
    }

    /// <summary>Runs 'arecord --ping' in the sandbox: server reachable from there and token accepted.</summary>
    public static bool PingFrom(string sb) =>
        Run.Exec("sbx", ["exec", sb, "sh", "-c", "~/.local/bin/arecord --ping"]).Ok;

    public static void Stop(string sb) => Run.Exec("sbx", ["stop", sb]);

    public static bool IsRegistered(string sb, int port) => PortRuleIds(sb, port, onlyExact: false).Count > 0;

    static List<string> PortRuleIds(string sb, int port, bool onlyExact = true)
    {
        var r = Run.Exec("sbx", ["policy", "ls", "--json"]);
        var ids = new List<string>();
        if (!r.Ok) return ids;
        using var doc = JsonDocument.Parse(r.Out);
        if (!doc.RootElement.TryGetProperty("rules", out var rules)) return ids;
        foreach (var rule in rules.EnumerateArray())
        {
            if (rule.GetProperty("scope").GetString() != $"sandbox:{sb}") continue;
            if (!rule.TryGetProperty("resources", out var res)) continue;
            var list = res.EnumerateArray().Select(x => x.GetString()).ToList();
            if (!list.Contains($"localhost:{port}")) continue;
            if (onlyExact && list.Count != 1) continue;
            ids.Add(rule.GetProperty("id").GetString()!);
        }
        return ids;
    }

    static string ReadShim()
    {
        using var s = typeof(Sandboxes).Assembly.GetManifestResourceStream("arecord.py")!;
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    }
}
