// What LGD.dll does with a USB stick that has the file TlIyNDBVSFVTQkxPRw.dat in its root: it saves the logs to \UH\LOG. Same folders, file format, limits and times as in the driver.
// From start-up on, everything that is logged goes through three buffers, one per group of logs. A full buffer takes nothing more until it is written out, every 5 s, to one file per group:
//   LOG\DIR_STATUS.DAT: 48 bytes (5a, version, current folder, time, number of folders), then per folder 66 bytes (time, flags, why it was left, text)
//   LOG\000 to 019: DRVCLS.LG2 (drivers, system services), APL.LG2 (programs), SYSTEM.LG2 (the debug text, which on the unit the kernel leaves in memory).
//   *.LG2: 5a, write position, start of the data, number of names; the names, 34 bytes each; then the data, which starts again from the front when the file is full. Each piece is followed by
//   8 bytes: number of the log, 10, length. They come after the data because the files are read backwards from the write position.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
// The tables of Logdef.dll
sealed class Logdef {
    public readonly record struct Entry(int Number, string Name, uint Size, int Group);      // Number counts from 1; group 0 = never saved
    public readonly record struct Group(string Name, uint Max, uint Buffer);
    public readonly List<Entry> Files = new(); public readonly List<Group> Groups = new(); public string Version = "", Folder = ""; public int Folders; public uint Interval;
    readonly byte[] b; readonly long sec; readonly int n; readonly uint ib;
    uint U32(long o) => BitConverter.ToUInt32(b, (int)o);
    long Off(uint a) { uint rva = a - ib; for (int i = 0; i < n; i++) { long s = sec + 40 * i; uint v = U32(s + 12), r = U32(s + 16); if (rva >= v && rva - v < r) return U32(s + 20) + (rva - v); } return -1; }
    string Str(long o) { int e = (int)o; while (b[e] != 0) e++; return Encoding.Latin1.GetString(b, (int)o, e - (int)o); }
    string Wide(long o) { var s = new StringBuilder(); for (int c; (c = BitConverter.ToUInt16(b, (int)o)) != 0; o += 2) s.Append((char)c); return s.ToString(); }
    public Logdef(byte[] file) {
        b = file; long pe = U32(0x3c); sec = pe + 24 + BitConverter.ToUInt16(b, (int)pe + 20); n = BitConverter.ToUInt16(b, (int)pe + 6); ib = U32(pe + 52); long ex = Off(ib + U32(pe + 120)), names = Off(ib + U32(ex + 32)), ords = Off(ib + U32(ex + 36)), funcs = Off(ib + U32(ex + 28));
        var at = new Dictionary<string, long>(); for (uint i = 0; i < U32(ex + 24); i++) at[Str(Off(ib + U32(names + 4 * i)))] = Off(ib + U32(funcs + 4 * BitConverter.ToUInt16(b, (int)(ords + 2 * i))));
        for (long d = at["LogFileDefine"]; d + 24 <= b.Length; d += 24) { long a = Off(U32(d + 4)), e = Off(U32(d + 8)); if (a < 0 || e < 0) break; Files.Add(new(Files.Count + 1, Str(a) + "." + Str(e), U32(d + 12), (int)U32(d + 20))); }      // number, name, extension, size, -, group
        for (int i = 0; i < 3; i++) { long g = at["StorageInfo"] + 16 * i; Groups.Add(new(Wide(Off(U32(g))), U32(g + 4), U32(g + 8))); }
        Version = Wide(at["szLogdefVersion"]); Folder = Wide(at["szHddLogPath"]); Folders = (int)U32(at["dwNumSubDirs"]); Interval = U32(at["dwFlushInterval"]);
    }
}
static class LogDisk {
    const string Flag = "TlIyNDBVSFVTQkxPRw.dat"; const int Head = 48, Rec = 66; const uint TextRing = 0x7ffe0; const double GiveUp = 60000; static double until;
    static Logdef def; static MemoryStream[] rings; static bool[] full; static readonly StringBuilder text = new(); static bool searching, ready, found, opened, asked; static string seen;      // searching: the start-up search for a stick; ready: that search was successful
    static string Root(Kernel k) => Path.Combine(k.UsbRoot, def.Folder.Trim('\\')["UH\\".Length..]);
    public static void Start(Kernel k, Logdef d) { def = d; if (d == null) return; rings = d.Groups.Select(_ => new MemoryStream()).ToArray(); full = new bool[rings.Length]; searching = true; until = k.Now + GiveUp; Device.Later(k.Now + 2000, () => Search(k)); Device.Later(k.Now + def.Interval, () => Timer(k)); }
    public static void Reset() { def = null; text.Clear(); searching = ready = found = opened = asked = false; seen = null; }
    // The debug text. When too much comes at once, the oldest is lost.
    public static void Say(string s) { text.Append(s); if (text.Length > 2 * TextRing) text.Remove(0, text.Length - (int)TextRing); }
    // One write to a log. sought: where the program last moved to; small writes near the front only update a log's own header and are left out, as in the driver.
    public static void Add(Logdef.Entry f, byte[] data, long sought) {
        if (def == null || f.Group == 0 || f.Group > rings.Length || data.Length == 0 || sought < 32 && data.Length <= 32) return; int g = f.Group - 1; var r = rings[g];
        if (full[g] || r.Length + data.Length + 8 > def.Groups[g].Buffer - 1) { full[g] = true; return; }
        r.Write(data); r.Write(Mark(f.Number, 10, data.Length));
    }
    static byte[] Mark(int number, int kind, int length) { var m = new byte[8]; BitConverter.TryWriteBytes(m, (ushort)number); BitConverter.TryWriteBytes(m.AsSpan(2), (ushort)kind); BitConverter.TryWriteBytes(m.AsSpan(4), length); return m; }

