// What the system says about itself when a program asks: processor, device texts, lists of processes and modules.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
unsafe partial class Kernel {
    // The unit's own nk.exe holds these texts (from d44 in it). A real unit has no answer for the maker (262) and says 600 for the clock.
    static readonly Dictionary<uint, string> device = new() { [258] = "Mitsubishi Electric Corp : HONDA14M", [259] = "CEBase" };
    void AddInfo() {
        var c = Cpu;
        Hook("KernelIoControl", () => {
            uint code = c.R[4], ib = c.R[5], il = c.R[6], ob = c.R[7], ol = Arg(4), pr = Arg(5); Log($"KernelIoControl {code:x}");
            if (code == 0x1010004 && ib != 0 && il == 4 && device.TryGetValue(c.R32(ib), out string s)) { uint n = 2 * (uint)s.Length + 2; if (pr != 0) c.W32(pr, n); if (ob == 0 || ol < n) { Fail(122); return; } PutW(ob, s); Ret(1); return; }
            if (code == 0x1010064 && ob != 0 && ol >= 0x240) { Fill(ob, 0, 0x240); c.W16(ob, 1); PutW(ob + 2, "SH-4A"); PutW(ob + 84, "SH7778"); PutW(ob + 366, "Mitsubishi Electric Corp."); c.W32(ob + 572, 600); if (pr != 0) c.W32(pr, 0x240); Ret(1); return; }
            if (code == 0x10110f0 && ob != 0 && ol >= 4) { c.W32(ob, Taking ? 3u : 1); Ret(1); return; }      // snapshot mode: 3 = take an image, 1 = started from one
            Fail(50);
        });
        Hook("GetSystemInfo", () => { uint p = c.R[4]; uint[] v = { 4, 4096, 0x10000, 0x7fffffff, 1, 1, 10005, 0x10000, 4 }; for (uint i = 0; i < 9; i++) c.W32(p + 4 * i, v[i]); });      // SH-4
        Hook("GetIdleTime", () => Ret(0xffffffff));      // not measured here
        Hook("GetStoreInformation", () => { c.W32(c.R[4], 212 << 10); c.W32(c.R[4] + 4, 84 << 10); Ret(1); });      // as on a real unit
        // The kernel's list, as toolhelp.dll reads it: numbers of processes and modules at 16 and 20, processes (234 hex bytes each) from 64 on, then modules (434 each)
        Hook("THCreateSnapshot", () => {
            uint what = c.R[4], pid = c.R[5]; var ps = (what & 2) != 0 ? Procs.Where(p => !p.Dead).ToList() : new(); var ms = new List<(Module m, uint id)>();
            if ((what & 8) != 0) foreach (var p in Procs) if (!p.Dead && ((what & 0x80000000) != 0 || p.Id == (pid == 0 ? Cur.P.Id : pid))) foreach (var m in p.Mods) if (!ms.Any(x => x.m.Name == m.Name && x.m.Base == m.Base)) ms.Add((m, p.Id));
            uint size = 64 + 0x234 * (uint)ps.Count + 0x434 * (uint)ms.Count, a = VAlloc(Cur.P, size), e = a + 64; Map(Cur.P, a, size); Fill(a, 0, size); c.W32(a + 16, (uint)ps.Count); c.W32(a + 20, (uint)ms.Count);
            foreach (var p in ps) { c.W32(e, 0x234); c.W32(e + 4, 1); c.W32(e + 8, p.Id); c.W32(e + 20, (uint)p.Threads.Count(t => t.St != TState.Dead)); c.W32(e + 28, 3); PutW(e + 36, p.Exe); c.W32(e + 556, p.Mods.Count > 0 ? p.Mods[0].Base : 0); e += 0x234; }
            foreach (var (m, id) in ms) { c.W32(e, 0x434); c.W32(e + 4, m.Base); c.W32(e + 8, id); c.W32(e + 12, 1); c.W32(e + 16, 1); c.W32(e + 20, m.Base); c.W32(e + 24, m.Size); c.W32(e + 28, m.Base); PutW(e + 32, m.Name); PutW(e + 552, "\\Windows\\" + m.Name); e += 0x434; }
            Ret(a);
        });
    }
}
