// Plays the unit's sound on the PC: mixes everything the programs have open to one 48 kHz stereo stream of the Windows default device.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
unsafe class Speaker : IDisposable {
    const int Rate = 48000, Block = 480, Count = 8, Start = Rate / 10, Most = Rate * 4;      // 10 ms blocks; a voice starts with 100 ms in hand and never holds more than 4 seconds (music is handed over more than a second ahead)
    class Voice { public readonly Queue<(float l, float r)> Q = new(); public bool On, Hold; public double Pos; public (float l, float r) Last; public long Touched; }
    readonly Dictionary<object, Voice> voices = new(); readonly AutoResetEvent free = new(false); readonly Thread thread; volatile bool stop;
    public Func<object, float> Gain = _ => 1; double beepLeft, beepAt, beepGain; const double BeepHz = 2000;
    public Speaker() { thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; thread.Start(); }
    public void Add(object key, byte[] b, int rate, int channels, int bits) {
        int size = channels * bits / 8, n = b.Length / size; float At(int i, int ch) { int o = i * size + ch * bits / 8; return bits == 8 ? (b[o] - 128) / 128f : BitConverter.ToInt16(b, o) / 32768f; }
        lock (voices) {
            if (!voices.TryGetValue(key, out var v)) voices[key] = v = new(); v.Touched = Environment.TickCount64; double step = (double)rate / Rate;
            for (int i = 0; i < n; i++) {
                var s = (l: At(i, 0), r: At(i, channels > 1 ? 1 : 0)); for (; v.Pos < 1; v.Pos += step) if (v.Q.Count < Most) { float t = (float)v.Pos; v.Q.Enqueue((v.Last.l + (s.l - v.Last.l) * t, v.Last.r + (s.r - v.Last.r) * t)); }
                v.Pos -= 1; v.Last = s;
            }
        }
    }
    public void Pause(object key, bool hold) { lock (voices) { if (!voices.TryGetValue(key, out var v)) voices[key] = v = new(); v.Hold = hold; v.Touched = Environment.TickCount64; } }
    public void Drop(object key) { lock (voices) voices.Remove(key); }
    public void Beep(double ms, int volume) { if (volume > 0) lock (voices) { beepLeft = ms * Rate / 1000; beepAt = 0; beepGain = 0.06 * volume; } }      // pitch and length are guesses
    void Mix(short* d) {
        lock (voices) {
            var mix = stackalloc float[Block * 2]; for (int i = 0; i < Block * 2; i++) mix[i] = 0; List<object> old = null; long now = Environment.TickCount64;
            foreach (var (key, v) in voices) {
                if (v.Hold) continue;
                if (!v.On && (v.Q.Count >= Start || v.Q.Count > 0 && now - v.Touched > 150)) v.On = true; if (!v.On) { if (now - v.Touched > 10000) (old ??= new()).Add(key); continue; }
                float g = Gain(key); for (int i = 0; i < Block; i++) { if (v.Q.Count == 0) { v.On = false; break; } var s = v.Q.Dequeue(); mix[2 * i] += s.l * g; mix[2 * i + 1] += s.r * g; }
            }
            if (old != null) foreach (var k in old) voices.Remove(k);
            for (int i = 0; i < Block && beepLeft > 0; i++, beepLeft--, beepAt++) { float s = (float)(Math.Sin(beepAt * 2 * Math.PI * BeepHz / Rate) * beepGain * Math.Min(1, Math.Min(beepAt, beepLeft) / 100)); mix[2 * i] += s; mix[2 * i + 1] += s; }
            for (int i = 0; i < Block * 2; i++) d[i] = (short)(Math.Clamp(mix[i], -1, 1) * 32767);
        }
    }
    void Run() {
        var f = new Format { tag = 1, ch = 2, rate = Rate, avg = Rate * 4, align = 4, bits = 16 }; if (waveOutOpen(out nint h, uint.MaxValue, ref f, free.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000) != 0) return;      // no sound card: stay silent
        int size = sizeof(Header); var mem = Marshal.AllocHGlobal(Count * (Block * 4 + size)); var hd = (Header*)mem; var data = (short*)(hd + Count);
        for (int i = 0; i < Count; i++) { hd[i] = new Header { data = (nint)(data + i * Block * 2), length = Block * 4 }; waveOutPrepareHeader(h, hd + i, size); hd[i].flags |= 1; }
        for (int i = 0; !stop; i = (i + 1) % Count) { while ((Volatile.Read(ref hd[i].flags) & 1) == 0 && !stop) free.WaitOne(50); if (stop) break; Mix((short*)hd[i].data); hd[i].flags &= ~1u; if (waveOutWrite(h, hd + i, size) != 0) { hd[i].flags |= 1; Thread.Sleep(10); } }
        waveOutReset(h); for (int i = 0; i < Count; i++) waveOutUnprepareHeader(h, hd + i, size); waveOutClose(h); Marshal.FreeHGlobal(mem);
    }
    public void Dispose() { stop = true; free.Set(); thread.Join(1000); }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Format { public ushort tag, ch; public int rate, avg; public ushort align, bits, extra; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public nint data; public int length, recorded; public nint user; public uint flags, loops; public nint next, reserved; }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out nint h, uint dev, ref Format f, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(nint h);
    [DllImport("winmm.dll")] static extern int waveOutClose(nint h);
}
