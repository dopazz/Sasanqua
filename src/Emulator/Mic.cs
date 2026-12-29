// Sound input: stands in for the unit's microphone driver. A program opens it, hands over empty buffers and gets each one back when it is full.
// The samples come from the PC's microphone (window) or, in scripted runs, are a made-up tone (option mic=<level 0-100>[,<from screen ms>,<to screen ms>]) or a recording (mic=<file.wav>,<screen ms>: 16 bits, one channel); otherwise it is silent.
using System;
using System.Linq;
using System.Text;
unsafe partial class Kernel {
    public Func<int, int, short[]> OnMic;      // (rate, samples wanted) -> one channel
    public Action<int> OnMicUse;               // recording starts at this rate; 0 = it has ended
    const uint InOpened = 0x3be, InClosed = 0x3bf, InData = 0x3c0; public static readonly string[] MicNames = { "Voice Input" };      // programs look for this name; the unit also has "BT Input" and "BD DVD Input"
    double tone; short[] said; int saidRate;
    short[] MicSamples(int rate, int n) {
        if (OnMic != null) return OnMic(rate, n); var s = new short[n]; if (Opts.FirstOrDefault(x => x.StartsWith("mic=")) is not string o) return s;
        if (o.Contains(".wav,", StringComparison.OrdinalIgnoreCase)) {
            int cut = o.LastIndexOf(','); if (said == null) { var f = System.IO.File.ReadAllBytes(o[4..cut]); int at = 12; saidRate = BitConverter.ToInt32(f, 24); while (Encoding.ASCII.GetString(f, at, 4) != "data") at += 8 + BitConverter.ToInt32(f, at + 4); said = new short[Math.Min(BitConverter.ToInt32(f, at + 4), f.Length - at - 8) / 2]; Buffer.BlockCopy(f, at + 8, said, 0, said.Length * 2); }
            double first = (Now - 5000 - double.Parse(o[(cut + 1)..])) * rate / 1000 - n; for (int i = 0; i < n; i++) { long q = (long)((first + i) * saidRate / rate); if (first + i >= 0 && q < said.Length) s[i] = said[q]; } return s;
        }
        var v = o[4..].Split(',').Select(double.Parse).ToArray(); if (v.Length > 2 && (Now - 5000 < v[1] || Now - 5000 > v[2])) return s;
        for (int i = 0; i < n; i++) { tone += 2 * Math.PI * 1000 / rate; s[i] = (short)(Math.Sin(tone) * v[0] / 100 * 32767); } return s;
    }
    // The buffer in front is filled bit by bit, as the unit's hardware does: the self-check hands over one buffer of 6 seconds and reads along while it fills.
    const double MicStep = 20;      // ms
    void MicRun(WaveOut w) {
        int g = ++w.Gen; w.HeadEnd = Now; void Go() { if (g != w.Gen || w.Closed || w.P.Dead) return; MicFill(w); Device.Later(Now + MicStep, Go); } Device.Later(Now + MicStep, Go);
    }
    void MicFill(WaveOut w) {
        int size = w.Channels * w.Bits / 8, due = (int)((Now - w.HeadEnd) * w.Rate / 1000); if (due <= 0) return; w.HeadEnd += due * 1000.0 / w.Rate; var s = MicSamples(w.Rate, due); var b = new byte[due * size];
        for (int i = 0; i < due; i++) for (int ch = 0; ch < w.Channels; ch++) if (w.Bits == 8) b[i * size + ch] = (byte)((s[i] >> 8) + 128); else BitConverter.TryWriteBytes(b.AsSpan(i * size + ch * 2), s[i]);
        for (int at = 0; at < b.Length && w.Q.Count > 0;) {      // what has no buffer to go to is lost
            var (hdr, n) = w.Q.Peek(); int part = Math.Min(n - w.Filled, b.Length - at); var piece = b[at..(at + part)]; In(w.P, () => Write(Cpu.R32(hdr) + (uint)w.Filled, piece)); w.Filled += part; at += part; if (w.Filled == n) MicGive(w);
        }
    }
    void MicGive(WaveOut w) {
        var (hdr, _) = w.Q.Dequeue(); int n = w.Filled; w.Filled = 0; if (w.P.Dead) return; In(w.P, () => { Cpu.W32(hdr + 8, (uint)n); Cpu.W32(hdr + 16, Cpu.R32(hdr + 16) & ~InQueue | Done); }); Tell(w, InData, hdr);
    }
    void AddMic() {
        var c = Cpu; void On(string n, Func<WaveOut, uint> f) => Hook(n, () => { var w = Obj<WaveOut>(c.R[4]); Ret(w == null || w.Closed || !w.Mic ? 5 : f(w)); });
        Hook("waveInGetNumDevs", () => Ret((uint)MicNames.Length));
        Hook("waveInGetDevCaps", () => { var b = new byte[80]; b[0] = b[2] = 1; b[5] = 1; Encoding.Unicode.GetBytes(MicNames[0]).CopyTo(b, 8); b[72] = 0xff; b[73] = 0x0f; b[76] = 2; Write(c.R[5], b.AsSpan(0, (int)Math.Min(c.R[6], 80))); Ret(0); });
        Hook("waveInOpen", () => {
            uint ph = c.R[4], dev = c.R[5], fmt = c.R[6], target = c.R[7], inst = Arg(4), fl = Arg(5); if (dev == 0xffffffff) dev = 0; if (dev >= MicNames.Length) { Log($"microphone: no input {dev}"); Ret(2); return; }
            var f = Read(fmt, 16); int tag = f[0] | f[1] << 8, ch = f[2], rate = BitConverter.ToInt32(f, 4), bits = f[14]; string what = $"input {dev}, format {tag}, {rate} Hz, {ch} channel(s), {bits} bits, flags {fl:x}";
            if (tag != 1 || ch is < 1 or > 8 || bits is not (8 or 16) || rate is < 4000 or > 192000) { Log("microphone: refused " + what); Ret(32); return; } if ((fl & 1) != 0) { Ret(0); return; }
            var w = new WaveOut { Mic = true, Paused = true, Dev = (int)dev, Rate = rate, Channels = ch, Bits = bits, P = Cur.P, Instance = inst, Target = target, Kind = fl & 0x70000, Label = "microphone", Msgs = (fl & 0x70000) == 0x60000 ? Obj<QEnd>(target)?.Q : null };
            w.Handle = NewH(w); if (ph != 0) c.W32(ph, w.Handle); Log($"microphone: {Cur.P.Exe} opened {what}"); Tell(w, InOpened, 0); Ret(0);
        });
        On("waveInPrepareHeader", w => { uint h = c.R[5]; c.W32(h + 16, c.R32(h + 16) | Prepared); return 0; });
        On("waveInUnprepareHeader", w => { uint h = c.R[5], fl = c.R32(h + 16); if ((fl & InQueue) != 0) return 33; c.W32(h + 16, fl & ~Prepared); return 0; });
        On("waveInAddBuffer", w => {
            uint h = c.R[5], fl = c.R32(h + 16); if ((fl & Prepared) == 0) return 34; if ((fl & InQueue) != 0) return 33; int size = w.Channels * w.Bits / 8, n = (int)c.R32(h + 4) / size * size; if (n <= 0) return 11;
            c.W32(h + 8, 0); c.W32(h + 16, fl & ~Done | InQueue); w.Q.Enqueue((h, n)); return 0;
        });
        On("waveInStart", w => { if (w.Paused) { w.Paused = false; Log("microphone: recording"); OnMicUse?.Invoke(w.Rate); MicRun(w); } return 0; });
        On("waveInStop", w => { if (!w.Paused) { MicFill(w); w.Paused = true; w.Gen++; OnMicUse?.Invoke(0); Log("microphone: stopped"); if (w.Q.Count > 0) MicGive(w); } return 0; });
        On("waveInReset", w => { if (!w.Paused) OnMicUse?.Invoke(0); w.Gen++; w.Paused = true; while (w.Q.Count > 0) MicGive(w); return 0; });
        On("waveInClose", w => { if (w.Q.Count > 0) return 33; Log("microphone: closed"); w.Closed = true; w.Gen++; Tell(w, InClosed, 0); return 0; });
        Hook("waveInMessage", () => { Log($"microphone: waveInMessage {c.R[4]:x} message {c.R[5]:x} {c.R[6]:x} {c.R[7]:x} from {Where(c.pr)}"); Ret(0); });
    }
}
