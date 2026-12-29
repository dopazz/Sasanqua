// Compressed music: the unit's DirectShow filters (DecodeFilterMP3, AAC, WMA) hand the work to the chip's sound processor, whose programs do not run here.
// The filters stay as they are; only the calls that talk to that processor are replaced, and "decode this piece" is done by Windows' own decoder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
unsafe class PcDecoder {
    [DllImport("ole32")] static extern int CoCreateInstance(in Guid id, nint outer, uint ctx, in Guid iid, out nint o);
    [DllImport("mfplat")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out nint t);
    [DllImport("mfplat")] static extern int MFInitMediaTypeFromWaveFormatEx(nint t, byte* wfx, int n);
    [DllImport("mfplat")] static extern int MFCreateSample(out nint s);
    [DllImport("mfplat")] static extern int MFCreateMemoryBuffer(int n, out nint b);
    [StructLayout(LayoutKind.Sequential)] struct OutBuf { public uint Stream; public nint Sample; public uint Status; public nint Events; }
    static readonly Guid Transform = new("bf94c121-5b05-4e6f-8000-ba598961414d"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), BitsKey = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid Mp3 = new("bbeea841-0a63-4f52-a7ab-a9b3a84ed38a"), Aac = new("32d186a7-218f-4c75-8876-dd77273a8999"), Wma = new("2eeb4adf-4578-4d10-bca7-bb955f56320a");
    static bool started; nint mft; long time; public readonly List<byte> Ready = new(); public bool Twice;      // Twice: one channel in, two out 
    static nint F(nint o, int i) => ((nint*)*(nint*)o)[i];
    static void Free(nint o) { if (o != 0) ((delegate* unmanaged<nint, uint>)F(o, 2))(o); }
    static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException($"{what}: {hr:x8}"); }
    public PcDecoder(Guid id, byte[] wfx) {
        if (!started) { Check(MFStartup(0x20070, 1), "MFStartup"); started = true; }
        Check(CoCreateInstance(id, 0, 1, Transform, out mft), "create"); Check(MFCreateMediaType(out nint t), "type");
        fixed (byte* p = wfx) Check(MFInitMediaTypeFromWaveFormatEx(t, p, wfx.Length), "input format");
        Check(((delegate* unmanaged<nint, uint, nint, uint, int>)F(mft, 15))(mft, 0, t, 0), "SetInputType"); Free(t); PickOutput();
    }
    void PickOutput() {
        for (uint i = 0; ; i++) {
            nint t; Check(((delegate* unmanaged<nint, uint, uint, nint*, int>)F(mft, 14))(mft, 0, i, &t), "no 16-bit output");
            Guid sub, key = Sub, bk = BitsKey; uint bits = 0; ((delegate* unmanaged<nint, Guid*, Guid*, int>)F(t, 10))(t, &key, &sub); ((delegate* unmanaged<nint, Guid*, uint*, int>)F(t, 7))(t, &bk, &bits);
            bool ok = sub == Pcm && bits == 16; if (ok) Check(((delegate* unmanaged<nint, uint, nint, uint, int>)F(mft, 16))(mft, 0, t, 0), "SetOutputType"); Free(t); if (ok) return;
        }
    }
    static nint Sample(int n, ReadOnlySpan<byte> data) {
        Check(MFCreateSample(out nint s), "sample"); Check(MFCreateMemoryBuffer(n, out nint b), "buffer");
        if (data.Length > 0) { byte* p; ((delegate* unmanaged<nint, byte**, uint*, uint*, int>)F(b, 3))(b, &p, null, null); data.CopyTo(new Span<byte>(p, n)); ((delegate* unmanaged<nint, int>)F(b, 4))(b); ((delegate* unmanaged<nint, int, int>)F(b, 6))(b, data.Length); }
        ((delegate* unmanaged<nint, nint, int>)F(s, 42))(s, b); Free(b); return s;
    }
    void Drain() {
        while (true) {
            nint s = Sample(1 << 17, default); var o = new OutBuf { Sample = s }; uint st; int hr = ((delegate* unmanaged<nint, uint, uint, OutBuf*, uint*, int>)F(mft, 25))(mft, 0, 1, &o, &st); Free(o.Events);
            if (hr == unchecked((int)0xc00d6d61)) { Free(s); PickOutput(); continue; }      // the format became known or changed
            if (hr < 0) { Free(s); if (hr != unchecked((int)0xc00d6d72)) Check(hr, "ProcessOutput"); return; }      // ...72: needs more input
            nint b; Check(((delegate* unmanaged<nint, nint*, int>)F(s, 41))(s, &b), "output buffer"); byte* p; uint n; ((delegate* unmanaged<nint, byte**, uint*, uint*, int>)F(b, 3))(b, &p, null, &n);
            if (Twice) for (int i = 0; i + 1 < n; i += 2) { Ready.Add(p[i]); Ready.Add(p[i + 1]); Ready.Add(p[i]); Ready.Add(p[i + 1]); } else Ready.AddRange(new ReadOnlySpan<byte>(p, (int)n)); ((delegate* unmanaged<nint, int>)F(b, 4))(b); Free(b); Free(s); if (n == 0) return;
        }
    }
    public void Put(byte[] d) {
        if (d.Length == 0) return; nint s = Sample(d.Length, d); ((delegate* unmanaged<nint, long, int>)F(s, 36))(s, time); time += 100000;
        int hr = ((delegate* unmanaged<nint, uint, nint, uint, int>)F(mft, 24))(mft, 0, s, 0); if (hr == unchecked((int)0xc00d36b5)) { Drain(); hr = ((delegate* unmanaged<nint, uint, nint, uint, int>)F(mft, 24))(mft, 0, s, 0); }
        Free(s); Check(hr, "ProcessInput"); Drain();
    }
    public void Clear() { ((delegate* unmanaged<nint, uint, nint, int>)F(mft, 23))(mft, 0, 0); Ready.Clear(); }
    public void Close() { Free(mft); mft = 0; }
}
unsafe partial class Kernel {
    // Offsets in the unit's own DLL (ROM version 40ff0000). "ok" = answers 0 at once, as if the sound processor had done it.
    static readonly Dictionary<string, (uint at, string hook)[]> decodePatches = new(StringComparer.OrdinalIgnoreCase) {
        ["DecodeFilterMP3.dll"] = new[] {
            (0x2857cu, "@dec_new"), (0x28608u, "@dec_new"),       // manager Initialize, DeInitialize
            (0x278b8u, "@dec_ok"), (0x27994u, "@dec_ok"),       // MiddleInit, MiddleQuit
            (0x2868cu, "@dec_ok"), (0x279c4u, "@dec_ok"),       // MiddleOpen, MiddleClose
            (0x27a00u, "@dec_ok"), (0x27da0u, "@dec_flush"),    // MiddleClear, Flush
            (0x2735cu, "@dec_mp3") },                           // CDecoderMP3::RunDecoder
        ["DecodeFilterAAC.dll"] = new[] {                       // ROM version 40f20000, same order
            (0x6d8acu, "@dec_new"), (0x6d928u, "@dec_new"), (0x6ca7cu, "@dec_ok"), (0x6cb54u, "@dec_ok"), (0x6d9a4u, "@dec_ok"), (0x6cb84u, "@dec_ok"), (0x6d420u, "@dec_flush"),
            (0x6f558u, "@dec_adts"), (0x6f7d8u, "@dec_raw"), (0x6f244u, "@dec_none") },      // RunDecoder of files with ADTS headers, of MP4 files, of ADIF files (rare, not done)
        ["DecodeFilterWMA.dll"] = new[] {                       // ROM version 41050000
            (0x3f12cu, "@dec_new"), (0x40904u, "@dec_new"), (0x3f1c4u, "@dec_ok"), (0x3f2a4u, "@dec_ok"), (0x3f70cu, "@dec_ok"), (0x3f2d4u, "@dec_ok"), (0x3f40cu, "@dec_flush"), (0x3ebccu, "@dec_wma") },
    };
    readonly Dictionary<(Proc, uint), PcDecoder> decoders = new();      // by the unit's manager object
    void PatchDecoder(string name, uint b) {
        if (!decodePatches.TryGetValue(name, out var list)) return;
        foreach (var (at, _) in list) if (Cpu.R16(b + at) is var w && w != 0x4f22 && (w & 0xff0f) != 0x2f06) { Log($"!! {name}: another version, music will not play"); return; }      // every one of them starts by saving a register or the way back
        foreach (var (at, hook) in list) { Cpu.W16(b + at, 0xfffd); Cpu.W16(b + at + 2, (uint)hookIdx[hook]); }
    }
    static readonly int[] mp3Rates = { 44100, 48000, 32000 };
    static byte[] Mp3Format(byte[] d) {
        for (int i = 0; i + 4 <= d.Length; i++) {
            if (d[i] != 0xff || (d[i + 1] & 0xe6) != 0xe2 || (d[i + 2] & 12) == 12 || d[i + 2] >> 4 is 0 or 15) continue; int v = d[i + 1] >> 3 & 3; if (v == 1) continue;
            int rate = mp3Rates[d[i + 2] >> 2 & 3] >> (v == 3 ? 0 : v == 2 ? 1 : 2), kb = v == 3 ? new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }[d[i + 2] >> 4] : new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 }[d[i + 2] >> 4];
            var f = new byte[30]; void W(int at, int x, int n) { for (int k = 0; k < n; k++) f[at + k] = (byte)(x >> 8 * k); }
            W(0, 0x55, 2); W(2, d[i + 3] >> 6 == 3 ? 1 : 2, 2); W(4, rate, 4); W(8, kb * 125, 4); W(12, 1, 2); W(16, 12, 2); W(18, 1, 2); W(20, 2, 4); W(24, (v == 3 ? 144000 : 72000) * kb / rate, 2); W(26, 1, 2); return f;
        }
        return null;
    }
    void AddDecode() {
        var c = Cpu; Hook("@dec_ok", () => Ret(0)); Hook("@dec_new", () => { if (decoders.Remove((Cur.P, c.R[4]), out var d)) d.Close(); Ret(0); });      // every track gets a decoder of its own
        Hook("@dec_flush", () => { if (decoders.TryGetValue((Cur.P, c.R[4]), out var d)) d.Clear(); Ret(0); });
        // skip: bytes to leave out at the start of each piece; -1 = the piece is several frames of an MP4 file.
        // RunDecoder(this, in, length, out, size of out, where to put the number of bytes). The manager object is at this + 20; it knows the format of AAC and WMA.
        void Run(string hook, string what, Guid id, int skip, Func<uint, byte[], byte[]> format) => Hook(hook, () => {
            uint man = c.R32(c.R[4] + 20), n = c.R[6], to = c.R[7], room = Arg(4), pn = Arg(5); var b = n > Math.Max(0, skip) ? Read(c.R[5] + (uint)Math.Max(0, skip), n - (uint)Math.Max(0, skip)) : Array.Empty<byte>(); var key = (Cur.P, man);
            try {
                if (!decoders.TryGetValue(key, out var d)) {
                    var f = b.Length == 0 ? null : format(man, b); if (f == null) { c.W32(pn, 0); Ret(0); return; }
                    decoders[key] = d = new(id, f) { Twice = id == PcDecoder.Aac && f[2] == 1 };      // the AAC filter always announces two channels Log($"{what}: decoding on the PC, {BitConverter.ToInt32(f, 4)} Hz, {f[2]} channel(s), pieces of {b.Length} bytes into {room}");
                }
                if (skip < 0) { int at = 0; var parts = Mp4Split(b); if (parts == null) { if (badDecode++ < 20) Log($"{what}: piece of {b.Length} bytes not found in the file"); } else foreach (int k in parts) { d.Put(b[at..(at + k)]); at += k; } } else d.Put(b);
                int m = (int)Math.Min(room & ~3u, d.Ready.Count); Write(to, CollectionsMarshal.AsSpan(d.Ready)[..m]); d.Ready.RemoveRange(0, m); c.W32(pn, (uint)m); Ret(0);
            } catch (Exception e) { if (badDecode++ < 20) Log($"{what}: {e.Message}"); c.W32(pn, 0); Ret(0x80004005); }
        });
        Run("@dec_mp3", "MP3", PcDecoder.Mp3, 0, (_, b) => Mp3Format(b));
        Run("@dec_adts", "AAC (ADTS)", PcDecoder.Aac, 0, (m, _) => AacFormat(Read(m + 168, 18), 1)); Run("@dec_raw", "AAC", PcDecoder.Aac, -1, (m, _) => AacFormat(Read(m + 168, 18), 0));
        Run("@dec_wma", "WMA", PcDecoder.Wma, 1, (m, _) => { uint w = c.R32(m + 228); return w == 0 ? null : Read(w, 18 + c.R16(w + 16)); });      // the first byte only says how pieces belong together
        Hook("@dec_none", () => { c.W32(Arg(5), 0); Ret(0x80004005); });
    }
    readonly List<(string path, Mp4Frames f)> mp4s = new();      // the .m4a files opened last, newest first: the next track's file may be opened early
    void Mp4Opened(string path) { if (Path.GetExtension(path).ToLowerInvariant() is not (".m4a" or ".mp4" or ".m4b" or ".aac" or ".3gp") || mp4s.Count > 0 && mp4s[0].path == path) return; int i = mp4s.FindIndex(x => x.path == path); var e = i < 0 ? (path, null) : mp4s[i]; if (i >= 0) mp4s.RemoveAt(i); mp4s.Insert(0, e); if (mp4s.Count > 16) mp4s.RemoveAt(16); }
    List<int> Mp4Split(byte[] b) { for (int i = 0; i < mp4s.Count; i++) { if (mp4s[i].f == null) mp4s[i] = (mp4s[i].path, new Mp4Frames(mp4s[i].path)); if (mp4s[i].f.Split(b) is { } r) return r; } return null; }
    int badDecode; static readonly int[] aacRates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000 };
    static byte[] AacFormat(byte[] w, int payload) {      // the description Windows wants: HEAACWAVEINFO and, for bare frames, the two bytes of an AudioSpecificConfig (AAC-LC)
        int ch = w[2], rate = BitConverter.ToInt32(w, 4), i = Array.IndexOf(aacRates, rate); if (i < 0 || ch == 0) return null; var f = new byte[payload == 0 ? 32 : 30];
        f[0] = 0x10; f[1] = 0x16; f[2] = (byte)ch; BitConverter.TryWriteBytes(f.AsSpan(4), rate); BitConverter.TryWriteBytes(f.AsSpan(8), 16000); f[12] = 1; f[14] = 16; f[16] = (byte)(f.Length - 18); f[18] = (byte)payload; f[20] = 0xfe;
        if (payload == 0) { int asc = 2 << 11 | i << 7 | ch << 3; f[30] = (byte)(asc >> 8); f[31] = (byte)asc; } return f;
    }
}
