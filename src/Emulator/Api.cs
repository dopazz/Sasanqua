// coredll functions handled by the host. Everything not listed here runs as real guest code from the unit's coredll.dll.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

unsafe partial class Kernel {
    readonly List<Action> hooks = new(); readonly Dictionary<string, int> hookIdx = new(); readonly List<string> hookNames = new();
    readonly Dictionary<string, int> counts = new();
    void Hook(string names, Action a) { foreach (string n in names.Split(' ')) { hookIdx[n] = hooks.Count; hooks.Add(a); hookNames.Add(n); } }
    void HostCall(int i) {
        redirected = false;
        if ((i & 0x8000) != 0) { Log($"!! call to missing import {missing[i & 0x7fff]} from {Where(Cpu.pr)}"); Ret(0); Cpu.pc = Cpu.pr; return; }
        if (Opts.Contains("calls")) { string n = hookNames[i]; counts[n] = counts.GetValueOrDefault(n) + 1; }
        hooks[i](); if (!redirected) Cpu.pc = Cpu.pr;
    }
    public void PrintCounts() { foreach (var k in counts.OrderByDescending(x => x.Value).Take(40)) Console.WriteLine($"  {k.Value,10} {k.Key}"); }
    void Err(uint e) => Cur.LastError = e;
    public void Fail(uint e, uint r = 0) { Err(e); Ret(r); }
    static bool SInt(uint v) => (int)v < 0;

    // printf-style formatting; next() yields argument words
    public string Format(string f, bool wide, Func<uint> next) {
        var o = new StringBuilder();
        for (int i = 0; i < f.Length; i++) {
            if (f[i] != '%') { o.Append(f[i]); continue; }
            int j = i + 1; string fl = ""; while (j < f.Length && "-+ 0#".IndexOf(f[j]) >= 0) fl += f[j++];
            string w = ""; if (j < f.Length && f[j] == '*') { w = ((int)next()).ToString(); j++; } else while (j < f.Length && char.IsDigit(f[j])) w += f[j++];
            int prec = -1; if (j < f.Length && f[j] == '.') { j++; string p = ""; if (f[j] == '*') { p = ((int)next()).ToString(); j++; } else while (j < f.Length && char.IsDigit(f[j])) p += f[j++]; prec = p == "" ? 0 : int.Parse(p); }
            bool h = false, l = false, ll = false; while (j < f.Length) { if (f[j] == 'h') { h = true; j++; } else if (f[j] is 'l' or 'w') { if (l) ll = true; l = true; j++; } else if (f[j] == 'I' && j + 2 < f.Length && f[j + 1] == '6') { ll = true; j += 3; } else break; }
            if (j >= f.Length) break; char c = f[j]; string s; ulong v() => ll ? next() | (ulong)next() << 32 : next();
            string Num(string d) { if (prec > d.TrimStart('-').Length) d = (d.StartsWith('-') ? "-" : "") + d.TrimStart('-').PadLeft(prec, '0'); return d; }
            switch (c) {
                case '%': s = "%"; break;
                case 'd': case 'i': { ulong x = v(); long q = ll ? (long)x : (int)x; s = Num(q.ToString()); if (q >= 0 && fl.Contains('+')) s = "+" + s; break; }
                case 'u': s = Num(v().ToString()); break;
                case 'x': s = Num(v().ToString("x")); if (fl.Contains('#')) s = "0x" + s; break;
                case 'X': s = Num(v().ToString("X")); if (fl.Contains('#')) s = "0x" + s; break;
                case 'o': s = Convert.ToString((long)v(), 8); break;
                case 'p': s = next().ToString("X8"); break;
                case 'c': case 'C': s = ((char)(next() & 0xffff)).ToString(); break;
                case 's': case 'S': { uint a = next(); bool ws = h ? false : l ? true : c == 's' ? wide : !wide; try { s = a == 0 ? "(null)" : ws ? WStr(a, prec >= 0 ? prec : 4000) : AStr(a, prec >= 0 ? prec : 4000); } catch (GuestFault) { s = $"<bad {a:x}>"; } break; }
                case 'f': case 'g': case 'e': case 'G': case 'E': { ulong u = next(); u |= (ulong)next() << 32; double d = BitConverter.UInt64BitsToDouble(u); s = c == 'f' ? d.ToString("F" + (prec < 0 ? 6 : prec)) : d.ToString("G" + (prec <= 0 ? 6 : prec)); break; }
                default: s = "%" + c; break;
            }
            int width = w == "" ? 0 : int.Parse(w); if (width < 0) { fl += "-"; width = -width; }
            s = fl.Contains('-') ? s.PadRight(width) : fl.Contains('0') && "sScC".IndexOf(c) < 0 ? (s.StartsWith('-') ? "-" + s[1..].PadLeft(width - 1, '0') : s.PadLeft(width, '0')) : s.PadLeft(width);
            o.Append(s); i = j;
        }
        return o.ToString();
    }
    Func<uint> VarArgs(int k) => () => Arg(k++);
    Func<uint> VaList(uint p) => () => { uint v = Cpu.R32(p); p += 4; return v; };

    // ---- synchronization ----
    void WaitFor(List<KObj> o, bool all, uint ms, bool msgs, uint n) {
        var t = Cur; if (o.Any(x => x == null)) { Err(6); Ret(0xffffffff); return; }
        Block("wait " + string.Join(",", o.Select(x => x.GetType().Name + (x.Name != null ? ":" + x.Name : x is Thr y ? ":" + y.TName : x is Proc q ? ":" + q.Exe : ""))) + (msgs ? "+msgs" : ""), () => {
            if (all && o.Count > 0) { if (o.All(x => x.Signaled(t))) { foreach (var x in o) x.Taken(t); Ret(0); return true; } }
            else for (int i = 0; i < o.Count; i++) if (o[i].Signaled(t)) { o[i].Taken(t); Ret((uint)i); return true; }
            if (msgs && t.Msgs.Count > 0) { Ret(n); return true; }
            return false;
        }, ms, 0x102);
    }
    T Create<T>(uint name, Func<T> mk) where T : KObj {
        string s = name == 0 ? null : WStr(name); Err(0);
        if (s != null && Named.TryGetValue(typeof(T).Name + ":" + s, out var o)) { o.Refs++; Err(183); return (T)o; }
        var x = mk(); x.Name = s; if (s != null) Named[typeof(T).Name + ":" + s] = x; return x;
    }
    void FileTime(uint p, DateTime d) { long f = d.ToFileTimeUtc(); Cpu.W32(p, (uint)f); Cpu.W32(p + 4, (uint)(f >> 32)); }
    // The unit's clock chip holds UTC (on the car GPS sets it); local time is that plus the Windows time zone. With PcClock both come from this PC, otherwise every run starts at the same moment in zone 0.
    public bool PcClock; TimeSpan adjusted; byte[] zone;      // adjusted, zone: what the unit itself has set since it started
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern uint GetTimeZoneInformation(byte* p);
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern int SystemTimeToTzSpecificLocalTime(byte* zone, ushort* utc, ushort* local);
    [System.Runtime.InteropServices.DllImport("kernel32")] static extern int TzSpecificLocalTimeToSystemTime(byte* zone, ushort* local, ushort* utc);
    const int Pacific = 480;      // the zone a unit starts with; this model has no menu to change it and nothing here tells it another, so with PcClock it stands for the zone of this PC
    DateTime Chip => PcClock ? DateTime.UtcNow : new DateTime(2016, 6, 1, 10, 0, 0, DateTimeKind.Utc).AddMilliseconds(Now);
    public DateTime Clock => Chip + adjusted;
    byte[] Zone { get { if (zone == null) { zone = new byte[172]; if (PcClock) fixed (byte* z = zone) GetTimeZoneInformation(z); } return zone; } }
    static DateTime FromSys(ushort* s) => new(s[0], s[1], s[3], s[4], s[5], s[6], s[7], DateTimeKind.Utc);
    DateTime Convert1(DateTime d, bool toLocal) { ushort* a = stackalloc ushort[8] { (ushort)d.Year, (ushort)d.Month, (ushort)d.DayOfWeek, (ushort)d.Day, (ushort)d.Hour, (ushort)d.Minute, (ushort)d.Second, (ushort)d.Millisecond }, b = stackalloc ushort[8]; fixed (byte* z = Zone) if ((toLocal ? SystemTimeToTzSpecificLocalTime(z, a, b) : TzSpecificLocalTimeToSystemTime(z, a, b)) == 0) return d; return FromSys(b); }
    void SetClock(bool local) { var s = Read(Cpu.R[4], 16); DateTime d; try { fixed (byte* p = s) d = FromSys((ushort*)p); } catch (ArgumentException) { Fail(87); return; } if (local) d = Convert1(d, false); adjusted = d - Chip; Log($"== the unit sets its clock to {d:yyyy-MM-dd HH:mm:ss} UTC"); Ret(1); }
    void SysTime(uint p, DateTime d) { uint[] v = { (uint)d.Year, (uint)d.Month, (uint)d.DayOfWeek, (uint)d.Day, (uint)d.Hour, (uint)d.Minute, (uint)d.Second, (uint)d.Millisecond }; for (uint i = 0; i < 8; i++) Cpu.W16(p + 2 * i, v[i]); }

