// Sound output: stands in for the unit's wave drivers (wavedev2, 3, 5 and wavedev_ho). Programs open one of four devices, hand over buffers of
// samples and are told when each has been played. Time is the emulator's own; the samples go to WAV files (scripted runs) or the PC speakers (window).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
class WaveOut : KObj {
    public int Dev, Rate, Channels, Bits, Gen, Filled; public Proc P; public uint Handle, Instance, Target, Kind; public bool Paused, Closed, Mic; public double HeadEnd, Left; public long Played; public string Label;
    public readonly Queue<(uint hdr, int n)> Q = new(); public double Ms(int n) => n * 1000.0 / (Rate * Channels * Bits / 8);
    public MsgQ Msgs; public Thr Caller; public readonly Queue<(uint msg, uint hdr)> Calls = new(); public bool Busy;      // for programs that want a function called
    FileStream file; string path;
    public void Save(string folder, double ms, byte[] b) {
        if (file == null) { path = Path.Combine(folder, $"sound_{ms:f0}ms_{Label.Replace(' ', '_')}.wav"); for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"sound_{ms:f0}ms_{Label.Replace(' ', '_')}_{i}.wav"); file = File.Create(path); file.Write(new byte[44]); }
        file.Write(b);
    }
    public void EndFile() {
        if (file == null) return; int n = (int)file.Length - 44; file.Position = 0; using (var w = new BinaryWriter(file)) { w.Write("RIFF"u8); w.Write(n + 36); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)Channels); w.Write(Rate); w.Write(Rate * Channels * Bits / 8); w.Write((short)(Channels * Bits / 8)); w.Write((short)Bits); w.Write("data"u8); w.Write(n); } file = null;
    }
}
unsafe partial class Kernel {
    public static readonly string[] WaveNames = { "RG Output", "Compress Audio Output", "BT Output", "Voice Output" };      // route guidance, music (quartz.dll uses number 1), Bluetooth, voice
    public string SoundFolder; public Action<WaveOut, byte[]> OnSound; public Action<WaveOut> OnSilence; public Action<WaveOut, bool> OnPause;      // set by the scripted run or by the window
    readonly List<WaveOut> waves = new();
    public void EndSound() { foreach (var w in waves) w.EndFile(); }
    void In(Proc p, Action a) { var old = curP; Switch(p); try { a(); } finally { if (old != null) Switch(old); } }

