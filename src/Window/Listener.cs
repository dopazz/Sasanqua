// The PC's microphone (the Windows default input) for the unit. It is open only while a program of the unit is recording; the sound goes nowhere else and is not kept.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
unsafe class Listener : IDisposable {
    const int Count = 8, Parts = 50, Most = 5;      // 8 blocks of 1/50 second; at most 1/5 second waits here, older sound is dropped
    readonly Queue<short> got = new(); readonly AutoResetEvent full = new(false); readonly int rate; readonly Thread thread; volatile bool stop; public volatile string Problem;
    public Listener(int rate) { this.rate = rate; thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; thread.Start(); }
    public short[] Take(int n) { var s = new short[n]; lock (got) { int have = Math.Min(n, got.Count); for (int i = n - have; i < n; i++) s[i] = got.Dequeue(); } return s; }      // silence where nothing has come in yet
    void Run() {
        var f = new Format { tag = 1, ch = 1, rate = rate, avg = rate * 2, align = 2, bits = 16 }; int e = waveInOpen(out nint h, uint.MaxValue, ref f, full.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000);
        if (e != 0) { Problem = e is 2 or 6 ? "this PC has no microphone" : $"the PC's microphone cannot be opened (Windows error {e})"; return; }
        int block = rate / Parts, size = sizeof(Header); var mem = Marshal.AllocHGlobal(Count * (block * 2 + size)); var hd = (Header*)mem; var data = (short*)(hd + Count);
        for (int i = 0; i < Count; i++) { hd[i] = new Header { data = (nint)(data + i * block), length = block * 2 }; waveInPrepareHeader(h, hd + i, size); waveInAddBuffer(h, hd + i, size); }
        if ((e = waveInStart(h)) != 0) Problem = $"the PC's microphone does not start (Windows error {e})";
        for (int i = 0; !stop; i = (i + 1) % Count) {
            while ((Volatile.Read(ref hd[i].flags) & 1) == 0 && !stop) full.WaitOne(50); if (stop) break;
            var d = (short*)hd[i].data; lock (got) { for (int k = 0; k < hd[i].recorded / 2; k++) got.Enqueue(d[k]); while (got.Count > rate / Most) got.Dequeue(); }
            hd[i].flags &= ~1u; if (waveInAddBuffer(h, hd + i, size) != 0) { Problem = "the PC's microphone was taken away"; break; }
        }
        waveInReset(h); for (int i = 0; i < Count; i++) waveInUnprepareHeader(h, hd + i, size); waveInClose(h); Marshal.FreeHGlobal(mem);
    }
    public void Dispose() { stop = true; full.Set(); thread.Join(1000); }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Format { public ushort tag, ch; public int rate, avg; public ushort align, bits, extra; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public nint data; public int length, recorded; public nint user; public uint flags, loops; public nint next, reserved; }
    [DllImport("winmm.dll")] static extern int waveInOpen(out nint h, uint dev, ref Format f, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(nint h, Header* p, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(nint h);
    [DllImport("winmm.dll")] static extern int waveInReset(nint h);
    [DllImport("winmm.dll")] static extern int waveInClose(nint h);
}
