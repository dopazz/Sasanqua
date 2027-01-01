// Processes, threads, scheduler, PE loader and kernel objects.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

class KObj { public int Refs = 1; public string Name; public virtual bool Signaled(Thr t) => true; public virtual void Taken(Thr t) { } public virtual void Closed() { } }
class Evt : KObj { public bool Set, Manual; public uint Data; public override bool Signaled(Thr t) => Set; public override void Taken(Thr t) { if (!Manual) Set = false; } }
class Mtx : KObj { public Thr Owner; public int Count; public override bool Signaled(Thr t) => Owner == null || Owner == t; public override void Taken(Thr t) { Owner = t; Count++; } }
class Sem : KObj { public int Count, Max; public override bool Signaled(Thr t) => Count > 0; public override void Taken(Thr t) => Count--; }
unsafe class Mapping : KObj { public byte* Mem; public uint Size; public string Path; }
class MsgQ : KObj { public Queue<byte[]> Q = new(); public int MaxLen, MaxMsgs; public bool Broadcast; }
class QEnd : KObj { public MsgQ Q; public bool Read; public override bool Signaled(Thr t) => Read ? Q.Q.Count > 0 : (Q.MaxMsgs == 0 || Q.Q.Count < Q.MaxMsgs); }
class RegKey : KObj { public Reg.Node N; }
class FileObj : KObj { public Stream S; public string Path, Usb; public bool Write; public override void Closed() => S.Dispose(); }
class FindObj : KObj { public List<(string name, long size, bool dir)> L; public int I; }
class DevObj : KObj { public Device D; public string Dev; }
class Module { public string Name; public uint Base, Size, Entry; public Dictionary<int, uint> Ord = new(); public Dictionary<string, uint> Exp = new(); public Dictionary<uint, string> Fwd = new(); public byte[] Raw; public int RefCount = 1; public uint Pdata, PdataSize; }

enum TState { Ready, Blocked, Suspended, Dead }
class Thr : KObj {
    public uint Id; public Proc P; public Ctx C = new(); public int Prio = 251, Suspend; public TState St = TState.Ready;
    public Func<bool> Wake; public double Deadline = double.PositiveInfinity; public uint TimeoutResult; public string Why = "";
    public uint StackLo, StackHi, Tls, LastError, ExitCode; public string TName;
    public Queue<Msg> Msgs = new();
    public Stack<(Ctx saved, Queue<uint[]> calls, Action<uint> done)> Nest = new();
    public long LastRun; public long Used;
    public override bool Signaled(Thr t) => St == TState.Dead;
}
unsafe class Proc : KObj {
    public uint Id; public string Exe, Cmd, Dir = "\\Windows\\"; public nint* Pt; public List<Module> Mods = new(); public List<Thr> Threads = new(); public bool Dead; public uint ExitCode;
    public uint VNext = 0x20000000, HeapNext = 0x02000000; public Dictionary<uint, Stack<uint>> Free = new(); public Dictionary<uint, uint> VSize = new(); public Dictionary<uint, Queue<uint>> VFree = new(); public List<uint> OldStacks = new();      // VFree: returned address ranges by size, used again
    public Dictionary<uint, (Mapping m, uint size)> Views = new(); public uint TlsMask = 0xff; public Dictionary<string, uint> Hooked = new();
    public override bool Signaled(Thr t) => Dead;
}

unsafe partial class Kernel {
    public readonly Cpu Cpu = new(); public readonly Firmware Fw; public readonly string Out; public readonly Reg Reg;
    public readonly Dictionary<uint, KObj> H = new(); uint nextH = 0x1000; public uint NextId = 0x00400002;
    public readonly Dictionary<string, KObj> Named = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<Proc> Procs = new(); public readonly List<Thr> Threads = new(); public Thr Cur; Proc curP;
    public double IdleMs; public double IpMs = 400000; public double Now => 5000 + IdleMs + Cpu.Steps / IpMs;   // virtual milliseconds
    readonly Dictionary<string, int> rep = new(); public int LogCap = 400; public TextWriter LogW; public HashSet<string> Opts = new();
    readonly nint kpage = Page(), sysPage = Page();
    const uint Stubs = 0xE000;