    const uint Done = 1, Prepared = 2, InQueue = 16, Opened = 0x3bb, ClosedMsg = 0x3bc, DoneMsg = 0x3bd;
    void Tell(WaveOut w, uint msg, uint hdr) {
        switch (w.Kind) {
            case 0x50000: if (Obj<Evt>(w.Target) is Evt e) e.Set = true; break;
            case 0x20000: Threads.FirstOrDefault(t => t.Id == w.Target)?.Msgs.Enqueue(new(msg, w.Handle, hdr)); break;
            case 0x60000: if (w.Msgs != null) { var b = new byte[20]; BitConverter.TryWriteBytes(b, msg); BitConverter.TryWriteBytes(b.AsSpan(4), w.Handle); BitConverter.TryWriteBytes(b.AsSpan(8), w.Instance); BitConverter.TryWriteBytes(b.AsSpan(12), hdr); w.Msgs.Q.Enqueue(b); } break;      // a Windows CE message queue (quartz.dll)
            case 0x30000: w.Calls.Enqueue((msg, hdr)); NextCall(w); break;
        }
    }
    // Function callbacks run one after another on a thread of their own, as on the unit.
    void NextCall(WaveOut w) {
        if (w.Busy || w.Calls.Count == 0 || w.P.Dead) return; var (msg, hdr) = w.Calls.Dequeue(); w.Busy = true;
        w.Caller ??= NewThread(w.P, w.Target, 0x20000, Array.Empty<uint>(), true, "sound callback"); var t = w.Caller; t.Prio = 248;
        In(w.P, () => Cpu.W32(t.C.R[15] + 16, 0));
        Nest(t, t.C.Clone(), new Queue<uint[]>(new[] { new[] { w.Target, w.Handle, msg, w.Instance, hdr } }), _ => { w.Busy = false; t.Suspend = 1; t.St = TState.Suspended; Cpu.Stop = true; Device.Later(Now, () => NextCall(w)); });
        t.Suspend = 0; t.St = TState.Ready;
    }
    void Head(WaveOut w, double ms) { int g = ++w.Gen; w.HeadEnd = Now + ms; Device.Later(w.HeadEnd, () => { if (g == w.Gen) Finish(w); }); }
    void Finish(WaveOut w) {
        double at = w.HeadEnd; var (hdr, n) = w.Q.Dequeue(); w.Played += n; Return(w, hdr);
        if (w.Q.Count > 0) Head(w, Math.Max(0, w.Ms(w.Q.Peek().n) - (Now - at)));      // stay on time although events come a little late
    }
    void Return(WaveOut w, uint hdr) { if (w.P.Dead) return; In(w.P, () => Cpu.W32(hdr + 16, Cpu.R32(hdr + 16) & ~InQueue | Done)); Tell(w, DoneMsg, hdr); }
    void AddWave() {
        var c = Cpu; WaveOut W() => Obj<WaveOut>(c.R[4]) is WaveOut w && !w.Closed ? w : null;
        void On(string n, Func<WaveOut, uint> f) => Hook(n, () => { var w = W(); Ret(w == null ? 5 : f(w)); });
        Hook("waveOutGetNumDevs", () => Ret((uint)WaveNames.Length));
        Hook("waveOutGetDevCaps", () => {
            uint d = c.R[4], p = c.R[5], n = c.R[6]; if (d == 0xffffffff) d = 1; else if (Obj<WaveOut>(d) is WaveOut w) d = (uint)w.Dev; if (d >= WaveNames.Length) { Ret(2); return; }
            var b = new byte[84]; b[0] = b[2] = 1; b[5] = 1; Encoding.Unicode.GetBytes(WaveNames[d]).CopyTo(b, 8); b[72] = 0xff; b[73] = 0x0f; b[76] = 2; b[80] = 0x0c; Write(p, b.AsSpan(0, (int)Math.Min(n, 84))); Ret(0);
        });
        Hook("waveOutOpen", () => {
            uint ph = c.R[4], dev = c.R[5], fmt = c.R[6], target = c.R[7], inst = Arg(4), fl = Arg(5); if (dev == 0xffffffff) dev = 1; if (dev >= WaveNames.Length) { Ret(2); return; }
            var f = Read(fmt, 16); int tag = f[0] | f[1] << 8, ch = f[2], rate = BitConverter.ToInt32(f, 4), bits = f[14]; string what = $"\"{WaveNames[dev]}\" format {tag}, {rate} Hz, {ch} channel(s), {bits} bits, flags {fl:x}";
            bool ok = tag == 1 && ch is >= 1 and <= 8 && bits is 8 or 16 && rate is >= 4000 and <= 192000; if (!ok) { Log("sound: refused " + what); Ret(32); return; } if ((fl & 1) != 0) { Ret(0); return; }
            var w = new WaveOut { Dev = (int)dev, Rate = rate, Channels = ch, Bits = bits, P = Cur.P, Instance = inst, Target = target, Kind = fl & 0x70000, Label = WaveNames[dev], Msgs = (fl & 0x70000) == 0x60000 ? Obj<QEnd>(target)?.Q : null }; w.Handle = NewH(w); waves.Add(w); if (ph != 0) c.W32(ph, w.Handle);
            Log($"sound: {Cur.P.Exe} opened {what}"); Tell(w, Opened, 0); Ret(0);
        });
        On("waveOutPrepareHeader", w => { uint h = c.R[5]; c.W32(h + 16, c.R32(h + 16) | Prepared); return 0; });
        On("waveOutUnprepareHeader", w => { uint h = c.R[5], fl = c.R32(h + 16); if ((fl & InQueue) != 0) return 33; c.W32(h + 16, fl & ~Prepared); return 0; });
        On("waveOutWrite", w => {
            uint h = c.R[5], fl = c.R32(h + 16); if ((fl & Prepared) == 0) return 34; if ((fl & InQueue) != 0) return 33; int n = (int)c.R32(h + 4); var b = Read(c.R32(h), (uint)n); c.W32(h + 16, fl & ~Done | InQueue);
            if (w.Q.Count == 0) { if (w.Played == 0) Log($"sound: \"{w.Label}\" starts"); if (w.Paused) w.Left = w.Ms(n); }
            w.Q.Enqueue((h, n)); if (w.Q.Count == 1 && !w.Paused) Head(w, w.Ms(n)); if (SoundFolder != null) w.Save(SoundFolder, Now - 5000, b); OnSound?.Invoke(w, b); return 0;
        });
        On("waveOutPause", w => { if (!w.Paused) { w.Paused = true; w.Gen++; if (w.Q.Count > 0) w.Left = Math.Max(0, w.HeadEnd - Now); OnPause?.Invoke(w, true); } return 0; });
        On("waveOutRestart", w => { if (w.Paused) { w.Paused = false; if (w.Q.Count > 0) Head(w, w.Left); OnPause?.Invoke(w, false); } return 0; });
        On("waveOutReset", w => { w.Gen++; w.Paused = false; w.Played = 0; OnSilence?.Invoke(w); while (w.Q.Count > 0) Return(w, w.Q.Dequeue().hdr); return 0; });
        On("waveOutClose", w => { if (w.Q.Count > 0) return 33; Log($"sound: \"{w.Label}\" closed after {w.Ms((int)Math.Min(w.Played, int.MaxValue)):f0} ms"); w.Closed = true; w.EndFile(); waves.Remove(w); Tell(w, ClosedMsg, 0); return 0; });
        On("waveOutGetPosition", w => {
            uint p = c.R[5]; long pos = w.Played; if (w.Q.Count > 0) { double left = w.Paused ? w.Left : Math.Max(0, w.HeadEnd - Now); int n = w.Q.Peek().n; pos += Math.Max(0, n - (long)(left * n / Math.Max(0.001, w.Ms(n)))); }
            int frame = w.Channels * w.Bits / 8; pos -= pos % frame; switch (c.R32(p)) { case 1: c.W32(p + 4, (uint)(pos * 1000 / frame / w.Rate)); break; case 2: c.W32(p + 4, (uint)(pos / frame)); break; default: c.W32(p, 4); c.W32(p + 4, (uint)pos); break; } return 0;
        });
        On("waveOutGetID", w => { c.W32(c.R[5], (uint)w.Dev); return 0; });
        Hook("waveOutGetVolume", () => { c.W32(c.R[5], 0xffffffff); Ret(0); }); Hook("waveOutSetVolume waveOutSetPlaybackRate waveOutBreakLoop", () => Ret(0));
        Hook("waveOutMessage", () => { Log($"sound: waveOutMessage {c.R[4]:x} message {c.R[5]:x} {c.R[6]:x} {c.R[7]:x}"); Ret(0); });
    }
}
