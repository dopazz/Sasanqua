// Creating COM objects without the system's COM service (which is not running here): look the class up in the registry, load its DLL, ask its class
// factory. All classes the programs use live in DLLs, so nothing more is needed. The rest of ole32.dll runs as it is.
using System;
using System.Collections.Generic;
using System.Linq;
unsafe partial class Kernel {
    static readonly string[] comNames = { "CoInitialize", "CoInitializeEx", "CoUninitialize", "CoCreateInstance" };
    void AddCom() {
        var c = Cpu;
        Hook("CoInitialize CoInitializeEx", () => Ret(0)); Hook("CoUninitialize", () => { });
        Hook("CoCreateInstance", () => {
            uint outer = c.R[5], iid = c.R[7], to = Arg(4); var id = new Guid(Read(c.R[4], 16)); if (to != 0) c.W32(to, 0);
            var key = Reg.Find(Reg.LM, "CLSID\\" + id.ToString("B") + "\\InprocServer32", false) ?? Reg.Find(Reg.LM, "SOFTWARE\\Classes\\CLSID\\" + id.ToString("B") + "\\InprocServer32", false);
            string dll = key == null ? null : key.Val.Where(v => v.Key is "" or "Default").Select(v => System.Text.Encoding.Unicode.GetString(v.Value.data).TrimEnd('\0')).FirstOrDefault();
            var fresh = new List<Module>(); var m = dll == null ? null : LoadMod(Cur.P, dll, fresh);
            if (m == null || !m.Exp.TryGetValue("DllGetClassObject", out uint get)) { Log($"CoCreateInstance {id:B}: {(dll == null ? "not registered" : dll + " has no such object")}"); Ret(0x80040154); return; }
            uint t = HAlloc(Cur.P, 40, true), pf = t + 32; Write(t, id.ToByteArray()); Write(t + 16, new Guid("00000001-0000-0000-C000-000000000046").ToByteArray());
            var calls = fresh.Select(x => new[] { x.Base + x.Entry, x.Base, 1u, 0u }).ToList(); calls.Add(new[] { get, t, t + 16, pf });
            CallGuest(calls, r => {
                uint f = c.R32(pf); if (r != 0 || f == 0) { Log($"CoCreateInstance {id:B} in {dll}: no factory ({r:x})"); HFree(Cur.P, t); Ret(r != 0 ? r : 0x80040111); return; }
                CallGuest(new() { new[] { c.R32(c.R32(f) + 12), f, outer, iid, to } }, r2 => {
                    Log($"CoCreateInstance {id:B} in {dll} -> {r2:x}"); HFree(Cur.P, t); CallGuest(new() { new[] { c.R32(c.R32(f) + 8), f } }, _ => Ret(r2));
                });
            });
        });
    }
}