    // ---- files ----
    string fsDir; Dictionary<string, string> mounts = new(StringComparer.OrdinalIgnoreCase); readonly HashSet<string> notFound = new();
    void InitFs() { fsDir = Path.Combine(Out, "fs"); Directory.CreateDirectory(Path.Combine(fsDir, "Windows")); }
    public void Mount(string guest, string host) => mounts[guest.Trim('\\')] = host;
    string Overlay(string g) { g = g.Trim('\\'); string dir = fsDir; if (usbWrite && usbRoot != null && OnUsb(g)) { dir = usbRoot; g = Norm(g)[UsbFolder.Length..].TrimStart('\\'); } return Path.Combine(dir, g.Replace('\\', Path.DirectorySeparatorChar)); }      // where changes go: the run's own folder, or a stick the unit may write to
    static string Norm(string g) { g = g.Replace('/', '\\'); if (g.StartsWith(".\\")) g = g[2..]; while (g.Contains("\\\\")) g = g.Replace("\\\\", "\\"); if (g.Contains("..") || g.Contains(':')) g = g.Replace("..", "_").Replace(':', '_'); return g.Trim('\\'); }
    string HostPath(string g) {      // a file on this PC: changed by the unit, or on a stick; null: none
        g = Norm(g); string o = Overlay(g); if (File.Exists(o) || Directory.Exists(o)) return o;
        foreach (var (m, h) in mounts) if (g.Equals(m, StringComparison.OrdinalIgnoreCase) || g.StartsWith(m + "\\", StringComparison.OrdinalIgnoreCase)) { string p = Path.Combine(h, g.Length > m.Length ? g[(m.Length + 1)..].Replace('\\', Path.DirectorySeparatorChar) : ""); if (File.Exists(p) || Directory.Exists(p)) return p; }
        return null;
    }
    byte[] InRom(string g) {      // a file of the unit's own software; null: none
        g = Norm(g); const string arc = "windows\\image.iarc\\"; if (g.StartsWith(arc, StringComparison.OrdinalIgnoreCase)) return Fw.Image(g[arc.Length..]);
        if (g.StartsWith("Windows\\", StringComparison.OrdinalIgnoreCase)) g = g[8..]; return g.Contains('\\') ? null : Fw.Rom(g);
    }
    void Change(string what, Action a) { try { a(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log($"!! change {what}: {x.Message}"); Fail(5); } }      // the PC refuses: tell the program, do not stop it
    void OpenFile(string g, uint access, uint disp, bool mapping) {
        if (g.EndsWith(':') || g.StartsWith("$") || g.StartsWith("\\\\.\\")) { var d = Device.Open(this, g); if (d == null) { Log($"device open {g}: none"); Fail(55, 0xffffffff); return; } Log($"device open {g}"); Err(0); Ret(NewH(new DevObj { D = d, Dev = g })); return; }
        bool wr = (access & 0x40000000) != 0; if ((wr || disp is 1 or 2 or 5) && Locked(g)) { Cpu.R[0] = 0xffffffff; return; } string h = HostPath(g), o = Overlay(Norm(g)); byte[] own = h == null ? InRom(g) : null; bool ex = own != null || File.Exists(h);
        if (disp == 1 && ex) { Fail(80, 0xffffffff); return; }
        bool stick = OnUsb(g), mayWrite = !stick || usbWrite; if (!ex && (disp is 3 or 5 || !mayWrite)) { if (notFound.Add(g)) Log($"file not found {g} from {Where(Cpu.pr)}"); Fail(2, 0xffffffff); return; }
        try {
            if (stick && !ex && !Directory.Exists(Path.GetDirectoryName(o))) { Fail(3, 0xffffffff); return; }
            if (wr || !ex || disp is 2 or 5) { Directory.CreateDirectory(Path.GetDirectoryName(o)); if (ex && h != o && disp is 3 or 4 && !File.Exists(o)) { if (own != null) File.WriteAllBytes(o, own); else File.Copy(h, o); } h = o; }
            if (stick) Mp4Opened(h);
            Stream s = h == null ? new MemoryStream(own, false) : new FileStream(h, disp switch { 1 => FileMode.CreateNew, 2 => FileMode.Create, 3 => FileMode.Open, 4 => FileMode.OpenOrCreate, _ => FileMode.Truncate }, h == o && (!stick || wr || !ex || disp is 2 or 5) ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Log($"file open {g} ({(wr ? "write" : "read")}, {s.Length} bytes)"); Err(ex && disp is 2 or 4 ? 183u : 0); Ret(NewH(new FileObj { S = s, Path = g, Write = wr, Usb = stick ? usbRoot : null }));
        } catch (IOException e) { Log($"!! open {g}: {e.Message}"); Fail(32, 0xffffffff); } catch (UnauthorizedAccessException) { Fail(5, 0xffffffff); }
    }
    void FindData(uint p, (string name, long size, bool dir) f) { Cpu.W32(p, f.dir ? 0x10u : 0x20u); for (uint i = 0; i < 3; i++) FileTime(p + 4 + 8 * i, new DateTime(2016, 6, 1, 0, 0, 0, DateTimeKind.Utc)); Cpu.W32(p + 28, (uint)(f.size >> 32)); Cpu.W32(p + 32, (uint)f.size); Cpu.W32(p + 36, 0); PutW(p + 40, f.name); }
    List<(string, long, bool)> List(string pat) {
        pat = Norm(pat); int k = pat.LastIndexOf('\\'); string dir = k < 0 ? "" : pat[..k], mask = pat[(k + 1)..]; if (mask == "*.*") mask = "*"; var r = new Dictionary<string, (string, long, bool)>(StringComparer.OrdinalIgnoreCase);
        void Add(string h) { if (h == null || !Directory.Exists(h)) return; try { foreach (var e in new DirectoryInfo(h).EnumerateFileSystemInfos(mask)) if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0) r.TryAdd(e.Name, (e.Name, e is FileInfo f ? f.Length : 0, e is DirectoryInfo)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log($"!! list {h}: {x.Message}"); } }
        Add(Overlay(dir)); foreach (var (m, h) in mounts) if (dir.Equals(m, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(m + "\\", StringComparison.OrdinalIgnoreCase)) Add(Path.Combine(h, dir.Length > m.Length ? dir[(m.Length + 1)..].Replace('\\', '/') : ""));
        if (dir.Equals("Windows", StringComparison.OrdinalIgnoreCase)) foreach (string n in Fw.RomNames) if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask, n)) r.TryAdd(n, (n, Fw.Rom(n).Length, false));
        return r.Values.ToList();
    }
    public Evt NamedEvent(string n, bool manual) { if (Named.TryGetValue("Evt:" + n, out var o)) return (Evt)o; var e = new Evt { Name = n, Manual = manual }; Named["Evt:" + n] = e; return e; }
    static readonly Encoding L1 = Encoding.Latin1;
    static Encoding Cp(uint cp) => cp == 65001 ? Encoding.UTF8 : L1;
    static uint CType(char x) => (char.IsUpper(x) ? 1u : 0) | (char.IsLower(x) ? 2u : 0) | (char.IsDigit(x) ? 4u : 0) | (char.IsWhiteSpace(x) ? 8u : 0) | (char.IsPunctuation(x) || char.IsSymbol(x) ? 16u : 0) | (char.IsControl(x) ? 32u : 0) | (x is ' ' or '\t' ? 64u : 0) | (Uri.IsHexDigit(x) ? 128u : 0) | (char.IsLetter(x) ? 256u : 0);

    void InitHooks() {
        var c = Cpu;
        Hook("@exit", () => { redirected = true; ExitThread(Cur, c.R[0]); });
        Hook("@nest", NestReturn);
        // debug output
        Hook("NKDbgPrintfW", () => { string s = Format(WStr(c.R[4]), true, VarArgs(1)); Serial.Text(s); Log("dbg: " + s.TrimEnd()); Ret(0); });
        Hook("OutputDebugStringW", () => { string s = WStr(c.R[4]); Serial.Text(s); Log("dbg: " + s.TrimEnd()); Ret(0); });
        Hook("NKvDbgPrintfW", () => { string s = Format(WStr(c.R[4]), true, VaList(c.R[5])); Serial.Text(s); Log("dbg: " + s.TrimEnd()); Ret(0); });
        Hook("WriteTimeLog", () => { Log("timelog: " + WStr(c.R[4])); Ret(0); });
        Hook("SignalStarted", () => { Log($"SignalStarted({c.R[4]})"); Ret(1); });
        // time
        Hook("GetTickCount", () => Ret((uint)(long)Uptime));
        Hook("QueryPerformanceCounter", () => { long v = (long)(Uptime * 1000); c.W32(c.R[4], (uint)v); c.W32(c.R[4] + 4, (uint)(v >> 32)); Ret(1); });
        Hook("QueryPerformanceFrequency", () => { c.W32(c.R[4], 1000000); c.W32(c.R[4] + 4, 0); Ret(1); });
        Hook("GetSystemTime", () => { SysTime(c.R[4], Clock); Ret(0); }); Hook("GetLocalTime", () => { SysTime(c.R[4], Convert1(Clock, true)); Ret(0); });
        Hook("SetSystemTime", () => SetClock(false)); Hook("SetLocalTime", () => SetClock(true)); Hook("SetDaylightTime", () => Ret(1));
        Hook("SetTimeZoneInformation", () => { zone = Read(c.R[4], 172); int bias = BitConverter.ToInt32(zone, 0); if (PcClock && bias != 0) { zone = null; BitConverter.TryWriteBytes(Zone, BitConverter.ToInt32(Zone, 0) + bias - Pacific); } Log($"== the unit sets its time zone: {-bias} minutes from UTC{(PcClock && bias != 0 ? $", {-BitConverter.ToInt32(zone, 0)} used" : "")}"); Ret(1); });
        Hook("GetTimeZoneInformation", () => { var z = Zone; Write(c.R[4], z); var u = Clock; bool rules = z[70] != 0, summer = rules && (Convert1(u, true) - u).TotalMinutes != -(BitConverter.ToInt32(z, 0) + BitConverter.ToInt32(z, 84)); Ret(rules ? summer ? 2u : 1u : 0); });      // 0 no summer time, 1 winter, 2 summer
        Hook("FileTimeToSystemTime", () => { ulong f = c.R32(c.R[4]) | (ulong)c.R32(c.R[4] + 4) << 32; try { SysTime(c.R[5], DateTime.FromFileTimeUtc((long)f)); Ret(1); } catch (ArgumentException) { Fail(87); } });
        Hook("SystemTimeToFileTime", () => { uint p = c.R[4]; try { FileTime(c.R[5], new DateTime((int)c.R16(p), (int)c.R16(p + 2), (int)c.R16(p + 6), (int)c.R16(p + 8), (int)c.R16(p + 10), (int)c.R16(p + 12), (int)c.R16(p + 14), DateTimeKind.Utc)); Ret(1); } catch (ArgumentException) { Fail(87); } });
        Hook("GetSystemTimeAsFileTime", () => { FileTime(c.R[4], Clock); Ret(0); });
        Hook("GetThreadTimes", () => { for (int i = 5; i < 8; i++) { c.W32(c.R[i], 0); c.W32(c.R[i] + 4, 0); } uint u = Arg(4); long q = Obj<Thr>(c.R[4]) is { } t ? (long)(t.Used / IpMs * 10000) : 0; c.W32(u, (uint)q); c.W32(u + 4, (uint)(q >> 32)); Ret(1); });
        // errors, ids
        Hook("GetLastError", () => Ret(Cur.LastError)); Hook("SetLastError", () => Cur.LastError = c.R[4]);
        Hook("__GetUserKData", () => Ret(c.R32(0xD800 + c.R[4])));
        Hook("GetCurrentThreadId", () => Ret(Cur.Id)); Hook("GetCurrentProcessId", () => Ret(Cur.P.Id));
        Hook("QueryAPISetID", () => { string n = Encoding.ASCII.GetString(Read(c.R[4], 4)); Log("QueryAPISetID " + n); Ret(n == "Phy3" ? PhySet : 0xffffffff); });
        Hook("IsAPIReady WaitForAPIReady", () => Ret(1));
        Hook("GetProcessId GetThreadId", () => Ret(Obj<KObj>(c.R[4]) switch { Proc p => p.Id, Thr t => t.Id, _ => 0 }));
        // heap
        Hook("GetProcessHeap", () => Ret(0x7001)); Hook("HeapCreate", () => Ret(0x7002)); Hook("HeapDestroy HeapValidate", () => Ret(1)); Hook("HeapCompact", () => Ret(0x100000));
        Hook("HeapAlloc", () => Ret(HAlloc(Cur.P, c.R[6], (c.R[5] & 8) != 0))); Hook("HeapFree", () => Ret(HFree(Cur.P, c.R[6]) ? 1u : 0)); Hook("HeapSize", () => Ret(c.R32(c.R[6] - 12)));
        Hook("HeapReAlloc", () => Ret(Realloc(c.R[6], c.R[7], (c.R[5] & 8) != 0)));
        Hook("LocalAlloc", () => Ret(HAlloc(Cur.P, c.R[5], (c.R[4] & 0x40) != 0))); Hook("LocalFree", () => Ret(HFree(Cur.P, c.R[4]) ? 0 : c.R[4])); Hook("LocalSize _msize", () => Ret(c.R32(c.R[4] - 12))); Hook("LocalReAlloc", () => Ret(Realloc(c.R[4], c.R[5], (c.R[6] & 0x40) != 0)));
        Hook("malloc ??2@YAPAXI@Z ??_U@YAPAXI@Z ??2@YAPAXIABUnothrow_t@std@@@Z ??_U@YAPAXIABUnothrow_t@std@@@Z", () => Ret(HAlloc(Cur.P, c.R[4], false)));
        Hook("calloc", () => Ret(HAlloc(Cur.P, c.R[4] * c.R[5], true))); Hook("realloc", () => Ret(Realloc(c.R[4], c.R[5], false)));
        Hook("free ??3@YAXPAX@Z ??_V@YAXPAX@Z", () => { HFree(Cur.P, c.R[4]); });
        // virtual memory
        Hook("VirtualAlloc", () => { uint a = c.R[4]; if (a == 0) a = VAlloc(Cur.P, c.R[5]); if ((c.R[6] & 0x1000) != 0) Map(Cur.P, a, c.R[5]); Ret(a); });
        Hook("VirtualFree", () => { uint a = c.R[4]; if ((c.R[6] & 0x8000) != 0) VRelease(Cur.P, a); Ret(1); });
        Hook("VirtualProtect", () => { if (c.R[7] != 0) c.W32(c.R[7], 4); Ret(1); });
        Hook("VirtualQuery", () => { uint a = c.R[4] & ~0xfffu, p = c.R[5]; var m = Cur.P.Mods.FirstOrDefault(x => a >= x.Base && a < x.Base + x.Size); uint b = m?.Base ?? a; uint n = a; while (n - a < 0x1000000 && Cur.P.Pt[n >> 12] != 0) n += 0x1000; c.W32(p, a); c.W32(p + 4, b); c.W32(p + 8, 4); c.W32(p + 12, n - a); c.W32(p + 16, n > a ? 0x1000u : 0x10000u); c.W32(p + 20, n > a ? 4u : 1u); c.W32(p + 24, m != null ? 0x1000000u : 0x20000u); Ret(28); });
        Hook("IsBadReadPtr IsBadWritePtr IsBadCodePtr", () => { uint a = c.R[4], n = Math.Max(1, c.R[5]); bool bad = a == 0; for (ulong o = a & ~0xfffu; !bad && o < (ulong)a + n; o += 4096) bad = o >> 32 != 0 || Cur.P.Pt[(uint)o >> 12] == 0; Ret(bad ? 1u : 0); });
        Hook("GlobalMemoryStatus", () => { uint p = c.R[4]; uint[] v = { 32, 35, 295572 << 10, 191636 << 10,      /* a real unit, one minute after start */  0, 0, 1024u << 20, 900u << 20 }; for (uint i = 0; i < 8; i++) c.W32(p + 4 * i, v[i]); });
        // memory and string primitives (native speed)
        Hook("memcpy memmove", () => { uint d = c.R[4], s = c.R[5], n = c.R[6]; Move(d, s, n); Ret(d); }); Hook("memset", () => { Fill(c.R[4], (byte)c.R[5], c.R[6]); Ret(c.R[4]); });
        Hook("memcmp", () => { uint a = c.R[4], b = c.R[5], n = c.R[6]; int r = 0; while (n-- > 0 && r == 0) r = (int)c.R8(a++) - (int)c.R8(b++); Ret((uint)r); });
        Hook("InterlockedIncrement", () => { uint v = c.R32(c.R[4]) + 1; c.W32(c.R[4], v); Ret(v); }); Hook("InterlockedDecrement", () => { uint v = c.R32(c.R[4]) - 1; c.W32(c.R[4], v); Ret(v); });
        Hook("InterlockedExchange", () => { uint v = c.R32(c.R[4]); c.W32(c.R[4], c.R[5]); Ret(v); }); Hook("InterlockedExchangeAdd", () => { uint v = c.R32(c.R[4]); c.W32(c.R[4], v + c.R[5]); Ret(v); });
        Hook("InterlockedCompareExchange", () => { uint v = c.R32(c.R[4]); if (v == c.R[6]) c.W32(c.R[4], c.R[5]); Ret(v); }); Hook("InterlockedTestExchange", () => { uint v = c.R32(c.R[4]); if (v == c.R[5]) c.W32(c.R[4], c.R[6]); Ret(v); });
        // critical sections: LockCount, OwnerThread, hCrit, needtrap, dwContentions
        Hook("InitializeCriticalSection", () => { Fill(c.R[4], 0, 20); c.W32(c.R[4] + 8, c.R[4]); });      // +8 is the lock's handle: without one the start-up of coredll itself gives up at once
        Hook("DeleteCriticalSection", () => { });
        Hook("EnterCriticalSection", () => { uint p = c.R[4]; var t = Cur; Block("critsec " + p.ToString("x"), () => { uint o = c.R32(p + 4); if (o != 0 && o != t.Id) return false; c.W32(p + 4, t.Id); c.W32(p, c.R32(p) + 1); return true; }, 0xffffffff, 0); });
        Hook("TryEnterCriticalSection", () => { uint p = c.R[4], o = c.R32(p + 4); if (o != 0 && o != Cur.Id) { Ret(0); return; } c.W32(p + 4, Cur.Id); c.W32(p, c.R32(p) + 1); Ret(1); });
        Hook("LeaveCriticalSection", () => { uint p = c.R[4]; uint n = c.R32(p); if (n > 0) { c.W32(p, n - 1); if (n == 1) c.W32(p + 4, 0); } });
        // kernel objects
        Hook("CreateEventW", () => { uint m = c.R[5], s = c.R[6]; Ret(NewH(Create(c.R[7], () => new Evt { Manual = m != 0, Set = s != 0 }))); });
        Hook("OpenEventW", () => { if (Named.TryGetValue("Evt:" + WStr(c.R[6]), out var o)) { o.Refs++; Ret(NewH(o)); } else Fail(2); });
        Hook("EventModify", () => { var e = Obj<Evt>(c.R[4]); if (e == null) { Fail(6); return; } if (c.R[5] == 2) e.Set = false; else { e.Set = true; if (c.R[5] == 1) Pulse(e); } Ret(1); });
        Hook("SetEventData", () => { var e = Obj<Evt>(c.R[4]); if (e != null) e.Data = c.R[5]; Ret(e != null ? 1u : 0); }); Hook("GetEventData", () => Ret(Obj<Evt>(c.R[4])?.Data ?? 0));
        Hook("CreateMutexW", () => { uint own = c.R[5]; var m = Create(c.R[6], () => new Mtx()); if (own != 0 && m.Owner == null) { m.Owner = Cur; m.Count = 1; } Ret(NewH(m)); });
        Hook("ReleaseMutex", () => { var m = Obj<Mtx>(c.R[4]); if (m == null || m.Owner != Cur) { Fail(288); return; } if (--m.Count == 0) m.Owner = null; Ret(1); });
        Hook("CreateSemaphoreW", () => { int i = (int)c.R[5], x = (int)c.R[6]; Ret(NewH(Create(c.R[7], () => new Sem { Count = i, Max = x }))); });
        Hook("ReleaseSemaphore", () => { var s = Obj<Sem>(c.R[4]); if (s == null) { Fail(6); return; } if (c.R[6] != 0) c.W32(c.R[6], (uint)s.Count); s.Count += (int)c.R[5]; Ret(1); });
        Hook("CloseHandle", () => { bool ok = Close(c.R[4]); if (!ok) Err(6); Ret(ok ? 1u : 0); });
        Hook("DuplicateHandle", () => { var o = Obj<KObj>(c.R[5]); if (o == null) { Fail(6); return; } o.Refs++; c.W32(c.R[7], NewH(o)); Ret(1); });
        Hook("WaitForSingleObject", () => WaitFor(new() { Obj<KObj>(c.R[4]) }, false, c.R[5], false, 1));
        Hook("WaitForMultipleObjects", () => { var l = new List<KObj>(); for (uint i = 0; i < c.R[4]; i++) l.Add(Obj<KObj>(c.R32(c.R[5] + 4 * i))); WaitFor(l, c.R[6] != 0, c.R[7], false, c.R[4]); });
        Hook("MsgWaitForMultipleObjectsEx", () => { var l = new List<KObj>(); for (uint i = 0; i < c.R[4]; i++) l.Add(Obj<KObj>(c.R32(c.R[5] + 4 * i))); WaitFor(l, false, c.R[6], true, c.R[4]); });
        Hook("Sleep", () => { uint ms = c.R[4]; if (ms == 0) { Cpu.Stop = true; return; } Block("sleep", () => false, ms, 0); });
        // threads and processes
        Hook("CreateThread", () => { uint fn = c.R[6], fl = Arg(4), pid = Arg(5); var t = NewThread(Cur.P, fn, c.R[5], new[] { c.R[7] }, (fl & 4) != 0, Where(fn)); t.Prio = 251; if (pid != 0) c.W32(pid, t.Id); if (Opts.Contains("threads")) Log($"thread start {t.TName}"); Ret(NewH(t)); });
        Hook("ExitThread", () => { redirected = true; ExitThread(Cur, c.R[4]); });
        Hook("ResumeThread", () => { var t = Obj<Thr>(c.R[4]); if (t == null) { Fail(6, 0xffffffff); return; } uint o = (uint)t.Suspend; if (t.Suspend > 0 && --t.Suspend == 0 && t.St == TState.Suspended) t.St = TState.Ready; Ret(o); });
        Hook("SuspendThread", () => { var t = Obj<Thr>(c.R[4]); if (t == null) { Fail(6, 0xffffffff); return; } Ret((uint)t.Suspend++); if (t.St == TState.Ready) t.St = TState.Suspended; if (t == Cur) Cpu.Stop = true; });
        Hook("SetThreadPriority", () => { var t = Obj<Thr>(c.R[4]); if (t != null) t.Prio = 248 + (int)c.R[5]; Ret(1); }); Hook("CeSetThreadPriority", () => { var t = Obj<Thr>(c.R[4]); if (t != null) t.Prio = (int)c.R[5]; Ret(1); });
        Hook("GetThreadPriority", () => Ret((uint)((Obj<Thr>(c.R[4])?.Prio ?? 251) - 248))); Hook("CeGetThreadPriority", () => Ret((uint)(Obj<Thr>(c.R[4])?.Prio ?? 251)));
        Hook("CeSetThreadQuantum CeSetProcessAffinity CeSetThreadAffinity DisableThreadLibraryCalls", () => Ret(1));
        Hook("TerminateThread", () => { var t = Obj<Thr>(c.R[4]); if (t != null) { Ret(1); if (t == Cur) redirected = true; ExitThread(t, c.R[5]); } else Fail(6); });
        Hook("GetExitCodeThread", () => { var t = Obj<Thr>(c.R[4]); if (t == null) { Fail(6); return; } c.W32(c.R[5], t.St == TState.Dead ? t.ExitCode : 259); Ret(1); });
        Hook("GetExitCodeProcess", () => { var p = Obj<Proc>(c.R[4]); if (p == null) { Fail(6); return; } c.W32(c.R[5], p.Dead ? p.ExitCode : 259); Ret(1); });
        Hook("TerminateProcess", () => { var p = Obj<Proc>(c.R[4]); if (p == null) { Fail(6); return; } Ret(1); if (p == Cur.P) redirected = true; EndProcess(p, c.R[5]); });
        Hook("OpenProcess", () => { var p = Procs.FirstOrDefault(x => x.Id == c.R[6]); if (p == null) Fail(87); else Ret(NewH(p)); });
        Hook("CreateProcessW", () => {
            string exe = WStr(c.R[4]), cmd = WStr(c.R[5]); uint fl = Arg(5), pi = Arg(9); if (exe == "" && cmd != "") { int k = cmd.IndexOf(' '); exe = k < 0 ? cmd : cmd[..k]; cmd = k < 0 ? "" : cmd[(k + 1)..]; } if (!exe.Contains('.')) exe += ".exe";
            string bn = Path.GetFileName(exe.Replace('\\', '/')); bool skip = NoStart != null && NoStart(bn) && !OnUsb(exe); Log($"== CreateProcess {exe} '{cmd}'{(skip ? " (not started: excluded)" : "")}"); OnProcess?.Invoke(bn);
            if (skip) { var fake = new Proc { Exe = bn, Id = NextId, Refs = 1000000 }; NextId += 0x10000; Procs.Add(fake); if (pi != 0) { c.W32(pi, NewH(fake)); c.W32(pi + 4, NewH(new Evt())); c.W32(pi + 8, fake.Id); c.W32(pi + 12, fake.Id + 0x10000); } Ret(1); return; }
            var save = Cur; var cx = new Ctx(); Cpu.Save(cx); var p = CreateProcess(exe, cmd, (fl & 4) != 0); Switch(save.P); Cpu.Load(cx); if (p == null) { Log($"!! no such program {exe}"); Fail(2); return; }
            if (pi != 0) { c.W32(pi, NewH(p)); c.W32(pi + 4, NewH(p.Threads[0])); c.W32(pi + 8, p.Id); c.W32(pi + 12, p.Threads[0].Id); } Ret(1);
        });
        // modules
        Hook("LoadLibraryW LoadLibraryExW LoadDriver", () => { string n = WStr(c.R[4]); var fresh = new List<Module>(); var m = LoadMod(Cur.P, n, fresh); Log($"LoadLibrary {n} -> {(m == null ? "none" : m.Base.ToString("x"))}"); if (m == null) { Fail(126); return; } uint b = m.Base; CallGuest(fresh.Select(x => new[] { x.Base + x.Entry, x.Base, 1u, 0u }).ToList(), _ => Ret(b)); });
        Hook("LoadKernelLibrary", () => { Log("LoadKernelLibrary " + WStr(c.R[4])); Ret(1); });
        Hook("FreeLibrary", () => Ret(1));
        Hook("GetModuleHandleW", () => { string n = WStr(c.R[4]); var m = n == "" ? Cur.P.Mods.First(x => x.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) : Cur.P.Mods.FirstOrDefault(x => x.Name.Equals(Path.GetFileName(n.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase) || x.Name.Equals(n + ".dll", StringComparison.OrdinalIgnoreCase)); Ret(m?.Base ?? 0); });
        Hook("GetProcAddressW GetProcAddressA", () => { var m = Cur.P.Mods.FirstOrDefault(x => x.Base == c.R[4]); uint a = c.R[5], r = 0; string n = a < 0x10000 ? "#" + a : WStr(a); if (m != null) { if (a < 0x10000) m.Ord.TryGetValue((int)a, out r); else if (!m.Exp.TryGetValue(n, out r)) m.Exp.TryGetValue(AStr(a), out r); } if (r == 0) Log($"!! GetProcAddress {m?.Name} {n}: none"); Ret(r); });
        Hook("GetModuleFileNameW", () => { uint h = c.R[4]; var pr = Obj<Proc>(h); string n = h == 0 ? Cur.P.Exe : pr != null ? pr.Exe : Cur.P.Mods.FirstOrDefault(x => x.Base == h)?.Name; if (n == null) { Fail(6); return; } n = (h == 0 ? Cur.P.Dir : pr != null ? pr.Dir : n.Equals(Cur.P.Exe, StringComparison.OrdinalIgnoreCase) ? Cur.P.Dir : "\\Windows\\") + n; if (n.Length >= c.R[6]) n = n[..(int)(c.R[6] - 1)]; PutW(c.R[5], n); Ret((uint)n.Length); });
        // TLS
        Hook("TlsCall", () => { if (c.R[4] == 0) { for (int i = 8; i < 32; i++) if ((Cur.P.TlsMask >> i & 1) == 0) { Cur.P.TlsMask |= 1u << i; Ret((uint)i); return; } for (int i = 32; i < 64; i++) if ((tlsHi.GetValueOrDefault(Cur.P) >> (i - 32) & 1) == 0) { tlsHi[Cur.P] = tlsHi.GetValueOrDefault(Cur.P) | 1u << (i - 32); Ret((uint)i); return; } Ret(0xffffffff); } else Ret(1); });
        Hook("TlsGetValue", () => { Err(0); Ret(c.R[4] < 64 ? c.R32(Cur.Tls + 4 * c.R[4]) : 0); }); Hook("TlsSetValue", () => { if (c.R[4] < 64) c.W32(Cur.Tls + 4 * c.R[4], c.R[5]); Ret(1); });
        // files and devices
        Hook("CreateFileW CreateFileForMappingW", () => OpenFile(WStr(c.R[4]), c.R[5], Arg(4), false));
        Hook("ReadFile", () => { var o = Obj<KObj>(c.R[4]); uint buf = c.R[5], n = c.R[6], pr = c.R[7]; if (o is FileObj f) { var b = new byte[n]; int k; try { if (f.Usb != usbRoot && f.Usb != null) throw new IOException("stick taken out"); k = f.S.Read(b, 0, (int)n); } catch (IOException x) { Log($"!! read {f.Path}: {x.Message}"); Fail(1167); return; } Write(buf, b.AsSpan(0, k)); if (pr != 0) c.W32(pr, (uint)k); Ret(1); } else if (o is DevObj d) d.D.Read(this, buf, n, pr); else Fail(6); });
        Hook("WriteFile", () => { var o = Obj<KObj>(c.R[4]); uint buf = c.R[5], n = c.R[6], pr = c.R[7]; if (o is FileObj f) { if (!f.S.CanWrite) { Fail(5); return; } try { if (f.Usb != usbRoot && f.Usb != null) throw new IOException("stick taken out"); f.S.Write(Read(buf, n)); } catch (IOException x) { Log($"!! write {f.Path}: {x.Message}"); Fail(1167); return; } if (pr != 0) c.W32(pr, n); Ret(1); } else if (o is DevObj d) d.D.Write(this, buf, n, pr); else Fail(6); });
        Hook("DeviceIoControl", () => { var o = Obj<KObj>(c.R[4]); if (o is DevObj d) d.D.Ioctl(this, d.Dev, c.R[5], c.R[6], c.R[7], Arg(4), Arg(5), Arg(6)); else { Log($"!! ioctl {c.R[5]:x} on {(o == null ? "bad handle " + c.R[4].ToString("x") : o.GetType().Name)}"); Fail(6); } });
        Hook("SetFilePointer", () => { if (Obj<KObj>(c.R[4]) is FileObj f) { long d = c.R[6] != 0 ? (long)(c.R[5] | (ulong)c.R32(c.R[6]) << 32) : (int)c.R[5]; Ret((uint)f.S.Seek(d, (SeekOrigin)c.R[7])); Err(0); } else if (Obj<KObj>(c.R[4]) is DevObj dv) { dv.D.Seek(this, (int)c.R[5], c.R[7]); Err(0); } else Fail(6, 0xffffffff); });
        Hook("srand", () => { seeds[Cur] = c.R[4]; Ret(0); }); Hook("rand", () => { uint s = seeds.GetValueOrDefault(Cur, 1u) * 214013 + 2531011; seeds[Cur] = s; Ret(s >> 16 & 0x7fff); });
        Hook("RegEnumValueW", () => { var n = Key(c.R[4]); if (n == null) { Ret(6); return; } if (c.R[5] >= n.Val.Count) { Ret(259); return; } var e = n.Val.ElementAt((int)c.R[5]); if (c.R32(c.R[7]) <= e.Key.Length) { Ret(234); return; } PutW(c.R[6], e.Key); c.W32(c.R[7], (uint)e.Key.Length); uint pt = Arg(5), d = Arg(6), pc = Arg(7); if (pt != 0) c.W32(pt, e.Value.type); uint cb = pc != 0 ? c.R32(pc) : 0; if (pc != 0) c.W32(pc, (uint)e.Value.data.Length); if (d != 0) { if (cb < e.Value.data.Length) { Ret(234); return; } Write(d, e.Value.data); } Ret(0); });
        Hook("RegQueryInfoKeyW", () => { var n = Key(c.R[4]); if (n == null) { Ret(6); return; } void O(uint p, uint v) { if (p != 0) c.W32(p, v); } O(Arg(4), (uint)n.Sub.Count); O(Arg(5), n.Sub.Count == 0 ? 0 : (uint)n.Sub.Keys.Max(x => x.Length)); O(Arg(6), 0); O(Arg(7), (uint)n.Val.Count); O(Arg(8), n.Val.Count == 0 ? 0 : (uint)n.Val.Keys.Max(x => x.Length)); O(Arg(9), n.Val.Count == 0 ? 0 : (uint)n.Val.Values.Max(x => x.data.Length)); O(Arg(10), 0); Ret(0); });
        Hook("RegEnumKeyExW", () => { var n = Key(c.R[4]); if (n == null) { Ret(6); return; } var x = n.Sub.Keys.Skip((int)c.R[5]).FirstOrDefault(); if (x == null) { Ret(259); return; } if (c.R32(c.R[7]) <= x.Length) { Ret(234); return; } PutW(c.R[6], x); c.W32(c.R[7], (uint)x.Length); Ret(0); });
        Hook("GetFileSize", () => { if (Obj<KObj>(c.R[4]) is FileObj f) { if (c.R[5] != 0) c.W32(c.R[5], 0); Err(0); Ret((uint)f.S.Length); } else Fail(6, 0xffffffff); });
        Hook("SetEndOfFile", () => { if (Obj<KObj>(c.R[4]) is FileObj f && f.S.CanWrite) f.S.SetLength(f.S.Position); Ret(1); }); Hook("FlushFileBuffers", () => { if (Obj<KObj>(c.R[4]) is FileObj f && f.S.CanWrite && (f.Usb == null || f.Usb == usbRoot)) f.S.Flush(); Ret(1); });
        Hook("GetFileTime", () => { for (int i = 5; i < 8; i++) if (c.R[i] != 0) FileTime(c.R[i], new DateTime(2016, 6, 1, 0, 0, 0, DateTimeKind.Utc)); Ret(1); }); Hook("SetFileTime SetFileAttributesW", () => Ret(1));
        Hook("GetFileInformationByHandle", () => { if (Obj<KObj>(c.R[4]) is FileObj f) { uint p = c.R[5]; Fill(p, 0, 56); c.W32(p, 0x20); c.W32(p + 32, (uint)f.S.Length + 0); c.W32(p + 36, (uint)f.S.Length); Ret(1); } else Fail(6); });
        Hook("GetFileAttributesW", () => { string g = WStr(c.R[4]), h = HostPath(g); if (h == null && InRom(g) == null) { if (notFound.Add(g)) Log($"file not found {g} (attributes)"); Fail(2, 0xffffffff); } else Ret(Directory.Exists(h) ? 0x10u : 0x20u); });
        Hook("CreateDirectoryW", () => { string g = WStr(c.R[4]); if (Locked(g)) return; if (HostPath(g) != null || InRom(g) != null) { Fail(183); return; } Change(g, () => { string o = Overlay(Norm(g)); if (OnUsb(g) && !Directory.Exists(Path.GetDirectoryName(o))) { Fail(3); return; } Directory.CreateDirectory(o); Log("mkdir " + g); Ret(1); }); });
        Hook("RemoveDirectoryW", () => { if (Locked(WStr(c.R[4]))) return; string o = Overlay(Norm(WStr(c.R[4]))); if (Directory.Exists(o) && !Directory.EnumerateFileSystemEntries(o).Any() && Norm(WStr(c.R[4])) != "") Change(o, () => { Directory.Delete(o); Ret(1); }); else Fail(3); });
        Hook("DeleteFileW", () => { string g = Norm(WStr(c.R[4])), o = Overlay(g); if (Locked(g)) return; if (g != "" && File.Exists(o)) Change(g, () => { File.Delete(o); Log("delete " + g); Ret(1); }); else Fail(2); });
        void Copy(bool move) { string a = WStr(c.R[4]), b = WStr(c.R[5]), h = HostPath(a); byte[] own = h == null ? InRom(a) : null; if (Locked(b) || move && Locked(a)) return; if (own == null && !File.Exists(h)) { Fail(2); return; } string o = Overlay(Norm(b)); Change(b, () => { Directory.CreateDirectory(Path.GetDirectoryName(o)); if (own != null) File.WriteAllBytes(o, own); else File.Copy(h, o, true); if (move && OnUsb(a) && h != o) File.Delete(h); Ret(1); }); }
        Hook("MoveFileW", () => Copy(true)); Hook("CopyFileW", () => Copy(false));
        Hook("FindFirstFileW", () => { string g = WStr(c.R[4]); var l = List(g); if (l.Count == 0) { if (notFound.Add(g)) Log("find: nothing for " + g); Fail(2, 0xffffffff); return; } FindData(c.R[5], l[0]); Ret(NewH(new FindObj { L = l, I = 1 })); });
        Hook("FindNextFileW", () => { var f = Obj<FindObj>(c.R[4]); if (f == null || f.I >= f.L.Count) { Fail(18); return; } FindData(c.R[5], f.L[f.I++]); Ret(1); }); Hook("FindClose", () => { Close(c.R[4]); Ret(1); });
        Hook("GetDiskFreeSpaceExW", () => { for (int i = 5; i < 8; i++) if (c.R[i] != 0) { c.W32(c.R[i], 200u << 20); c.W32(c.R[i] + 4, 0); } Ret(1); });
        AddUsb(); AddCom(); AddWin(); AddDecode(); AddNet(); AddStores(); Hook("CeFsIoControlW", () => { Log($"storage call from {Where(c.pr)}"); Fail(50); });
        Hook("CreateFileMappingW", () => {
            var f = Obj<KObj>(c.R[4]) as FileObj; uint sz = Arg(4); string nm = Arg(5) == 0 ? null : WStr(Arg(5)); if (f != null && sz == 0) sz = (uint)f.S.Length; uint size = sz;
            var m = Create(Arg(5), () => { uint pages = Math.Max(1, (size + 4095) / 4096); byte* q = (byte*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc(pages * 4096, 4096); System.Runtime.InteropServices.NativeMemory.Clear(q, pages * 4096); if (f != null) { f.S.Position = 0; f.S.ReadExactly(new Span<byte>(q, (int)Math.Min(size, f.S.Length))); } return new Mapping { Mem = q, Size = size, Path = f?.Path }; });
            Log($"mapping {nm ?? f?.Path ?? "anonymous"} {size} bytes{(Cur.LastError == 183 ? " (existing)" : "")}"); Ret(NewH(m));
        });
        Hook("MapViewOfFile", () => { var m = Obj<Mapping>(c.R[4]); if (m == null) { Fail(6); return; } uint off = c.R[7], n = Arg(4); if (n == 0) n = m.Size - off; uint a = VAlloc(Cur.P, n + (off & 0xfff)); for (uint o = 0; o < n + (off & 0xfff); o += 4096) Cur.P.Pt[a + o >> 12] = (nint)(m.Mem + (off & ~0xfffu) + o); m.Refs++; Cur.P.Views[a] = (m, n + (off & 0xfff)); Ret(a + (off & 0xfff)); });
        Hook("UnmapViewOfFile", () => { uint a = c.R[4] & ~0xfffu; if (Cur.P.Views.Remove(a, out var v)) { for (uint o = 0; o < v.size; o += 4096) Cur.P.Pt[a + o >> 12] = 0; VReturn(Cur.P, a); v.m.Refs--; Ret(1); } else Fail(487); }); Hook("FlushViewOfFile", () => Ret(1));
        // message queues
        Hook("CreateMsgQueue", () => { string n = c.R[4] == 0 ? null : WStr(c.R[4]); uint o = c.R[5]; Err(0); MsgQ q; if (n != null && Named.TryGetValue("MsgQ:" + n, out var x)) { q = (MsgQ)x; Err(183); } else { q = new MsgQ { Name = n, MaxMsgs = (int)c.R32(o + 8), MaxLen = (int)c.R32(o + 12) }; if (n != null) Named["MsgQ:" + n] = q; } bool rd = c.R32(o + 16) != 0; Log($"msgqueue {n} {(rd ? "read" : "write")} max {q.MaxMsgs}x{q.MaxLen}"); Ret(NewH(new QEnd { Q = q, Read = rd, Name = n })); });
        Hook("OpenMsgQueue", () => { var e = Obj<QEnd>(c.R[5]); Ret(e == null ? 0 : NewH(new QEnd { Q = e.Q, Read = c.R32(c.R[6] + 16) != 0, Name = e.Name })); });
        Hook("WriteMsgQueue", () => { var e = Obj<QEnd>(c.R[4]); if (e == null) { Fail(6); return; } var b = Read(c.R[5], c.R[6]); var q = e.Q; if (Opts.Contains("queues")) Log($"queue write {q.Name} {b.Length} bytes {Convert.ToHexString(b.AsSpan(0, Math.Min(32, b.Length)))}"); Err(258); Block("queue full " + q.Name, () => { if (q.MaxMsgs > 0 && q.Q.Count >= q.MaxMsgs) return false; q.Q.Enqueue(b); Ret(1); return true; }, c.R[7], 0); });
        Hook("ReadMsgQueue", () => { var e = Obj<QEnd>(c.R[4]); if (e == null) { Fail(6); return; } uint buf = c.R[5], n = c.R[6], pn = c.R[7], to = Arg(4), pf = Arg(5); var q = e.Q; Err(1460); Block("queue read " + q.Name, () => { if (q.Q.Count == 0) return false; var b = q.Q.Dequeue(); Write(buf, b.AsSpan(0, Math.Min(b.Length, (int)n))); c.W32(pn, (uint)b.Length); if (pf != 0) c.W32(pf, 0); Ret(1); return true; }, to, 0); });
        Hook("GetMsgQueueInfo", () => { var e = Obj<QEnd>(c.R[4]); if (e == null) { Fail(6); return; } uint p = c.R[5]; c.W32(p + 8, (uint)e.Q.MaxMsgs); c.W32(p + 12, (uint)e.Q.MaxLen); c.W32(p + 16, (uint)e.Q.Q.Count); c.W32(p + 20, (uint)e.Q.Q.Count); c.W16(p + 24, 1); c.W16(p + 26, 1); Ret(1); }); Hook("CloseMsgQueue", () => { Close(c.R[4]); Ret(1); });
        // window messages (thread queues only; the unit's programs create no windows)
        Hook("PostThreadMessageW", () => { var t = Threads.FirstOrDefault(x => x.Id == c.R[4]); if (t == null) { Fail(1444); return; } t.Msgs.Enqueue(new(c.R[5], c.R[6], c.R[7])); Ret(1); });
        Hook("PeekMessageW", () => { uint p = c.R[4]; if (Cur.Msgs.Count == 0) { Ret(0); return; } var m = (Arg(4) & 1) != 0 ? Cur.Msgs.Dequeue() : Cur.Msgs.Peek(); PutMsg(p, m); Ret(1); });
        Hook("GetMessageW", () => { uint p = c.R[4]; var t = Cur; Block("GetMessage", () => { if (t.Msgs.Count == 0) return false; var m = t.Msgs.Dequeue(); PutMsg(p, m); Ret(m.msg == 0x12 ? 0u : 1); return true; }, 0xffffffff, 0); });
        Hook("GetDC", () => Ret(0x9001)); Hook("ReleaseDC", () => Ret(1)); Hook("ExtEscape", () => { Log($"ExtEscape {c.R[5]:x}"); Ret(0); });
        // registry
        Hook("RegOpenKeyExW", () => { var n = Key(c.R[4]); string s = WStr(c.R[5]); var k = n == null ? null : Reg.Find(n, s, false); if (k == null) { Log($"registry key missing {s}"); Ret(2); return; } c.W32(Arg(4), NewH(new RegKey { N = k })); Ret(0); });
        Hook("RegCreateKeyExW", () => { var n = Key(c.R[4]); string s = WStr(c.R[5]); if (n == null) { Ret(6); return; } bool had = Reg.Find(n, s, false) != null; c.W32(Arg(7), NewH(new RegKey { N = Reg.Find(n, s, true) })); if (Arg(8) != 0) c.W32(Arg(8), had ? 2u : 1); Ret(0); });
        Hook("RegCloseKey", () => { Close(c.R[4]); Ret(0); });
        Hook("RegQueryValueExW", () => { var n = Key(c.R[4]); string s = WStr(c.R[5]); uint pt = c.R[7], d = Arg(4), pc = Arg(5); if (n == null) { Ret(6); return; } if (!n.Val.TryGetValue(s, out var v)) { Ret(2); return; } if (pt != 0) c.W32(pt, v.type); uint cb = pc != 0 ? c.R32(pc) : 0; if (pc != 0) c.W32(pc, (uint)v.data.Length); if (d != 0) { if (cb < v.data.Length) { Ret(234); return; } Write(d, v.data); } Ret(0); });
        Hook("RegSetValueExW", () => { var n = Key(c.R[4]); if (n == null) { Ret(6); return; } string s = WStr(c.R[5]); n.Val[s] = (c.R[7], Read(Arg(4), Arg(5))); Log($"registry set {n.Name}\\{s}"); Ret(0); });
        // text
        Hook("MultiByteToWideChar", () => { uint s = c.R[6]; int n = (int)c.R[7]; uint d = Arg(4); int m = (int)Arg(5); byte[] b = n < 0 ? L1.GetBytes(AStr(s) + "\0") : Read(s, (uint)n); string t = Cp(c.R[4]).GetString(b); if (m == 0) { Ret((uint)t.Length); return; } if (t.Length > m) { Fail(122); return; } Write(d, Encoding.Unicode.GetBytes(t)); Ret((uint)t.Length); });
        Hook("WideCharToMultiByte", () => { uint s = c.R[6]; int n = (int)c.R[7]; uint d = Arg(4); int m = (int)Arg(5); string t = n < 0 ? WStr(s) + "\0" : Encoding.Unicode.GetString(Read(s, (uint)n * 2)); byte[] b = Cp(c.R[4]).GetBytes(t); if (m == 0) { Ret((uint)b.Length); return; } if (b.Length > m) { Fail(122); return; } Write(d, b); Ret((uint)b.Length); });
        Hook("IsValidCodePage", () => Ret(1)); Hook("GetACP", () => Ret(1252));
        Hook("towupper", () => Ret(char.ToUpperInvariant((char)c.R[4]))); Hook("towlower", () => Ret(char.ToLowerInvariant((char)c.R[4])));
        Hook("_wcsupr", () => { uint p = c.R[4]; PutW(p, WStr(p).ToUpperInvariant()); Ret(p); });
        Hook("lstrcmpiW _wcsicmp", () => Ret((uint)string.Compare(WStr(c.R[4]), WStr(c.R[5]), StringComparison.OrdinalIgnoreCase))); Hook("lstrcmpW", () => Ret((uint)string.CompareOrdinal(WStr(c.R[4]), WStr(c.R[5]))));
        Hook("_wcsnicmp", () => { int n = (int)c.R[6]; Ret((uint)string.Compare(WStr(c.R[4], n), WStr(c.R[5], n), StringComparison.OrdinalIgnoreCase)); });
        Hook("LCMapStringW", () => { uint fl = c.R[5]; int n = (int)c.R[7]; string t = n < 0 ? WStr(c.R[6]) + "\0" : WStr(c.R[6], n); uint d = Arg(4); int m = (int)Arg(5); if ((fl & 0x200) != 0) t = t.ToUpperInvariant(); else if ((fl & 0x100) != 0) t = t.ToLowerInvariant(); if (m != 0) Write(d, Encoding.Unicode.GetBytes(t.Length > m ? t[..m] : t)); Ret((uint)t.Length); });
        Hook("GetUserDefaultLCID GetSystemDefaultLCID", () => Ret(0x409)); Hook("GetUserDefaultLangID GetSystemDefaultLangID GetUserDefaultUILanguage", () => Ret(0x409));
        Hook("iswctype", () => Ret(CType((char)c.R[4]) & c.R[5])); Hook("GetStringTypeW", () => { if (c.R[4] != 1) { Fail(87); return; } string t = WStr(c.R[5], (int)c.R[6]); for (int i = 0; i < t.Length; i++) c.W16(c.R[7] + 2 * (uint)i, CType(t[i])); Ret(1); });
        Hook("GetStringTypeExW", () => { string t = WStr(c.R[6], (int)c.R[7]); for (int i = 0; i < t.Length; i++) c.W16(Arg(4) + 2 * (uint)i, CType(t[i])); Ret(1); });
        // audio output is in Wave.cs, input in Mic.cs, exceptions
        AddWave(); AddMic();
        Hook("CeGetRandomSeed", () => { Ret(0x12345678); c.R[1] = 0x9abcdef0; });
        Hook("RaiseException", () => throw new Exception($"RaiseException {c.R[4]:x}")); Hook("__CxxThrowException", () => throw new Exception("C++ exception thrown")); Hook("__report_gsfailure", () => throw new Exception("stack cookie check failed"));
        Hook("__security_gen_cookie2", () => Ret(0x5a3c91e7)); Hook("SystemMemoryLow", () => Ret(0));
        // misc used by ssbmode/servicesStart
        AddInfo(); Hook("ActivateDevice", () => { Log($"ActivateDevice {WStr(c.R[4])}"); Ret(1); }); Hook("ActivateDeviceEx", () => { Log($"ActivateDeviceEx {WStr(c.R[4])}"); Ret(1); });
        AddSnapshot();
    }
    readonly Dictionary<Thr, uint> seeds = new(); readonly Dictionary<Proc, uint> tlsHi = new(); public Func<string, bool> NoStart; public Action<string> OnProcess;
    void PutMsg(uint p, Msg m) { Fill(p, 0, 28); Cpu.W32(p, m.hwnd); Cpu.W32(p + 24, m.token); Cpu.W32(p + 4, m.msg); Cpu.W32(p + 8, m.wp); Cpu.W32(p + 12, m.lp); Cpu.W32(p + 16, (uint)(long)Uptime); }
    void Pulse(Evt e) { var me = Cur; var cx = new Ctx(); Cpu.Save(cx); foreach (var t in Threads) if (t.St == TState.Blocked && t.Wake != null) { Cur = t; Switch(t.P); Cpu.Load(t.C); if (t.Wake()) { t.St = TState.Ready; t.Wake = null; t.Deadline = double.PositiveInfinity; } Cpu.Save(t.C); if (!e.Set) break; } Cur = me; Switch(me.P); Cpu.Load(cx); e.Set = false; }
    Reg.Node Key(uint h) => h switch { 0x80000001 => Reg.CU, 0x80000000 or 0x80000002 or 0x80000003 => Reg.LM, _ => Obj<RegKey>(h)?.N };
    uint Realloc(uint a, uint n, bool zero) { if (a == 0) return HAlloc(Cur.P, n, zero); uint o = Cpu.R32(a - 12); if (n <= Cpu.R32(a - 8)) { Cpu.W32(a - 12, n); return a; } uint b = HAlloc(Cur.P, n, zero); Move(b, a, o); HFree(Cur.P, a); return b; }
    void Move(uint d, uint s, uint n) {
        if (n == 0 || d == s) return; if (d > s && d < s + n) { Write(d, Read(s, n)); return; }
        while (n > 0) { uint k = Math.Min(n, Math.Min(0x1000 - (d & 0xfff), 0x1000 - (s & 0xfff))); new Span<byte>(Cpu.Ptr(s), (int)k).CopyTo(new Span<byte>(Cpu.Ptr(d), (int)k)); d += k; s += k; n -= k; }
    }
}
