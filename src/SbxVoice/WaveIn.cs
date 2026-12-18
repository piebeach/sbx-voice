using System.Runtime.InteropServices;
using System.Text;

namespace SbxVoice;

sealed class WaveInException(string message) : Exception(message);

/// <summary>Minimal winmm waveIn recorder: 16 kHz, mono, 16 bit, via the Windows wave mapper.</summary>
sealed class WaveIn : IDisposable
{
    const int SampleRate = 16000;
    const int BufferCount = 8;
    const int BufferBytes = SampleRate * 2 / 20; // 50 ms
    const uint WAVE_MAPPER = 0xFFFFFFFF;
    const uint CALLBACK_EVENT = 0x00050000;
    const uint WAVE_MAPPED = 0x0004;
    const uint WHDR_DONE = 0x00000001;

    readonly IntPtr _hwi;
    readonly AutoResetEvent _event = new(false);
    readonly IntPtr[] _headers = new IntPtr[BufferCount];
    readonly int _hdrSize = Marshal.SizeOf<WAVEHDR>();
    readonly int _offFlags = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));
    readonly int _offRecorded = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwBytesRecorded));
    int _next;

    WaveIn(int device)
    {
        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1, // PCM
            nChannels = 1,
            nSamplesPerSec = SampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 2,
            nAvgBytesPerSec = SampleRate * 2,
            cbSize = 0,
        };
        uint id = device < 0 ? WAVE_MAPPER : (uint)device;
        uint flags = CALLBACK_EVENT | (device < 0 ? 0 : WAVE_MAPPED);
        Check(waveInOpen(out _hwi, id, ref fmt, _event.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, flags), "waveInOpen");

        for (int i = 0; i < BufferCount; i++)
        {
            var hdr = Marshal.AllocHGlobal(_hdrSize);
            var data = Marshal.AllocHGlobal(BufferBytes);
            Marshal.StructureToPtr(new WAVEHDR { lpData = data, dwBufferLength = BufferBytes }, hdr, false);
            _headers[i] = hdr;
            Check(waveInPrepareHeader(_hwi, hdr, (uint)_hdrSize), "waveInPrepareHeader");
            Check(waveInAddBuffer(_hwi, hdr, (uint)_hdrSize), "waveInAddBuffer");
        }
        Check(waveInStart(_hwi), "waveInStart");
    }

    public static WaveIn Open(int device) => new(device);

    /// <summary>Next recorded chunk in order, or null if none arrived within the timeout.</summary>
    public byte[]? Next(TimeSpan timeout)
    {
        var hdr = _headers[_next];
        if ((Marshal.ReadInt32(hdr, _offFlags) & WHDR_DONE) == 0)
        {
            _event.WaitOne(timeout);
            if ((Marshal.ReadInt32(hdr, _offFlags) & WHDR_DONE) == 0) return null;
        }
        int n = Marshal.ReadInt32(hdr, _offRecorded);
        var chunk = new byte[n];
        Marshal.Copy(Marshal.ReadIntPtr(hdr), chunk, 0, n);
        Check(waveInAddBuffer(_hwi, hdr, (uint)_hdrSize), "waveInAddBuffer");
        _next = (_next + 1) % BufferCount;
        return chunk;
    }

    public void Dispose()
    {
        waveInReset(_hwi);
        foreach (var hdr in _headers)
        {
            if (hdr == IntPtr.Zero) continue;
            waveInUnprepareHeader(_hwi, hdr, (uint)_hdrSize);
            Marshal.FreeHGlobal(Marshal.ReadIntPtr(hdr));
            Marshal.FreeHGlobal(hdr);
        }
        waveInClose(_hwi);
        _event.Dispose();
    }

    public static List<string> Devices()
    {
        var list = new List<string>();
        uint n = waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
            list.Add(waveInGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<WAVEINCAPSW>()) == 0 ? caps.szPname : $"(device {i})");
        return list;
    }

    /// <summary>Finds a device by name: exact match first, then a unique case-insensitive part.
    /// Returns -1 (Windows default) for an empty name, null if not found or ambiguous.</summary>
    public static int? Find(string name, List<string>? list = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        list ??= Devices();
        var exact = list.IndexOf(name);
        if (exact >= 0) return exact;
        var hits = Enumerable.Range(0, list.Count).Where(i => list[i].Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    static void Check(uint rc, string what)
    {
        if (rc == 0) return;
        var sb = new StringBuilder(256);
        waveInGetErrorTextW(rc, sb, (uint)sb.Capacity);
        throw new WaveInException($"{what} fehlgeschlagen ({rc}: {sb})");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WAVEINCAPSW
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
    }

    [DllImport("winmm.dll")] static extern uint waveInOpen(out IntPtr hwi, uint uDeviceID, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr hwi, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr hwi);
    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveInGetDevCapsW(UIntPtr id, out WAVEINCAPSW caps, uint size);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveInGetErrorTextW(uint err, StringBuilder text, uint size);
}