    public readonly Serial Serial; readonly bool ownSerial;
    public Kernel(Firmware fw, string outDir, Serial serial = null) {
        Fw = fw; Out = outDir; Directory.CreateDirectory(outDir); LogW = new StreamWriter(Path.Combine(outDir, "trace.log")) { AutoFlush = false };
        Reg = new Reg(fw); Device.Init(this); InitHooks(); InitFs(); Cpu.Host = HostCall;
        ownSerial = serial == null; Serial = serial ?? new Serial(Path.Combine(outDir, "serial.log")); if (Serial.Start(this) is string why) Log("debug serial port: the kernel's own start lines stop early: " + why);
    }
    static nint Page() { byte* p = (byte*)NativeMemory.AlignedAlloc(4096, 4096); NativeMemory.Clear(p, 4096); pages.Add((nint)p); return (nint)p; }
    static readonly HashSet<nint> pages = new();
    // Gives back the memory of a unit that has been switched off, so that another one can start.
    public void Free() { foreach (var p in Procs) if (p.Pt != null) { NativeMemory.Free(p.Pt); p.Pt = null; } foreach (nint q in pages) NativeMemory.AlignedFree((void*)q); pages.Clear(); Gp.Reset(); LogW.Dispose(); if (ownSerial) Serial.Close(); else Serial.Flush(); }
    public void Log(string s) { string l = $"{Now,10:f1} {(Cur == null ? "-" : Cur.P.Exe + ":" + Cur.Id.ToString("x"))} {s}"; string key = s.Length > 24 ? s[..24] : s; int n = rep[key] = rep.GetValueOrDefault(key) + 1; if (n > LogCap && !s.StartsWith("==") && !s.StartsWith("!!")) { if (n == LogCap + 1) LogW.WriteLine(l + "   [further lines like this are dropped]"); return; } LogW.WriteLine(l); if (s.StartsWith("==") || s.StartsWith("!!")) LogW.Flush(); if (Opts.Contains("echo")) Console.WriteLine(l); }

    // ---- memory ----
    public void Map(Proc p, uint a, uint size) { for (uint o = a & ~0xfffu; o < a + size; o += 0x1000) if (p.Pt[o >> 12] == 0) p.Pt[o >> 12] = Page(); }
    public uint VAlloc(Proc p, uint size) { size = Math.Max(size, 1) + 0xffff & ~0xffffu; if (p.VFree.TryGetValue(size, out var old) && old.Count > 0) { uint r = old.Dequeue(); p.VSize[r] = size; return r; } uint a = p.VNext; p.VNext += size; if (p.VNext > 0x3f000000) throw new Exception("guest address space exhausted"); p.VSize[a] = size; return a; }
    public void VReturn(Proc p, uint a) { if (!p.VSize.Remove(a, out uint size)) return; if (!p.VFree.TryGetValue(size, out var q)) p.VFree[size] = q = new(); q.Enqueue(a); }
    public void VRelease(Proc p, uint a) {      // with its memory
        if (!p.VSize.TryGetValue(a, out uint size)) return; for (uint o = 0; o < size; o += 4096) { nint q = p.Pt[a + o >> 12]; if (q != 0) { pages.Remove(q); NativeMemory.AlignedFree((void*)q); p.Pt[a + o >> 12] = 0; } } VReturn(p, a);
    }
    public uint HAlloc(Proc p, uint n, bool zero) {
        uint s = Math.Max(16, n + 15 & ~15u); uint a;
        if (p.Free.TryGetValue(s, out var f) && f.Count > 0) a = f.Pop();
        else { a = p.HeapNext + 16; p.HeapNext += s + 16; if (p.HeapNext > 0x1ff00000) throw new Exception("guest heap exhausted"); Map(p, a - 16, s + 16); }
        Cpu.W32(a - 16, 0x48454150); Cpu.W32(a - 12, n); Cpu.W32(a - 8, s); if (zero) Fill(a, 0, s); return a;
    }
    public bool HFree(Proc p, uint a) {
        if (a == 0) return true; if (p.Pt[a - 16 >> 12] == 0 || Cpu.R32(a - 16) != 0x48454150) { Log($"!! bad heap free {a:x} from {Where(Cpu.pr)}"); return false; }
        uint s = Cpu.R32(a - 8); Cpu.W32(a - 16, 0x46524545); if (!p.Free.TryGetValue(s, out var f)) p.Free[s] = f = new(); f.Push(a); return true;
    }
    public void Fill(uint a, byte v, uint n) { while (n > 0) { uint k = Math.Min(n, 0x1000 - (a & 0xfff)); new Span<byte>(Cpu.Ptr(a), (int)k).Fill(v); a += k; n -= k; } }
    public byte[] Read(uint a, uint n) { var b = new byte[n]; uint o = 0; while (o < n) { uint k = Math.Min(n - o, 0x1000 - (a + o & 0xfff)); new Span<byte>(Cpu.Ptr(a + o), (int)k).CopyTo(b.AsSpan((int)o)); o += k; } return b; }
    public void Write(uint a, ReadOnlySpan<byte> b) { int o = 0; while (o < b.Length) { int k = Math.Min(b.Length - o, (int)(0x1000 - (a + (uint)o & 0xfff))); b.Slice(o, k).CopyTo(new Span<byte>(Cpu.Ptr(a + (uint)o), k)); o += k; } }
    public string WStr(uint a, int max = 100000) { if (a == 0) return ""; var s = new StringBuilder(); while (s.Length < max) { uint c = Cpu.R8(a) | Cpu.R8(a + 1) << 8; if (c == 0) break; s.Append((char)c); a += 2; } return s.ToString(); }
    public string AStr(uint a, int max = 100000) { if (a == 0) return ""; var s = new StringBuilder(); while (s.Length < max) { uint c = Cpu.R8(a++); if (c == 0) break; s.Append((char)c); } return s.ToString(); }
    public void PutW(uint a, string s) { Write(a, Encoding.Unicode.GetBytes(s + "\0")); }
    public uint Arg(int i) => i < 4 ? Cpu.R[4 + i] : Cpu.R32(Cpu.R[15] + 4u * (uint)i);
    public void Ret(uint v) => Cpu.R[0] = v;