    // ---- finding the stick ----
    static bool HasFlag(Kernel k) { try { return Directory.EnumerateFiles(k.UsbRoot).Any(f => Path.GetFileName(f).Contains(Flag, StringComparison.Ordinal)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return false; } }
    // The start-up thread looks every 2 s, 30 times. The first stick it sees decides. Only after this search can programs ask for a new folder.
    static void Search(Kernel k) {
        if (!searching) return; if (k.LogStick == null) { if (k.Now < until) Device.Later(k.Now + 2000, () => Search(k)); else searching = false; return; }
        searching = false; if (!HasFlag(k)) return; found = true; seen = k.LogStick; if (!Guard(k, () => { if (!Open(k)) return; Append(k, 2, Mark(1, 1, 0)); FlushText(k); ready = true; })) return;      // the mark of kind 1 = the unit was started here
    }
    // Another thread is told about sticks that come and go.
    static void Watch(Kernel k) { if (searching || seen == k.LogStick) return; seen = k.LogStick; opened = false; string now = seen; Device.Later(k.Now + 2000, () => { if (now == k.LogStick) found = now != null && HasFlag(k); }); }
    static void Timer(Kernel k) { Watch(k); if (found && k.LogStick != null) Flush(k); Device.Later(k.Now + def.Interval, () => Timer(k)); }
    static bool Flush(Kernel k) {
        return Guard(k, () => {
            if (!opened || !File.Exists(Path.Combine(Root(k), "DIR_STATUS.DAT"))) { Open(k); return; }      // the driver writes the data itself the next time
            FlushText(k); for (int g = 0; g < rings.Length; g++) if (rings[g].Length > 0) { Append(k, g, rings[g].ToArray()); rings[g].SetLength(0); full[g] = false; }
        });
    }
    static bool Guard(Kernel k, Action a) {
        if (k.LogStick == null) return false;
        if (!k.StickWritable) { if (!asked) k.Log("LGD1: the stick asks for the logs, but the unit may only read it"); asked = true; return false; }
        try { a(); return opened; } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { k.Log("!! LGD1: cannot write the logs: " + x.Message); opened = false; return false; }
    }
    static void FlushText(Kernel k) { if (text.Length == 0) return; int n = (int)Math.Min(text.Length, TextRing); var b = Encoding.Latin1.GetBytes(text.ToString(text.Length - n, n)); text.Clear(); Append(k, 2, b); Append(k, 2, Mark(1, 10, n)); }

    // ---- folders ----
    static byte[] Time(Kernel k) { var t = k.LocalClock; var b = new byte[16]; ushort[] v = { (ushort)t.Year, (ushort)t.Month, (ushort)t.DayOfWeek, (ushort)t.Day, (ushort)t.Hour, (ushort)t.Minute, (ushort)t.Second, (ushort)t.Millisecond }; Buffer.BlockCopy(v, 0, b, 0, 16); return b; }
    static byte[] Status(Kernel k) => File.ReadAllBytes(Path.Combine(Root(k), "DIR_STATUS.DAT"));
    static void Save(Kernel k, byte[] s) { Time(k).CopyTo(s, 28); File.WriteAllBytes(Path.Combine(Root(k), "DIR_STATUS.DAT"), s); }
    static string Current(byte[] s) => Encoding.Unicode.GetString(s, 20, 6);
    static void Note(Kernel k, byte[] s, string folder, byte clear, byte why, byte[] words = null) { int at = Head + Rec * int.Parse(folder); Time(k).CopyTo(s, at); s[at + 16] &= (byte)~clear; if (why != 0) { s[at + 17] = why; } if (words != null) { Array.Clear(s, at + 18, 48); words.CopyTo(s, at + 18); } }
    static bool Room(Kernel k) { long need = 2 * (def.Groups.Sum(g => (long)g.Max) + def.Folders * Rec + Head); long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(k.UsbRoot))).AvailableFreeSpace; if (free >= need) return true; k.Log($"!! LGD1: the driver wants {need >> 20} MB free on the stick, there are {free >> 20}: no logs"); return false; }
    // Goes on in the current folder of the stick, or in the next one if the stick comes from another version of the driver.
    static bool Open(Kernel k) {
        opened = false; if (!Room(k)) return false; Directory.CreateDirectory(Root(k)); string st = Path.Combine(Root(k), "DIR_STATUS.DAT"); byte[] s = File.Exists(st) ? File.ReadAllBytes(st) : Array.Empty<byte>(); byte[] ver = Encoding.Unicode.GetBytes(def.Version + "\0");
        bool good = s.Length == Head + Rec * def.Folders && s[0] == 0x5a && BitConverter.ToInt32(s, 44) == def.Folders && int.TryParse(Current(s), out int c) && c >= 0 && c < def.Folders, other = good && !s.AsSpan(2, ver.Length).SequenceEqual(ver);
        if (!good) { s = new byte[Head + Rec * def.Folders]; s[0] = 0x5a; ver.CopyTo(s, 2); Encoding.Unicode.GetBytes("000").CopyTo(s, 20); BitConverter.TryWriteBytes(s.AsSpan(44), def.Folders); }
        opened = true; if (other) { ver.CopyTo(s, 2); Save(k, s); return Next(k, 2, null); }
        string f = Current(s); Directory.CreateDirectory(Path.Combine(Root(k), f)); Note(k, s, f, 6, 0); Save(k, s); foreach (var g in def.Groups) Append(k, def.Groups.IndexOf(g), Array.Empty<byte>()); k.Log($"LGD1: logs go to {def.Folder}\\{f} on the stick"); return true;
    }
    // The next folder that is not locked (flag 1); its old files are deleted. why: 2 = other version, 4 = a program asked, with a text.
    static bool Next(Kernel k, byte why, byte[] words) {
        byte[] s = Status(k); string old = Current(s); int c = int.Parse(old), f = c; do f = (f + 1) % def.Folders; while (f != c && (s[Head + Rec * f + 16] & 1) != 0); if (f == c) { k.Log("LGD1: all log folders are locked"); return false; }
        string name = f.ToString("000"), dir = Path.Combine(Root(k), name); Directory.CreateDirectory(dir); foreach (var g in def.Groups) File.Delete(Path.Combine(dir, g.Name));
        Note(k, s, name, 6, 0); Note(k, s, old, 0, why, words); Encoding.Unicode.GetBytes(name).CopyTo(s, 20); Save(k, s); foreach (var g in def.Groups) Append(k, def.Groups.IndexOf(g), Array.Empty<byte>()); k.Log($"LGD1: logs go to {def.Folder}\\{name} on the stick"); return true;
    }
    // Ioctl 1 and 2: write everything out now / and go on in a new folder. Returns the folder that was left, or null when the start-up search did not find a stick.
    public static bool FlushNow(Kernel k) => ready && found && Flush(k);
    public static string NewFolder(Kernel k, byte[] words) { if (!FlushNow(k)) return null; string old = null; Guard(k, () => { string was = Current(Status(k)); if (Next(k, 4, words)) old = was; }); return old; }

    // ---- the files ----
    static void Append(Kernel k, int g, byte[] data) {
        var group = def.Groups[g]; using var f = new FileStream(Path.Combine(Root(k), Current(Status(k)), group.Name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); var h = new byte[13];
        if (f.Read(h) < 13 || h[0] != 0x5a || At(h) < BitConverter.ToUInt32(h, 5) || At(h) > group.Max) h = Begin(f, g); if (data.Length == 0) return;
        uint at = At(h), first = (uint)Math.Min(data.Length, group.Max - at); f.Position = at; f.Write(data, 0, (int)first); if (first < data.Length) { f.Position = BitConverter.ToUInt32(h, 5); f.Write(data, (int)first, data.Length - (int)first); }
        BitConverter.TryWriteBytes(h.AsSpan(1), (uint)f.Position); f.Position = 0; f.Write(h);
        static uint At(byte[] h) => BitConverter.ToUInt32(h, 1);
    }
    static byte[] Begin(FileStream f, int g) {
        var names = def.Files.Where(e => e.Group == g + 1).Select(e => (e.Number, e.Name)).Append((Number: 0, Name: def.Groups[g].Name.Split('.')[0] + ".OFL")).ToList(); var h = new byte[13]; uint start = (uint)(13 + 34 * names.Count);
        h[0] = 0x5a; BitConverter.TryWriteBytes(h.AsSpan(1), start); BitConverter.TryWriteBytes(h.AsSpan(5), start); BitConverter.TryWriteBytes(h.AsSpan(9), names.Count); f.SetLength(0); f.Write(h);
        foreach (var (number, name) in names) { var e = new byte[34]; BitConverter.TryWriteBytes(e, (ushort)number); Encoding.Latin1.GetBytes(name).CopyTo(e, 2); f.Write(e); } return h;
    }
}
unsafe partial class Kernel {
    public string LogStick => folderThere ? usbRoot : null; public bool StickWritable => usbWrite; public DateTime LocalClock => Convert1(Clock, true);
}
