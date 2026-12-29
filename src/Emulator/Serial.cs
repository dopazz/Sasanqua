// The unit's debug serial port: SCIF at FFE42000, 57600 baud (66.67 MHz / 16 / 72), 8 data bits, no parity. Output only.
// The first lines come from the kernel's own start-up code: nk.exe runs on an otherwise empty SH-4 machine and writes them byte by byte to the port.
// After that the port carries the debug text of the programs, as the kernel would pass it on. The kernel itself and most drivers do not run here, so their lines are missing.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
sealed class Serial {
    const int Keep = 1 << 20; readonly object gate = new(); readonly StringBuilder recent = new(); readonly StreamWriter file; TcpListener door; readonly List<TcpClient> guests = new(); long total;
    public Serial(string path) { file = new StreamWriter(path, false, Encoding.Latin1); }
    public void Text(string s) {
        if (s.Length == 0) return; LogDisk.Say(s);      // the kernel also leaves this text in memory for the log driver
        lock (gate) {
            if (file.BaseStream == null) return; file.Write(s); recent.Append(s); total += s.Length; if (recent.Length > 2 * Keep) recent.Remove(0, recent.Length - Keep);
            if (guests.Count == 0) return; var b = Wire(s); for (int i = guests.Count - 1; i >= 0; i--) if (!Give(guests[i], b)) { guests[i].Dispose(); guests.RemoveAt(i); }
        }
    }
    // Text after position 'from' (counted from the start); moves it to the end.
    public string Since(ref long from) { lock (gate) { long first = total - recent.Length; int at = (int)(Math.Clamp(from, first, total) - first); from = total; return recent.ToString(at, recent.Length - at); } }
    public void Flush() { lock (gate) if (file.BaseStream != null) file.Flush(); }
    // Terminals want CR LF, the unit sends mostly LF alone.
    static byte[] Wire(string s) => Encoding.Latin1.GetBytes(s.Replace("\r\n", "\n").Replace("\n", "\r\n"));
    static bool Give(TcpClient c, byte[] b) { try { c.GetStream().Write(b); return true; } catch (Exception x) when (x is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { return false; } }
    // Lets a terminal program on this PC connect (PuTTY: "Raw", localhost, this port). It gets what was sent so far, then everything new.
    public void Listen(int port) {
        door = new TcpListener(IPAddress.Loopback, port); door.Start(); Accept();
        void Accept() => door.BeginAcceptTcpClient(r => { TcpClient c; try { c = door.EndAcceptTcpClient(r); } catch (Exception x) when (x is SocketException or ObjectDisposedException) { return; } c.SendTimeout = 200; lock (gate) if (Give(c, Wire(recent.ToString()))) guests.Add(c); else c.Dispose(); try { Accept(); } catch (Exception x) when (x is ObjectDisposedException or InvalidOperationException) { } }, null);
    }
    public void Close() { door?.Stop(); lock (gate) { foreach (var g in guests) g.Dispose(); guests.Clear(); file.Dispose(); } }

    // Runs the kernel's OEMInitDebugSerial and OEMInit. Returns what stopped it, or null.
    public unsafe string Start(Kernel k) {
        byte[] nk = k.Fw.Rom("nk.exe"); if (nk == null) return "nk.exe is missing"; var c = k.Cpu; var (oldPt, oldHost, oldTrace, oldOnTrace, oldSteps) = ((nint)c.Pt, c.Host, c.Trace, c.OnTrace, c.Steps); var old = new Ctx(); c.Save(old); c.Load(new Ctx());
        const uint InitSerial = 0x8be49118, Init = 0x8be4c0b0, SendByte = 0x8be48f1a, WriteString = 0x8be48f80, Globals = 0x89f02ecc, Status = 0xffe42010, Timer = 0xffd80018, Own = 0x00010000, Stack = 0x00030000, Done = Own, OemTable = 0x89f02584, Board = 0xb8000000, BoardCheck = 0x8be4c98e;
        if (nk.Length < 0x1be00 || BitConverter.ToUInt32(nk, BitConverter.ToInt32(nk, 60) + 52) != 0x8be40000) return "another version of nk.exe";
        var pt = (nint*)NativeMemory.AllocZeroed(1 << 20, 8); var pages = new List<nint>(); var line = new StringBuilder(); string end = null;
        nint Page(uint a) { if (pt[a >> 12] == 0) { nint p = (nint)NativeMemory.AlignedAlloc(4096, 4096); NativeMemory.Clear((void*)p, 4096); pages.Add(p); pt[a >> 12] = p; } return pt[a >> 12]; }
        void Load(uint a, int at, int n) { for (int i = 0; i < n; i++) { nint p = Page(a + (uint)i); ((byte*)p)[a + i & 0xfff] = nk[at + i]; } }
        try {
            c.Pt = pt; Load(0x8be41000, 0x400, 0x1a200); Load(0x89f02000, 0x1b200, 0xc00); Page(Status); Page(Timer); Page(0xfffd0000); Page(0xfffd8000); Page(0xffe70000); c.W32(0xffe70808, 0xc0000000) /* USB clock is ready */; for (uint a = 0; a < 0x8000; a += 4096) Page(Stack + a); Page(Own); Page(Own + 0x1000); Page(Own + 0x2000);
            // the kernel's function table: entry 2 is its print function, the others do nothing and say "done"
            c.W32(OemTable, Own + 0x1400); c.W32(Own + 0x1180, Own + 0x1800) /* list of interrupt priorities */; c.W32(Globals, Own + 0x1000); for (uint i = 0; i < 64; i++) { c.W32(Own + 0x1000 + 4 * i, Own + 0x10 + 4 * i); c.W16(Own + 0x10 + 4 * i, 0xfffd); c.W16(Own + 0x12 + 4 * i, i); } c.W16(Own, 0xfffd); c.W16(Own + 2, 99);
            bool done = false; c.Trace = new HashSet<uint> { SendByte, BoardCheck };
            c.OnTrace = at => { if (at == SendByte) line.Append((char)(byte)c.R[4]); else { c.W32(Board + 0x200, 0xffffffff); c.W32(Board + 0x300, 0xffffffff); } };      // StartWDT looks for the developers' debug board: a unit in a car has none, so nothing answers there
            c.Host = i => {
                if (i == 99) { done = true; c.Stop = true; return; }
                if (i != 2) { c.R[0] = 1; c.pc = c.pr; return; }
                uint f = c.R[4], v = c.R[5]; var s = new StringBuilder(); for (uint ch; s.Length < 500 && (ch = c.R16(f)) != 0; f += 2) s.Append((char)ch);
                string t = k.Format(s.ToString(), true, () => { uint x = c.R32(v); v += 4; return x; }); for (int n = 0; n <= t.Length && n < 1000; n++) c.W16(Own + 0x2000 + 2 * (uint)n, n < t.Length && n < 999 ? t[n] : 0u); c.R[4] = Own + 0x2000; c.pc = WriteString;
            };
            foreach (uint start in new[] { InitSerial, Init }) {
                done = false; c.Stop = false; c.pc = start; c.pr = Done; c.R[15] = Stack + 0x7f00; uint time = 0; int wild = 0; long limit = c.Steps + 40_000_000;
                while (!done && c.Steps < limit) {
                    c.W32(Timer, 0u - (time += 5000)); c.W16(Status, c.R16(Status) | 0x60); for (uint can = 0xfffd0840; can <= 0xfffd8840; can += 0x8000) c.W16(can + 2, c.R16(can) & 0x100u);      // timer runs, port is ready to send, CAN controllers stop and go as told
                    try { c.Run(200); } catch (GuestFault x) { if (x.Addr < 0x80000000 || ++wild > 5000) { end = $"{x.Message} at {c.CurPc:x}"; break; } Page(x.Addr); c.pc = c.CurPc; }      // hardware registers and memory: appear empty when first touched
                }
                if (!done) { end ??= $"it did not finish, last at {c.CurPc:x}"; break; }
            }
        } catch (Exception x) when (x is not OutOfMemoryException) { end = x.Message; }
        finally { c.Load(old); c.Pt = (nint*)oldPt; c.Host = oldHost; c.Trace = oldTrace; c.OnTrace = oldOnTrace; c.Steps = oldSteps; c.Stop = false; foreach (nint p in pages) NativeMemory.AlignedFree((void*)p); NativeMemory.Free(pt); }
        Text(line.ToString()); return end;
    }
}