    // ---- handles ----
    public uint NewH(KObj o) { uint h = nextH; nextH += 4; H[h] = o; return h; }
    public T Obj<T>(uint h) where T : KObj { if (h == 0x41) return Cur as T; if (h == 0x42) return Cur.P as T; if (H.TryGetValue(h, out var o)) return o as T; return Procs.FirstOrDefault(p => p.Id == h) as T ?? Threads.FirstOrDefault(t => t.Id == h) as T; }
    public bool Close(uint h) { if (!H.Remove(h, out var o)) return false; if (--o.Refs == 0 && o is not (Thr or Proc)) { if (o.Name != null) Named.Remove(o.GetType().Name + ":" + o.Name); o.Closed(); } return true; }

    // ---- loader ----
    public Module LoadMod(Proc p, string name, List<Module> fresh, byte[] file = null) {      // file: contents of a program that is not in the ROM
        name = Path.GetFileName(name.Replace('\\', '/')); if (!name.Contains('.')) name += ".dll";
        var m = p.Mods.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); if (m != null) { m.RefCount++; return m; }
        byte[] d = file ?? Fw.Rom(name); if (d == null || d.Length < 64 || d[0] != 'M') return null;
        int pe = BitConverter.ToInt32(d, 60), n = BitConverter.ToUInt16(d, pe + 6), opt = BitConverter.ToUInt16(d, pe + 20); uint U(int o) => BitConverter.ToUInt32(d, pe + 24 + o);
        m = new Module { Name = name, Base = U(28), Size = U(56) + 0xfff & ~0xfffu, Entry = U(16), Raw = d, Pdata = U(96 + 24), PdataSize = U(96 + 28) };
        // Several files outside the ROM want the same address (bcrypt, rsaenh and JPU: 10000000): the later one is moved, as Windows CE does.
        uint want = m.Base; bool Clash(uint t) { for (uint q = 0; q < m.Size; q += 0x1000) if (p.Pt[t + q >> 12] != 0) return true; return false; }
        if (Clash(want)) {
            if (U(96 + 44) == 0) throw new Exception($"{name} overlaps at {want:x} and cannot be moved");
            string who = string.Join(",", p.Mods.Where(x => x.Base < m.Base + m.Size && m.Base < x.Base + x.Size).Select(x => x.Name)); uint to = 0x11000000;
            while (Clash(to)) to += 0x10000; m.Base = to; Log($"{p.Exe}: {name} wants {want:x}, taken by {who}; moved to {to:x}");
        }
        Map(p, m.Base, m.Size); p.Mods.Add(m);
        for (int i = 0; i < n; i++) { int q = pe + 24 + opt + 40 * i; uint va = BitConverter.ToUInt32(d, q + 12); int rs = BitConverter.ToInt32(d, q + 16), rp = BitConverter.ToInt32(d, q + 20); if (rs > 0) Write(m.Base + va, d.AsSpan(rp, Math.Min(rs, d.Length - rp))); }
        uint b = m.Base; var c = Cpu;
        uint delta = b - want; if (delta != 0) for (uint r = b + U(96 + 40), e = r + U(96 + 44); r < e;) {
            uint pg = c.R32(r), sz = c.R32(r + 4); if (sz < 8) break;
            for (uint i = 8; i < sz; i += 2) { uint v = c.R16(r + i), at = b + pg + (v & 0xfff); if (v >> 12 == 3) c.W32(at, c.R32(at) + delta); else if (v >> 12 != 0) Log($"!! relocation type {v >> 12}"); }
            r += sz;
        }
        if (U(96) != 0) {
            uint ex = b + U(96), ob = c.R32(ex + 16), nf = c.R32(ex + 20), cnt = c.R32(ex + 24), af = b + c.R32(ex + 28), an = b + c.R32(ex + 32), ao = b + c.R32(ex + 36);
            for (uint i = 0; i < nf; i++) { uint v = c.R32(af + 4 * i); if (v != 0) m.Ord[(int)(ob + i)] = b + v; }
            for (uint i = 0; i < cnt; i++) m.Exp[AStr(b + c.R32(an + 4 * i))] = b + c.R32(af + 4 * (c.R16(ao + 2 * i)));
            foreach (var (fn, v) in m.Exp.ToArray()) if (v >= ex && v < ex + U(100)) {        // forwarder: "module.function"
                m.Fwd[v] = AStr(v); if (hookIdx.TryGetValue(fn, out int hi)) { uint st = Stubs + 0x100 + 4u * (uint)hi; c.W16(st, 0xfffd); c.W16(st + 2, (uint)hi); m.Fwd.Remove(v); foreach (int o in m.Ord.Where(x => x.Value == v).Select(x => x.Key).ToArray()) m.Ord[o] = st; m.Exp[fn] = st; }
            }
        }
        if (name.Equals("coredll.dll", StringComparison.OrdinalIgnoreCase)) foreach (var (fn, idx) in hookIdx) if (m.Exp.TryGetValue(fn, out uint at) && at >= b) { c.W16(at, 0xfffd); c.W16(at + 2, (uint)idx); }
        if ((name.Equals("ole32.dll", StringComparison.OrdinalIgnoreCase) ? comNames : name.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase) ? netNames : null) is { } own) foreach (string fn in own) if (m.Exp.TryGetValue(fn, out uint at)) { c.W16(at, 0xfffd); c.W16(at + 2, (uint)hookIdx[fn]); }
        PatchDecoder(name, b); if (WifiReady != null) PretendWifi(name, m);
        if (U(104) != 0) for (uint im = b + U(104); c.R32(im + 12) != 0; im += 20) {
            string dn = AStr(b + c.R32(im + 12)); var dep = LoadMod(p, dn, fresh); if (dep == null) Log($"!! {name}: missing DLL {dn}");
            uint lt = b + (c.R32(im) != 0 ? c.R32(im) : c.R32(im + 16)), iat = b + c.R32(im + 16);
            for (uint k = 0; ; k++) {
                uint v = c.R32(lt + 4 * k); if (v == 0) break; uint to = 0; string sym = v >> 31 != 0 ? "#" + (v & 0xffff) : AStr(b + v + 2);
                if (dep != null) { if (v >> 31 != 0) dep.Ord.TryGetValue((int)(v & 0xffff), out to); else dep.Exp.TryGetValue(sym, out to); }
                if (to != 0 && dep.Fwd.TryGetValue(to, out string fw)) { int dot = fw.LastIndexOf('.'); var fm = LoadMod(p, fw[..dot] + ".dll", fresh); string fs = fw[(dot + 1)..]; to = 0; if (fm != null) { if (fs[0] == '#') fm.Ord.TryGetValue(int.Parse(fs[1..]), out to); else fm.Exp.TryGetValue(fs, out to); } sym += " -> " + fw; }
                if (to == 0) { Log($"!! {name}: unresolved {dn}!{sym}"); to = MissingStub(p, dn + "!" + sym); }
                c.W32(iat + 4 * k, to);
            }
        }
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && m.Entry != 0) fresh.Add(m);
        return m;
    }
    readonly List<string> missing = new();
    uint MissingStub(Proc p, string what) { int i = missing.IndexOf(what); if (i < 0) { i = missing.Count; missing.Add(what); } uint a = 0xF000 + 4u * (uint)i; if (i > 1000) throw new Exception("too many missing imports"); Cpu.W16(a, 0xfffd); Cpu.W16(a + 2, (uint)(0x8000 + i)); return a; }
    public string Where(uint a) {
        var m = curP?.Mods.FirstOrDefault(x => a >= x.Base && a < x.Base + x.Size); if (m == null) return a.ToString("x");
        if (m.Exp.Count > 0) { string best = null; uint ba = 0; foreach (var (k, v) in m.Exp) if (v <= a && v >= ba) { ba = v; best = k; } if (best != null && a - ba < 0x4000) return $"{m.Name}!{best}+{a - ba:x} ({a:x})"; }
        return $"{m.Name}@{a:x}";
    }

    // Is a program from the stick complete? Headers and every section must lie inside the file.
    static bool Whole(byte[] d) {
        if (d.Length < 64 || d[0] != 'M' || d[1] != 'Z') return false; long pe = BitConverter.ToUInt32(d, 60); if (pe + 24 > d.Length || d[pe] != 'P' || d[pe + 1] != 'E') return false;
        int n = BitConverter.ToUInt16(d, (int)pe + 6); long at = pe + 24 + BitConverter.ToUInt16(d, (int)pe + 20); if (at + 40L * n > d.Length) return false;
        for (int i = 0; i < n; i++) { int q = (int)at + 40 * i; uint size = BitConverter.ToUInt32(d, q + 16); if (size != 0 && (long)BitConverter.ToUInt32(d, q + 20) + size > d.Length) return false; }
        return true;
    }
    public Proc CreateProcess(string exe, string cmd, bool suspended = false) {
        byte[] own = null; if (OnUsb(exe)) { if (HostPath(exe) is not string f || !File.Exists(f)) return null; own = File.ReadAllBytes(f); if (!Whole(own)) { Log($"!! {exe}: not a program, or cut off"); return null; } } else if (Fw.Rom(Path.GetFileName(exe.Replace('\\', '/'))) == null) return null;
        var p = new Proc { Exe = Path.GetFileName(exe.Replace('\\', '/')), Cmd = cmd, Id = NextId, Dir = own != null ? "\\" + Path.GetDirectoryName(Norm(exe)) + "\\" : "\\Windows\\" }; NextId += 0x10000; p.Pt = (nint*)NativeMemory.AllocZeroed(1 << 20, 8); Procs.Add(p);
        p.Refs = 1000000; Switch(p); p.Pt[0x5] = kpage; p.Pt[0xD] = sysPage; p.Pt[0xE] = Page(); p.Pt[0xF] = Page();
        for (int i = 0; i < stubNames.Length; i++) { Cpu.W16(Stubs + 4u * (uint)i, 0xfffd); Cpu.W16(Stubs + 4u * (uint)i + 2, (uint)hookIdx[stubNames[i]]); }
        var fresh = new List<Module>(); LoadMod(p, "coredll.dll", fresh); var m = LoadMod(p, p.Exe, fresh, own);
        var t = NewThread(p, m.Base + m.Entry, 0x100000, new uint[] { m.Base, 0, 0, 5 }, suspended, "main");
        t.C.R[6] = WAlloc(cmd ?? ""); uint argInst = m.Base; var calls = new Queue<uint[]>(fresh.Select(x => new uint[] { x.Base + x.Entry, x.Base, 1, 0 }));
        if (calls.Count > 0) { var save = t.C; t.C = save.Clone(); Nest(t, save, calls, null); }
        return p;
    }
    public uint WAlloc(string s) { uint a = HAlloc(curP, (uint)s.Length * 2 + 2, false); PutW(a, s); return a; }
    void Switch(Proc p) { curP = p; Cpu.Pt = p.Pt; }

    // ---- threads ----
    static readonly string[] stubNames = { "@exit", "@nest" };
    public Thr NewThread(Proc p, uint start, uint stack, uint[] args, bool suspended, string name) {
        var t = new Thr { P = p, Id = NextId, TName = name, Refs = 1000000 }; NextId += 0x10000; stack = Math.Max(stack, 0x20000);
        var old = curP; Switch(p); foreach (uint x in p.OldStacks) VRelease(p, x); p.OldStacks.Clear(); uint s = VAlloc(p, stack + 0x10000); Map(p, s, stack + 0x10000); t.StackLo = s; t.StackHi = s + stack;
        t.Tls = s + stack + 0x1000; Cpu.W32(t.Tls - 20, t.Tls); Fill(t.Tls + 0x400, 0, 64); Cpu.W32(t.Tls + 0x408, 1); Cpu.W32(t.Tls + 4, t.Tls + 0x400) /* slot 1: C runtime data, start value of rand() */; t.C.R[15] = t.StackHi - 0x100; t.C.pc = start; t.C.pr = Stubs; for (int i = 0; i < args.Length; i++) t.C.R[4 + i] = args[i];
        if (suspended) { t.Suspend = 1; t.St = TState.Suspended; }
        p.Threads.Add(t); Threads.Add(t); if (old != null) Switch(old); return t;
    }
    // Runs guest calls on thread t, then restores ctx 'saved' and calls done(result of the last call).
    void Nest(Thr t, Ctx saved, Queue<uint[]> calls, Action<uint> done) { t.Nest.Push((saved, calls, done)); var c = calls.Dequeue(); SetCall(t.C, c); }
    static void SetCall(Ctx x, uint[] c) { x.pc = c[0]; x.pr = Stubs + 4; for (int i = 1; i < c.Length; i++) x.R[3 + i] = c[i]; }
    public void CallGuest(List<uint[]> calls, Action<uint> done) {          // from a host call: current thread runs these, then returns to its caller
        if (calls.Count == 0) { done(0); return; }
        var saved = new Ctx(); Cpu.Save(saved); saved.pc = saved.pr; var run = saved.Clone(); run.R[15] -= 0x40; Cpu.Load(run); Cur.C = run;
        var q = new Queue<uint[]>(calls); Cur.Nest.Push((saved, q, done)); var c = q.Dequeue(); Cpu.Save(Cur.C); SetCall(Cur.C, c); Cpu.Load(Cur.C); redirected = true;
    }
    bool redirected;
    void NestReturn() {
        var (saved, calls, done) = Cur.Nest.Peek(); uint r = Cpu.R[0]; Cpu.Save(Cur.C);
        if (calls.Count > 0) { SetCall(Cur.C, calls.Dequeue()); Cpu.Load(Cur.C); redirected = true; return; }
        Cur.Nest.Pop(); Cur.C = saved; Cpu.Load(saved); redirected = true; done?.Invoke(r);
    }
    public void ExitThread(Thr t, uint code) { if (t.St == TState.Dead) return; t.St = TState.Dead; t.ExitCode = code; Threads.Remove(t); if (!t.P.Dead) t.P.OldStacks.Add(t.StackLo);      // given back when the next thread starts: this one may still be running on it
        foreach (var o in H.Values) if (o is Mtx m && m.Owner == t) { m.Owner = null; m.Count = 0; } if (t == Cur) Cpu.Stop = true; if (t.P.Threads.All(x => x.St == TState.Dead)) EndProcess(t.P, code); else if (t.TName == "main") EndProcess(t.P, code); }
    public void EndProcess(Proc p, uint code) { if (p.Dead) return; p.Dead = true; p.ExitCode = code; Log($"== process {p.Exe} ended, code {code}"); OnEnd?.Invoke(p.Exe, code); foreach (var t in p.Threads.ToArray()) { t.St = TState.Dead; Threads.Remove(t); if (t == Cur) Cpu.Stop = true; } }

    // Blocks the current thread until ready() is true (it sets R0 itself through Ret on the thread's context) or the timeout passes.
    public void Block(string why, Func<bool> ready, uint timeout, uint onTimeout) {
        if (ready()) return; if (timeout == 0) { Ret(onTimeout); return; }
        var t = Cur; t.Wake = ready; t.Why = why; t.TimeoutResult = onTimeout; t.Deadline = timeout == 0xffffffff ? double.PositiveInfinity : Now + timeout; t.St = TState.Blocked; Cpu.Stop = true;
    }
    public Func<Thr, bool, bool> OnTick; public double StopAt = double.PositiveInfinity; public bool Quit;
    string watchExe;
    void SetWatch(Proc p) {
        bool tr = traceSet != null && Now >= traceFrom && Now < traceTo && p.Exe.Equals(traceExe, StringComparison.OrdinalIgnoreCase); watchExe = p.Exe;
        Cpu.Trace = tr ? traceSet : null; Cpu.OnTrace = Watched;
    }
    void Watched(uint p) { if (traceSet != null && traceSet.Contains(p) && Now >= traceFrom && Now < traceTo && watchExe.Equals(traceExe, StringComparison.OrdinalIgnoreCase)) traceHit(p); }
    Action<uint> traceHit;
    // debugging aid: trace=<program>,<from ms>,<to ms>,<times each>,<file with one hex address per line>
    HashSet<uint> traceSet; double traceFrom, traceTo; string traceExe; readonly Dictionary<uint, int> traceSeen = new();
    public void SetTrace(string spec) {
        var a = spec.Split(','); traceExe = a[0]; traceFrom = double.Parse(a[1]); traceTo = double.Parse(a[2]); int max = int.Parse(a[3]); traceSet = new(System.IO.File.ReadAllLines(string.Join(",", a[4..])).Where(x => x.Trim() != "").Select(x => Convert.ToUInt32(x.Trim(), 16)));
        traceHit = p => { int c = traceSeen[p] = traceSeen.GetValueOrDefault(p) + 1; if (c <= max) Log($"TRACE {p:x} r0={Cpu.R[0]:x} r2={Cpu.R[2]:x} r3={Cpu.R[3]:x} r4={Cpu.R[4]:x} r5={Cpu.R[5]:x} r6={Cpu.R[6]:x} r7={Cpu.R[7]:x} from {Cpu.pr:x} text: {Texts()}{(Opts.Contains("tracemem") ? $" r4: {Peek(Cpu.R[4])} r5: {Peek(Cpu.R[5])}" : "")}"); };
        string Peek(uint a) { try { return Convert.ToHexString(Read(a, 80)); } catch { return "-"; } }
    }
    // texts that r4..r6 lead to, up to four pointers away
    string Texts() {
        var found = new List<string>(); var seen = new HashSet<uint>(); var todo = new Queue<(uint a, int d)>(); for (int i = 4; i < 7; i++) todo.Enqueue((Cpu.R[i], 0));
        while (todo.Count > 0 && seen.Count < 60000 && found.Count < 400) {
            var (a, d) = todo.Dequeue(); if (a < 0x10000 || (a & 1) != 0 || !seen.Add(a)) continue; byte[] m; try { m = Read(a, 96); } catch { continue; }
            int n = 0; while (n < 47 && m[2 * n + 1] == 0 && m[2 * n] >= 32 && m[2 * n] < 127) n++;
            if (n >= 3) { string t = System.Text.Encoding.Unicode.GetString(m, 0, 2 * n); if (!found.Contains(t) && !t.StartsWith('_')) found.Add(t); continue; }
            if (d < 4 && (a & 3) == 0) for (int i = 0; i < 96; i += 4) todo.Enqueue((BitConverter.ToUInt32(m, i), d + 1));
        }
        return string.Join(" | ", found);
    }
    // for the window: Pump runs once per scheduling round, Pace waits while every thread is idle and returns the new virtual time
    public Action Pump; public Func<double, double> Pace;
    public void RunAll(double maxMs, double maxWallSec) {
        double end = Now + maxMs; BeginImage(); var sw = System.Diagnostics.Stopwatch.StartNew(); long tick = 0; const int Q = 20000;
        while (Threads.Count > 0 && Now < end && !Quit) {
            if ((++tick & 1023) == 0 && sw.Elapsed.TotalSeconds > maxWallSec) { Log("== wall time limit"); break; }
            if (!Taking) { Device.Tick(this); Pump?.Invoke(); }
            Thr best = null; double soon = double.PositiveInfinity;
            foreach (var t in Threads.ToArray()) {
                if (t.St == TState.Blocked) {
                    Cur = t; Switch(t.P); var cc = t.C; Cpu.Load(cc); bool w = t.Wake != null && t.Wake();
                    if (!w && Now >= t.Deadline) { w = true; cc.R[0] = t.TimeoutResult; }
                    Cpu.Save(cc);
                    if (w) { t.St = t.Suspend > 0 ? TState.Suspended : TState.Ready; t.Wake = null; t.Deadline = double.PositiveInfinity; } else soon = Math.Min(soon, t.Deadline);
                }
                if (t.St == TState.Ready && (best == null || t.Prio < best.Prio || t.Prio == best.Prio && t.LastRun < best.LastRun)) best = t;
            }
            if (best == null) { Cur = null; double nx = Taking ? soon : Math.Min(soon, Device.NextEvent(this)); if (Pace != null && !Taking) { IdleMs += Math.Max(0.01, Pace(nx) - Now); continue; } if (double.IsInfinity(nx)) { Log("== deadlock: every thread waits forever"); break; } IdleMs += Math.Max(0.01, nx - Now); continue; }
            SetWatch(best.P);
            Cur = best; best.LastRun = tick; Switch(best.P); Cpu.Load(best.C); Cpu.W32(0xD800, best.Tls); Cpu.W32(0xD808, best.Id); Cpu.W32(0xD80C, best.P.Id); long s0 = Cpu.Steps;
            try { Cpu.Run(Q); Cpu.Save(best.C); }
            catch (GuestFault g) when (Cpu.CurPc >= 0xf0000000 && g.Addr == Cpu.CurPc) { if (SystemCall(Cpu.CurPc)) { if (Cur.St != TState.Blocked) { Cpu.pc = Cpu.pr; } Cpu.Save(best.C); continue; }       // kernel call with no stand-in: log it, return 0
                string w = Where(Cpu.pr); if (traps.TryAdd(w, 0)) { Log($"!! kernel call {Cpu.CurPc:x} not implemented, from {w} args {Cpu.R[4]:x} {Cpu.R[5]:x} {Cpu.R[6]:x} {Cpu.R[7]:x}"); Cpu.Save(best.C); StackDump(best, 3); Console.WriteLine("unimplemented kernel call from " + w); } traps[w]++; Cpu.R[0] = 0; Cpu.pc = Cpu.pr; Cpu.Save(best.C);
            }
            catch (Exception x) when (x is GuestFault || x.GetType() == typeof(Exception) || x is NotImplementedException) { Cpu.Save(best.C); Crash(best, x); }
            best.Used += Cpu.Steps - s0;
        }
        Cur = null; Log($"== stopped after {sw.Elapsed.TotalSeconds:f1} s, {Cpu.Steps / 1000000} M instructions");
    }
    readonly Dictionary<string, int> traps = new();
    public int Crashes; public Action<string, uint> OnEnd;
    void Crash(Thr t, Exception x) {
        Crashes++; Log($"!! CRASH {x.Message} at {Where(Cpu.CurPc)} pr {Where(Cpu.pr)}"); Console.WriteLine($"CRASH {t.P.Exe} [{t.TName}] {x.Message} at {Where(Cpu.CurPc)} pr {Where(Cpu.pr)}");
        Log("   regs " + string.Join(" ", Cpu.R.Select((r, i) => $"r{i}={r:x}"))); if (x is not GuestFault) Log(x.StackTrace); StackDump(t); ExitThread(t, 0xc0000005);
    }
    public void StackDump(Thr t, int max = 24) {
        uint sp = t.C.R[15]; int n = 0; for (uint a = sp & ~3u; a < t.StackHi && n < max; a += 4) { uint v; try { v = Cpu.R32(a); } catch { break; } if ((v & 1) != 0) continue; var m = curP.Mods.FirstOrDefault(q => v >= q.Base + 0x1000 && v < q.Base + q.Size); if (m == null) continue; uint w; try { w = Cpu.R16(v - 4); } catch { continue; } if ((w & 0xf0ff) == 0x400b || w >> 12 == 0xb || (w & 0xf0ff) == 0x0003) { Log("   from " + Where(v)); n++; } }
    }
    public void DumpThreads() { foreach (var p in Procs) if (!p.Dead) Log($"== {p.Exe}: address space {(p.VNext - 0x20000000) >> 20} of 496 MB, heap {(p.HeapNext - 0x02000000) >> 20} MB, handles {H.Count}"); Cur = null; foreach (var t in Threads) { Switch(t.P); Cur = t; Log($"thread {t.TName} {t.St} prio {t.Prio} used {t.Used / 1000}k wait [{t.Why}] pc {Where(t.C.pc)}"); Cpu.Load(t.C); StackDump(t, 8); Cpu.Save(t.C); } Cur = null; }
}
