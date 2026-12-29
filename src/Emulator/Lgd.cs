// LGD1:, the log driver (LGD.dll). A program names a log file and gets its fixed size back; the sizes are in Logdef.dll, export LogFileDefine.
// Size 0 means "no such log", and CarPlay.exe refuses to start without its own. The logs are kept in memory, so any program can read them back. LogDisk.cs saves them to a USB stick that asks for it.
// Option "logfiles" keeps what the programs write, in <output folder>/logs.
using System;
using System.Collections.Generic;
using System.IO;
unsafe class Lgd : Device {
    static Dictionary<string, Logdef.Entry> table; static readonly Dictionary<string, FileStream> kept = new(StringComparer.OrdinalIgnoreCase); static readonly Dictionary<string, byte[]> held = new(StringComparer.OrdinalIgnoreCase);
    byte[] mem; Logdef.Entry log; long at, sought;      // one object for each time the driver is opened; sought: the last seek, writing does not move it
    public static void Reset(Kernel k) {
        held.Clear(); foreach (var f in kept.Values) f.Dispose(); kept.Clear(); LogDisk.Reset(); table = new(StringComparer.OrdinalIgnoreCase); byte[] sizes = k.Fw.Rom("Logdef.dll"); if (sizes == null) { k.Log("!! LGD1: no Logdef.dll, so no log files"); return; }
        try { var d = new Logdef(sizes); foreach (var e in d.Files) table[e.Name] = e; LogDisk.Start(k, d); } catch (Exception x) when (x is IOException or IndexOutOfRangeException or ArgumentException or KeyNotFoundException) { k.Log("!! LGD1: cannot read Logdef.dll: " + x.Message); }
    }
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        if (code == 0 && ib != 0) {
            string n = k.WStr(ib, (int)il).TrimEnd('\0'); bool known = table.TryGetValue(n, out log); at = sought = 0; mem = null; if (known && !held.TryGetValue(n, out mem)) held[n] = mem = new byte[log.Size];      // the length counts characters, not bytes
            k.Log($"LGD1: log file {n}: {(known ? log.Size + " bytes" : "not in the table")}"); if (ob != 0 && ol >= 4) k.Cpu.W32(ob, log.Size); if (pr != 0) k.Cpu.W32(pr, 4); k.Ret(1);
        } else if (code == 12 && ib != 0) {      // several writes at once: position, length, address
            for (uint i = 0; i < il / 12; i++) { at = sought = k.Cpu.R32(ib + 12 * i); Store(k, k.Read(k.Cpu.R32(ib + 12 * i + 8), k.Cpu.R32(ib + 12 * i + 4))); } if (pr != 0) k.Cpu.W32(pr, 0); k.Ret(1);
        } else if (code == 1 && ob != 0 && ol >= 4) {      // write everything to the stick now
            if (!LogDisk.FlushNow(k)) { k.Fail(1011); return; } k.Cpu.W32(ob, 0); if (pr != 0) k.Cpu.W32(pr, 4); k.Ret(1);
        } else if (code == 2 && ib != 0 && il <= 48 && ob != 0 && ol == 12) {      // go on in a new folder
            var words = new byte[48]; k.Read(ib, il).CopyTo(words, 0); int end = Array.IndexOf(words, (byte)0); if (end >= 0) Array.Clear(words, end, 48 - end); string old = LogDisk.NewFolder(k, words); k.Log($"LGD1: new log folder: {(old == null ? "refused, no stick with the flag file was in during the first minute" : "left " + old)}"); if (old == null) { k.Fail(1011); return; }
            k.Fill(ob, 0, 12); k.PutW(ob + 4, old); if (pr != 0) k.Cpu.W32(pr, 12); k.Ret(1);
        } else base.Ioctl(k, dev, code, ib, il, ob, ol, pr);
    }
    public override void Seek(Kernel k, int by, uint how) { sought = how == 0 ? by : how == 1 ? sought + by : 0x10000; at = how == 1 ? at + by : sought; k.Ret(0); }      // as in the driver, 0 is the answer
    public override void Read(Kernel k, uint buf, uint n, uint pr) { k.Fill(buf, 0, n); if (mem != null && at >= 0 && at < mem.Length) k.Write(buf, mem.AsSpan((int)at, (int)Math.Min(n, mem.Length - at))); at += n; if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); }
    public override void Write(Kernel k, uint buf, uint n, uint pr) { if (n > 0 && buf != 0) Store(k, k.Read(buf, n)); if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); }
    void Store(Kernel k, byte[] data) {
        if (mem == null || at < 0 || data.Length == 0) return; LogDisk.Add(log, data, sought);
        if (k.Opts.Contains("logfiles")) { if (!kept.TryGetValue(log.Name, out var f)) { string d = Path.Combine(k.Out, "logs"); Directory.CreateDirectory(d); kept[log.Name] = f = new FileStream(Path.Combine(d, log.Name), FileMode.Create, FileAccess.Write, FileShare.Read, 0); } f.Position = at; f.Write(data); }
        if (at < mem.Length) data.AsSpan(0, (int)Math.Min(data.Length, mem.Length - at)).CopyTo(mem.AsSpan((int)at)); at += data.Length;
    }
}
