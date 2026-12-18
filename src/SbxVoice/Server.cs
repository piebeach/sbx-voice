using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SbxVoice;

/// <summary>
/// sbx-voiced: streams the microphone as raw PCM (S16_LE, 16 kHz, mono) to the arecord stand-in in the sandboxes.
/// Protocol (TCP, 127.0.0.1 only), the client sends one line:
///   PING &lt;token&gt;\n  -> "OK\n", the microphone stays off
///   MIC &lt;token&gt;\n   -> PCM until the client disconnects or MaxSeconds is reached
/// A wrong token gets no answer. The microphone is open only while a MIC client is connected.
/// </summary>
static class Server
{
    public const string MutexName = @"Local\sbx-voiced";
    const int MaxSeconds = 300;
    const int MaxClients = 2;

    public static int Run()
    {
        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            Log.Write("sbx-voiced is already running, exiting.");
            return 0;
        }

        var cfg = Config.Load();
        var token = Token.LoadOrCreate();
        var limiter = new SemaphoreSlim(MaxClients, MaxClients);
        var listener = new TcpListener(IPAddress.Loopback, cfg.Port); // loopback only, never 0.0.0.0
        try { listener.Start(); }
        catch (SocketException e)
        {
            Log.Write($"Port {cfg.Port} not available: {e.Message}");
            return 1;
        }
        Log.Write($"sbx-voiced {Program.Version} listening on 127.0.0.1:{cfg.Port}, microphone {(cfg.Device == "" ? "Windows default" : cfg.Device)}");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; listener.Stop(); };

        while (true)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch (Exception) { break; }
            _ = Task.Run(() => Handle(client, token, cfg, limiter));
        }
        Log.Write("sbx-voiced stopped.");
        return 0;
    }

    static async Task Handle(TcpClient client, string token, Config cfg, SemaphoreSlim limiter)
    {
        using var _ = client;
        var remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        client.NoDelay = true;
        var stream = client.GetStream();

        var line = await ReadLine(stream, TimeSpan.FromSeconds(3));
        if (line is null) return;
        var parts = line.Split(' ', 2);
        var cmd = parts[0];
        var given = parts.Length > 1 ? parts[1].Trim() : "";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(token)))
        {
            Log.Write($"{remote}: rejected {cmd} (wrong token)");
            return;
        }
        if (cmd == "PING") { await stream.WriteAsync("OK\n"u8.ToArray()); return; }
        if (cmd != "MIC") return;

        if (!await limiter.WaitAsync(0)) { Log.Write($"{remote}: rejected MIC (too many clients)"); return; }
        try { StreamMic(client, stream, remote, cfg.Device); }
        finally { limiter.Release(); }
    }

    static void StreamMic(TcpClient client, NetworkStream stream, string remote, string deviceName)
    {
        // resolved per recording: device numbers change when a headset is (dis)connected
        var device = WaveIn.Find(deviceName) ?? -1;
        if (deviceName != "" && device < 0)
            Log.Write($"{remote}: microphone \"{deviceName}\" not connected, using Windows default input");
        var sw = Stopwatch.StartNew();
        long bytes = 0;
        int peak = 0;
        string reason = "client closed";
        try
        {
            using var rec = WaveIn.Open(device);
            while (true)
            {
                if (sw.Elapsed.TotalSeconds > MaxSeconds) { reason = "time limit"; break; }
                if (PeerClosed(client.Client)) break;
                var chunk = rec.Next(TimeSpan.FromMilliseconds(200));
                if (chunk is null) continue;
                peak = Math.Max(peak, Peak(chunk));
                stream.Write(chunk);
                bytes += chunk.Length;
            }
        }
        catch (IOException) { }
        catch (WaveInException e) { reason = e.Message; }
        Log.Write($"{remote}: mic {sw.Elapsed.TotalSeconds:0.0}s, {bytes} bytes, peak {peak} ({reason})" +
                  (bytes > 0 && peak <= 1 ? " - silence only: microphone muted, wrong device or blocked in Windows privacy settings?" : ""));
    }

    static bool PeerClosed(Socket s)
    {
        try { return s.Poll(0, SelectMode.SelectRead) && s.Available == 0; }
        catch (SocketException) { return true; }
    }

    static int Peak(byte[] pcm)
    {
        int peak = 0;
        for (int i = 0; i + 1 < pcm.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)(short)(pcm[i] | (pcm[i + 1] << 8))));
        return peak;
    }

    static async Task<string?> ReadLine(NetworkStream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buf = new List<byte>();
        var one = new byte[1];
        try
        {
            while (buf.Count < 256)
            {
                if (await stream.ReadAsync(one, cts.Token) == 0) return null;
                if (one[0] == '\n') return Encoding.ASCII.GetString(buf.ToArray()).TrimEnd('\r');
                buf.Add(one[0]);
            }
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Asks a running server for PING with the current token.</summary>
    public static bool Ping(int port, string token)
    {
        try
        {
            using var c = new TcpClient();
            if (!c.ConnectAsync(IPAddress.Loopback, port).Wait(1000)) return false;
            var s = c.GetStream();
            s.Write(Encoding.ASCII.GetBytes($"PING {token}\n"));
            s.ReadTimeout = 2000;
            var buf = new byte[8];
            int n = s.Read(buf);
            return Encoding.ASCII.GetString(buf, 0, n).Trim() == "OK";
        }
        catch (Exception) { return false; }
    }

    public static Process[] Running() => Process.GetProcessesByName("sbx-voiced");
}
