// Windows without a picture. DirectShow gives each playback a hidden window ("FilterGraphWindow") and passes work between its threads with messages
// to it. Windows of other classes keep the simple treatment in Api.cs: a fixed handle and no messages.
using System;
using System.Collections.Generic;
using System.Linq;
record struct Msg(uint msg, uint wp, uint lp, uint hwnd = 0, uint token = 0);
class Win { public uint Handle, Proc; public Thr T; public readonly Dictionary<int, uint> Long = new(); public int Extra; }
unsafe partial class Kernel {
    readonly Dictionary<uint, Win> wins = new(); readonly Dictionary<(Proc, string), (uint proc, int extra)> winClasses = new(); uint nextWin = 0x200010, nextToken = 1, nextTimer = 1;
    readonly Dictionary<uint, (bool done, uint result)> sent = new(); readonly HashSet<(uint hwnd, uint id, uint gen)> timers = new();
    static bool HasMessages(string cls) => cls == "FilterGraphWindow";
    void AddWin() {
        var c = Cpu; Win W() { if (wins.TryGetValue(c.R[4], out var w)) return w; return null; }
        Hook("RegisterClassW", () => { uint p = c.R[4]; string n = WStr(c.R32(p + 36)); Log("RegisterClassW " + n); winClasses[(Cur.P, n)] = (c.R32(p + 4), (int)c.R32(p + 12)); Ret(0xc001); });
        Hook("UnregisterClassW", () => Ret(1)); Hook("GetClassInfoW", () => Ret(0));
        Hook("CreateWindowExW", () => {
            string n = c.R[5] > 0xffff ? WStr(c.R[5]) : c.R[5].ToString("x"); Log("CreateWindowExW " + n); if (!HasMessages(n) || !winClasses.TryGetValue((Cur.P, n), out var k)) { Ret(0x00100010); return; }
            var w = new Win { Handle = nextWin, Proc = k.proc, T = Cur, Extra = k.extra }; nextWin += 16; wins[w.Handle] = w; uint cs = HAlloc(Cur.P, 48, true);
            // CREATESTRUCT: parameter, instance, menu, parent, height, width, y, x, style, name, class, extended style
            uint[] v = { Arg(11), Arg(10), Arg(9), Arg(8), Arg(7), Arg(6), Arg(5), Arg(4), c.R[7], c.R[6], c.R[5], c.R[4] }; for (int i = 0; i < 12; i++) c.W32(cs + 4u * (uint)i, v[i]);
            CallGuest(new() { new[] { w.Proc, w.Handle, 0x81u, 0u, cs } }, r => {
                if (r == 0) { wins.Remove(w.Handle); HFree(Cur.P, cs); Ret(0); return; }
                CallGuest(new() { new[] { w.Proc, w.Handle, 1u, 0u, cs } }, r2 => { HFree(Cur.P, cs); if (r2 == 0xffffffff) { wins.Remove(w.Handle); Ret(0); } else Ret(w.Handle); });
            });
        });
        Hook("IsWindow", () => Ret(W() == null ? 0u : 1)); Hook("GetWindowThreadProcessId", () => { var w = W(); if (w != null && c.R[5] != 0) c.W32(c.R[5], w.T.P.Id); Ret(w?.T.Id ?? 0); });
        Hook("DefWindowProcW", () => Ret(c.R[5] == 0x81 ? 1u : 0)); Hook("InSendMessage", () => Ret(0)); Hook("ShowWindow InvalidateRect", () => Ret(1));
        Hook("SetWindowLongW", () => { var w = W(); if (w == null) { Ret(0); return; } int i = (int)c.R[5]; uint old = i == -4 ? w.Proc : w.Long.GetValueOrDefault(i); if (i == -4) w.Proc = c.R[6]; else w.Long[i] = c.R[6]; Ret(old); });
        Hook("GetWindowLongW", () => { var w = W(); int i = (int)c.R[5]; Ret(w == null ? 0 : i == -4 ? w.Proc : w.Long.GetValueOrDefault(i)); });
        Hook("PostMessageW", () => { var w = W(); var t = c.R[4] == 0 ? Cur : w?.T; if (t == null) { Fail(1400); return; } t.Msgs.Enqueue(new(c.R[5], c.R[6], c.R[7], c.R[4])); Ret(1); });
        Hook("SendMessageW", () => {
            var w = W(); if (w == null) { Fail(1400); return; } if (w.T == Cur) { CallGuest(new() { new[] { w.Proc, w.Handle, c.R[5], c.R[6], c.R[7] } }, Ret); return; }
            uint k = nextToken++; w.T.Msgs.Enqueue(new(c.R[5], c.R[6], c.R[7], w.Handle, k)); sent[k] = default;      // answered when the other thread dispatches it
            Block("SendMessage", () => { if (sent.TryGetValue(k, out var s) && !s.done && w.T.St != TState.Dead && wins.ContainsKey(w.Handle)) return false; sent.Remove(k); Ret(s.result); return true; }, 0xffffffff, 0);
        });
        Hook("TranslateMessage", () => Ret(0));
        Hook("DispatchMessageW", () => {
            uint p = c.R[4], h = c.R32(p), k = c.R32(p + 24); if (!wins.TryGetValue(h, out var w)) { Ret(0); return; } bool wait = k != 0 && sent.ContainsKey(k);
            if (c.R32(p + 4) == 0x113 && c.R32(p + 12) != 0) { CallGuest(new() { new[] { c.R32(p + 12), h, 0x113u, c.R32(p + 8), (uint)(long)Uptime } }, Ret); return; }
            CallGuest(new() { new[] { w.Proc, h, c.R32(p + 4), c.R32(p + 8), c.R32(p + 12) } }, r => { if (wait) sent[k] = (true, r); Ret(r); });
        });
        Hook("DestroyWindow", () => { var w = W(); if (w == null) { Fail(1400); return; } CallGuest(new() { new[] { w.Proc, w.Handle, 2u, 0u, 0u }, new[] { w.Proc, w.Handle, 0x82u, 0u, 0u } }, _ => { wins.Remove(w.Handle); timers.RemoveWhere(t => t.hwnd == w.Handle); Ret(1); }); });
        Hook("PostQuitMessage", () => Cur.Msgs.Enqueue(new(0x12, c.R[4], 0)));
        Hook("SetTimer", () => {
            uint h = c.R[4], id = c.R[5], fn = c.R[7]; double ms = Math.Max(1, c.R[6]); var t = h == 0 ? Cur : W()?.T; if (t == null) { Fail(1400); return; } if (h == 0) id = 0x7000 + nextTimer;
            uint gen = nextTimer++; timers.RemoveWhere(x => x.hwnd == h && x.id == id); timers.Add((h, id, gen));
            void Tick() { if (!timers.Contains((h, id, gen)) || t.St == TState.Dead) return; if (!t.Msgs.Any(m => m.msg == 0x113 && m.wp == id && m.hwnd == h)) t.Msgs.Enqueue(new(0x113, id, fn, h)); Device.Later(Now + ms, Tick); }
            Device.Later(Now + ms, Tick); Ret(id == 0 ? 1 : id);
        });
        Hook("KillTimer", () => { uint h = c.R[4], id = c.R[5]; Ret(timers.RemoveWhere(x => x.hwnd == h && x.id == id) > 0 ? 1u : 0); });
        Hook("FreeLibraryAndExitThread", () => { redirected = true; ExitThread(Cur, c.R[5]); });
    }
}
