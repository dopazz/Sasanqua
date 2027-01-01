// Fake device drivers. The base class accepts everything, returns zeros and logs what was asked.
using System;
using System.Collections.Generic;
using System.Linq;
unsafe class Device {
    static readonly Dictionary<string, Device> open = new(StringComparer.OrdinalIgnoreCase); public static readonly HashSet<string> Absent = new(StringComparer.OrdinalIgnoreCase);
    public string Name; readonly Dictionary<uint, int> seen = new();
    public static Dtd Display; public static Sub Second; public static Sys Power;
    public static void Init(Kernel k) { open.Clear(); later.Clear(); Lgd.Reset(k); Phys.Clear(); open["SYS1:"] = Power = new Sys { Name = "SYS1:" }; open["DSK7:"] = new Card { Name = "DSK7:" }; open["WLM1:"] = new Wlm { Name = "WLM1:" }; open["SDC1:"] = new SdBus { Name = "SDC1:" }; open["DTD1:"] = Display = new Dtd { Name = "DTD1:" }; open["SUB2:"] = Second = new Sub { Name = "SUB2:" }; Second.Start(k); open["IPD1:"] = new Ipd { Name = "IPD1:" }; open["SDC4:"] = new Sdc { Name = "SDC4:" }; open["CAN1:"] = new Can { Name = "CAN1:" }; open["VPU1:"] = new Vpu { Name = "VPU1:" }; }
    public static void Add(string n, Device d) { if (d == null) open.Remove(n); else open[n] = d; }
    protected static readonly List<(double at, Action act)> later = new(); public static void Later(double at, Action a) => later.Add((at, a));
    public virtual void Opened(Kernel k) { }
    public virtual void Seek(Kernel k, int by, uint how) => k.Ret(0);
    public static Device Open(Kernel k, string n) { if (n.Equals("DRF1:", StringComparison.OrdinalIgnoreCase)) { Guide.Keep(k); Model.Keep(k); Passed.Keep(k); return new Drf { Name = "DRF1:" }; } if (Absent.Contains(n)) return null; if (n.Equals("LGD1:", StringComparison.OrdinalIgnoreCase)) return new Lgd { Name = "LGD1:" }; if (!open.TryGetValue(n, out var d)) open[n] = d = new Device { Name = n }; d.Opened(k); return d; }
    public static void Tick(Kernel k) { Display?.OnTick(k); for (int i = later.Count - 1; i >= 0; i--) if (later[i].at <= k.Now) { var a = later[i].act; later.RemoveAt(i); a(); } }
    public static double NextEvent(Kernel k) { double d = Display.Next(k); foreach (var l in later) d = Math.Min(d, l.at); return d; }
    public virtual void Read(Kernel k, uint buf, uint n, uint pr) { if (Name == "SRD1:") { if (pr != 0) k.Cpu.W32(pr, 0); k.Block("read " + Name, () => false, 100, 1); return; }      // motion sensors: nothing new, but never wait for good, or the unit cannot shut down
        k.Log($"{Name} read {n}: waits for data"); if (pr != 0) k.Cpu.W32(pr, 0); k.Block("read " + Name, () => false, 0xffffffff, 0); }
    public virtual void Write(Kernel k, uint buf, uint n, uint pr) { k.Log($"{Name} write {n}: {Hex(k, buf, n)}"); if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); }
    protected static string Hex(Kernel k, uint p, uint n) => p == 0 || n == 0 ? "-" : Convert.ToHexString(k.Read(p, Math.Min(n, 48)));
    protected void Note(Kernel k, uint code, uint ib, uint il, uint ob, uint ol) { int c = seen[code] = seen.GetValueOrDefault(code) + 1; if (c <= 6 || c % 1000 == 0) k.Log($"{Name} ioctl {code:x} in {il}: {Hex(k, ib, il)} out {ol} from {k.Where(k.Cpu.pr)}{(c > 1 ? $" (#{c})" : "")}"); }
    public virtual void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) { Note(k, code, ib, il, ob, ol); if (ob != 0) k.Fill(ob, 0, ol); if (pr != 0) k.Cpu.W32(pr, ol); k.Ret(1); }
}
// wlan_misc.dll: which wireless module there is. 1 = Bluetooth only, as in a 2015 CR-V EX-L; 0 = with Wi-Fi, only with the option "wifi"
class Wlm : Device { public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) { base.Ioctl(k, dev, code, ib, il, ob, ol, pr); if (code == 0xf9000004 && ob != 0 && ol >= 4 && !k.Opts.Any(x => x == "wifi" || x.StartsWith("wifi="))) k.Cpu.W32(ob, 1); } }
// iPodAtc.dll: Apple's authentication chip. There is none here: all its registers read 0, so its certificate has length 0. If reads failed instead, CarPlay.exe would not start.
class Ipd : Device { public override void Read(Kernel k, uint buf, uint n, uint pr) { k.Fill(buf, 0, n); if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); } }
// resume_load.dll: opening it loads the USB drivers, then sets EVT_WAIT_SNAP, which Startup.exe waits for
class Sdc : Device { public override void Opened(Kernel k) => Later(k.Now + 300, () => { var e = k.NamedEvent("EVT_WAIT_SNAP", true); e.Set = true; k.Log("SDC4: delayed drivers loaded, EVT_WAIT_SNAP set"); }); }
