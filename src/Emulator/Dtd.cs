// Stand-in for DTD.dll, the display driver: graphics memory, Renesas display unit (DU) registers, locks, vertical sync and frame flips.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;

// Physical memory. The graphics area (32 MB) is one block; other addresses get pages when first mapped.
unsafe static class Phys {
    public const uint Base = 0x131c0000, Size = 0x02000000; public static readonly byte* Mem = Alloc(Size); static readonly Dictionary<uint, nint> other = new();
    static byte* Alloc(uint n) { byte* p = (byte*)NativeMemory.AlignedAlloc(n, 4096); NativeMemory.Clear(p, n); return p; }
    public static void Clear() { NativeMemory.Clear(Mem, Size); foreach (nint p in other.Values) NativeMemory.Clear((void*)p, 4096); }
    public static bool Has(uint a, uint n = 1) => a >= Base && a - Base <= Size - n;
    // The flash chip (8 MB from 0) and SYS.dll's battery-backed 64 KB: a mapping gets a copy of what they hold at that moment. Order of the chip's sections from the table in DRF.dll
    // (df2e1020): 18 that the driver keeps to itself (boot loader, splash, boot records; unknown here, so ff), then these.
    static readonly (int Kind, int Count)[] chip = { (1, 6), (2, 2), (1, 24), (0, 78) };
    static byte[] Stored(uint a) {
        if (a >> 16 == 0x17ff) return Store.Part("sram", 0); if (a >= 0x800000) return null; int s = (int)(a >> 16) - 18, one = 0;
        foreach (var (kind, count) in chip) { if (s >= 0 && s < count) return Store.Part($"flash_{kind}_{s + (kind == 1 ? one : 0)}", 0xff); s -= count; if (kind == 1) one += count; } return null;
    }
    static nint Copied(uint a) { if (!other.TryGetValue(a, out var p)) other[a] = p = (nint)Alloc(4096); var to = new Span<byte>((void*)p, 4096); var m = Stored(a); if (m == null) to.Fill(0xff); else m.AsSpan((int)(a & 0xf000), 4096).CopyTo(to); return p; }
    public static nint Page(uint a) { a &= ~0xfffu; if (Has(a)) return (nint)(Mem + (a - Base)); if (a < 0x800000 || a >> 16 == 0x17ff) return Copied(a); if (!other.TryGetValue(a, out var p)) other[a] = p = (nint)Alloc(4096); return p; }
    public static void MapTo(Proc p, uint va, uint pa, uint size) { for (uint o = 0; o < (pa & 0xfff) + size; o += 4096) p.Pt[(va >> 12) + (o >> 12)] = Page(pa + o); }
    public static uint R32(uint a) => Has(a, 4) ? *(uint*)(Mem + (a - Base)) : 0;
}

// PhysicalMemory.dll: a kernel API set named "Phy3" with six calls
unsafe partial class Kernel {
    const uint PhySet = 0x7d; 
    // Kernel call fffff9cd (process, kind, module, to, size 84): the short form of a program file's header. Kind 0: "module" is any address inside it, 1: its handle (0: the .exe).
    // coredll's own start-up and its exception unwinder use it.
    bool ModuleHeader() {
        var c = Cpu; uint kind = c.R[5], h = c.R[6], to = c.R[7]; if (kind > 1 || Arg(4) != 84) return false;
        var m = kind == 0 ? Cur.P.Mods.FirstOrDefault(x => h >= x.Base && h - x.Base < x.Size) : h == 0 ? Cur.P.Mods.FirstOrDefault(x => x.Name.Equals(Cur.P.Exe, StringComparison.OrdinalIgnoreCase)) : Cur.P.Mods.FirstOrDefault(x => x.Base == h);
        if (m == null) { Fail(126, 0); return true; }
        int pe = BitConverter.ToInt32(m.Raw, 60), o = pe + 24; uint U(int at) => BitConverter.ToUInt32(m.Raw, at);
        c.W16(to, BitConverter.ToUInt16(m.Raw, pe + 6)); c.W16(to + 2, U(o + 48) & 0xff | (U(o + 48) >> 16 & 0xff) << 8); c.W32(to + 4, U(o + 72)); c.W32(to + 8, m.Base); c.W32(to + 12, m.Size); c.W32(to + 16, 0); c.W32(to + 20, 0); c.W32(to + 24, U(pe + 8));
        for (uint i = 0; i < 14; i++) c.W32(to + 28 + 4 * i, U(o + 96 + 4 * (int)i));      // export, import, resource, exception, security, relocation, debug: address and size
        Ret(1); return true;
    }
    bool SystemCall(uint trap) {
        if (trap == 0xfffff9cd) return ModuleHeader();
        if (trap == 0xfffffcff && Cpu.R[5] == 1) { FileTime(Cpu.R[4], Clock); Ret(1); return true; }      // the time as FILETIME (start value of the stack check)
        if (trap == 0xfffffdc1 && Cpu.R[4] is (0 or 0x42)) { var x0 = Cur.P.Mods.First(q => q.Name.Equals(Cur.P.Exe, StringComparison.OrdinalIgnoreCase)).Raw; int v = BitConverter.ToInt32(x0, 60) + 72; Ret((uint)(BitConverter.ToUInt16(x0, v) << 16 | BitConverter.ToUInt16(x0, v + 2))); return true; }      // GetProcessVersion: below 7 coredll turns on old behaviour
        if (trap == 0xfffff9ed && Cpu.R[4] == 0x42) { var r = Cpu.R; uint va = r[5] != 0 ? r[5] : VAlloc(Cur.P, r[6]); if ((r[7] & 0x1000) != 0) Map(Cur.P, va, r[6]); Ret(va); return true; }      // VirtualAlloc for coredll's own heap
        uint x = (0xfffffe01 - trap) >> 1; if (x >> 8 != PhySet) return false; var c = Cpu;
        switch (x & 0xff) {
            case 2: { uint pa = c.R[4], n = c.R[5], va = VAlloc(Cur.P, n + (pa & 0xfff)); Cur.P.VSize.Remove(va); Phys.MapTo(Cur.P, va, pa, n); Device.Display.Mapped(Cur.P, pa, n); Log($"map physical {pa:x} size {n:x} at {va:x}"); Ret(va + (pa & 0xfff)); break; }
            case 4: { uint va = c.R[4], pa = c.R[5], n = c.R[6]; Cur.P.VSize.Remove(va); Phys.MapTo(Cur.P, va, pa, n); Device.Display.Mapped(Cur.P, pa, n); Log($"map physical {pa:x} size {n:x} at given address {va:x}"); Ret(va == 0 ? 0 : va + (pa & 0xfff)); break; }
            default: Ret(1); break;      // free, cache and lock calls
        }
        return true;
    }
}

unsafe class Dtd : Device {
    public readonly uint[] Reg = new uint[0x30c];
    readonly bool[] dsp = new bool[8], alpha = new bool[2]; bool rend; readonly int[] state = new int[8]; readonly bool[] flip = new bool[8];
    double vsync = 5000; const double Frame = 1000.0 / 60; public int Shots, Flips, Lists; bool dirty; double lastShot; Kernel K;
    const int DSSR = 0x172, DPPR = 0x176;
    // A program that has the picture memory itself (0x143c0000 on) can draw without telling the driver; the screen shows it anyway, so look regularly.
    Proc direct; double nextDirect; public void Mapped(Proc p, uint pa, uint n) { if (pa + n > 0x143c0000 && pa < 0x151c0000) { direct = p; nextDirect = 0; } }
    static int P(int plane, int r) => 0x197 + 22 * plane + r;      // r: 0 mode, 1 stride, 2 alpha, 3 width, 4 height, 5 x, 6 y, 7..9 frame addresses, 10 11 start x y

    public void OnTick(Kernel k) {
        K = k; if (k.Now < vsync) return; vsync = Math.Max(vsync + Frame, k.Now);
        if (direct != null && k.Now >= nextDirect) { dirty = true; nextDirect = k.Now + (OnFrame != null ? 100 : 1000); if (direct.Dead) direct = null; }
        for (int i = 0; i < 8; i++) {
            if (flip[i]) { Reg[DSSR] ^= 1u << 16 + i; flip[i] = false; dirty = true; Flips++; }
            if (state[i] == 2) { dsp[i] = false; state[i] = 0; }
        }
        if (OnFrame != null) { if (dirty && Environment.TickCount64 - lastFrame >= 30) { dirty = false; lastFrame = Environment.TickCount64; OnFrame(Compose(out _)); } return; }
        if (dirty && k.Now - lastShot > 250) { dirty = false; lastShot = k.Now; Shot($"screen_{++Shots:d3}_{k.Now - 5000:f0}ms.png"); }
    }
    public Action<byte[]> OnFrame; long lastFrame;      // the window takes frames (800 x 480, red green blue) instead of picture files
    public double Next(Kernel k) => dirty || direct != null || flip.Any(x => x) || state.Any(x => x == 2) ? vsync : double.PositiveInfinity;

    void Lock(Kernel k, string why, bool[] a, int i) => k.Block(why, () => { if (a[i]) return false; a[i] = true; k.Ret(1); return true; }, 0xffffffff, 0);
    void SetReg(Kernel k, uint r, uint v, uint mask) { if (r >= Reg.Length) { k.Log($"DTD1: register {r:x} out of range"); return; } Reg[r] = Reg[r] & ~mask | v & mask; if (r >= 0x170) { k.Log($"DTD1: reg {r:x} = {Reg[r]:x}"); dirty = true; } }

    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        var c = k.Cpu; K = k; uint I(uint o) => c.R32(ib + o); void O(uint o, uint v) { if (ob != 0 && o + 4 <= ol) c.W32(ob + o, v); } void Done(uint n) { if (pr != 0) c.W32(pr, n); k.Ret(1); }
        if (code != 0x8000002c && code != 0x80000030) Note(k, code, ib, il, ob, ol);
        switch (code) {
            case 0x80000004: SetReg(k, I(0), I(4), I(8)); Done(0); break;
            case 0x80000008: for (uint n = I(0), i = 0; i < n; i++) SetReg(k, I(4 + 12 * i), I(8 + 12 * i), I(12 + 12 * i)); Done(0); break;
            case 0x8000000c: O(0, I(0) < Reg.Length ? Reg[I(0)] : 0); Done(4); break;
            case 0x80000010: { uint n = I(0); for (uint i = 1; i <= n; i++) O(4 * i, I(4 * i) < Reg.Length ? Reg[I(4 * i)] : 0); O(0, n); Done(4 * n + 4); break; }
            case 0x80000018: { uint v = Reg[DSSR]; O(0, v >> 16 & 0xff); O(4, v >> 28 & 3); O(8, v >> 24 & 3); Done(12); break; }
            case 0x80000020: { uint[] s = { 6, 0, 0, 0x8000, 0x8000, 0, 0, 0x131c0000, 0x01200000, 0, 0, 0, 0, 0, 0, 8, 2 }; k.Fill(ob, 0, ol); for (uint i = 0; i < s.Length; i++) O(4 * i, s[i]); Done(128); break; }
            case 0x80000058: O(0, 0x143c0000); O(4, 0x00e00000); Done(8); break;
            case 0x8000002c: k.Block("drawing lock", () => { if (rend) return false; rend = true; k.Ret(1); return true; }, 0xffffffff, 0); break;
            case 0x80000030: rend = false; Done(0); break;
            case 0x80000034: Lock(k, $"plane {c.R8(ib) - 1} lock", dsp, (int)(c.R8(ib) - 1 & 7)); break;
            case 0x80000038: dsp[c.R8(ib) - 1 & 7] = false; Done(0); break;
            case 0x80000060: Lock(k, "alpha lock", alpha, (int)(c.R8(ib) & 1)); break;
            case 0x80000064: alpha[c.R8(ib) & 1] = false; Done(0); break;
            case 0x80000014: Render(k, ib); O(0, 0); Done(4); break;
            case 0x8000005c: Reg[72] = I(0); Reg[80] = I(4); Reg[92] = I(8); Lists++; Gp.Run(k, this, I(0)); for (uint i = 0; i < 2; i++) if (I(12 + 4 * i) == 1) alpha[i] = false; rend = false; O(0, 0); Done(4); break;
            default: if (ob != 0) k.Fill(ob, 0, ol); if (pr != 0) c.W32(pr, ol); k.Ret(1); break;
        }
    }
    // input: list address, two engine registers, optional border register, then for each of 8 planes: kind, flip, move, x, y, alpha plane, alpha, unlock, wait for flip, enable
    void Render(Kernel k, uint ib) {
        var c = k.Cpu; uint list = c.R32(ib); if (c.R32(ib + 12) == 1) Reg[248] = c.R32(ib + 16);
        if (list != 0) { Reg[72] = list; Reg[80] = c.R32(ib + 4); Reg[92] = c.R32(ib + 8); Lists++; Gp.Run(k, this, list); }
        for (int i = 0; i < 8; i++) {
            uint b = ib + 20 + 40 * (uint)i; uint B(uint o) => c.R32(b + o); int sh = 4 * i;
            if (B(0) == 0xffffffff) Reg[DPPR] &= ~(15u << sh); else if (B(0) == 1) Reg[DPPR] = Reg[DPPR] & ~(15u << sh) | (uint)(8 | i) << sh;
            if (B(8) == 1) { Reg[P(i, 10)] = B(12); Reg[P(i, 11)] = B(16); }
            if (B(20) + 1 > 1) { if (B(20) <= 2) { Reg[P(i, 2)] = B(20) - 1 | 0x700; Reg[P(i, 0)] = Reg[P(i, 0)] & ~0x7080u | 0x1000; } } else if (B(20) == 0) { Reg[P(i, 2)] = B(24); Reg[P(i, 0)] = Reg[P(i, 0)] & ~0x7080u | (B(24) == 255 ? 0 : 0x1000u); }
            if (B(4) == 1) flip[i] = true; if (B(36) != 0 && B(28) == 1) { if (B(32) == 1) state[i] = 2; else dsp[i] = false; }
        }
        if (list != 0) rend = false; dirty = true;
    }

    // ---- picture ----
    public void Shot(string name) { var px = Compose(out string info); Png(Path.Combine(K.Out, name), px, 800, 480); K.Log($"== picture {name}: planes{(info == "" ? " none" : info)}"); }
    int camera; bool lines = true;      // a camera's picture lies behind the unit's own graphics; the lines over the LaneWatch picture are the camera's own
    public int Camera { set { camera = value; dirty = true; } } public bool LaneLines { set { lines = value; dirty = true; } }      // the picture source the second processor was told: 6 backup camera, 7 LaneWatch, anything else no camera
    byte[] Compose(out string info) {
        const int W = 800, H = 480; var px = camera == 6 ? (byte[])(Backup.Picture ??= Backup.Draw()).Clone() : camera == 7 ? (byte[])LaneWatch.Picture(lines).Clone() : new byte[W * H * 3]; info = camera == 6 ? " [backup camera]" : camera == 7 ? " [LaneWatch]" : ""; bool lowest = camera is not (6 or 7);
        for (int pri = 7; pri >= 0; pri--) {
            uint nib = Reg[DPPR] >> 4 * pri & 15; if ((nib & 8) == 0) continue; int p = (int)(nib & 7); uint R(int r) => Reg[P(p, r)];
            uint mr = R(0), fmt = mr & 3, stride = R(1), w = R(3), h = R(4), addr = R(7 + (int)(Reg[DSSR] >> 16 + p & 1)), ddcr4 = Reg[P(p, 21)]; int dx = (short)R(5), dy = (short)R(6); uint sx = R(10), sy = R(11);
            bool rgb32 = (ddcr4 & 7) != 0; int bpp = rgb32 ? 4 : fmt == 0 ? 1 : 2; bool blend = (mr & 0x3000) == 0x1000; uint al = R(2) & 0xff; bool fromPixel = blend && rgb32; if (lowest) blend = fromPixel = false; lowest = false;      // nothing lies behind the lowest plane, so show it solid
            info += $" [plane {p} mode {mr:x} ddcr4 {ddcr4:x} stride {stride} {w}x{h} at {dx},{dy} from {addr:x}+{sx},{sy} alpha {R(2):x}]";
            for (int y = 0; y < h && y + dy < H; y++) for (int x = 0; x < w && x + dx < W; x++) {
                if (x + dx < 0 || y + dy < 0) continue; uint a = addr + ((uint)(y + sy) * stride + (uint)x + sx) * (uint)bpp; if (!Phys.Has(a, 4)) continue; byte* q = Phys.Mem + (a - Phys.Base); int r, g, b, A = 255;
                if (bpp == 4) { b = q[0]; g = q[1]; r = q[2]; if (fromPixel) A = q[3]; } else if (bpp == 2) { int v = *(ushort*)q; if (fmt == 2) { r = (v >> 10 & 31) * 255 / 31; g = (v >> 5 & 31) * 255 / 31; b = (v & 31) * 255 / 31; } else { r = (v >> 11) * 255 / 31; g = (v >> 5 & 63) * 255 / 63; b = (v & 31) * 255 / 31; } } else r = g = b = q[0];
                if (blend && !fromPixel) A = (int)al; int o = ((y + dy) * W + x + dx) * 3; px[o] = (byte)((r * A + px[o] * (255 - A)) / 255); px[o + 1] = (byte)((g * A + px[o + 1] * (255 - A)) / 255); px[o + 2] = (byte)((b * A + px[o + 2] * (255 - A)) / 255);
            }
        }
        return px;
    }
    public void Surface(string name, uint a, uint stride, bool c32) { const int W = 800, H = 480; var px = new byte[W * H * 3]; if (stride > 4096) return; for (uint y = 0; y < H; y++) for (uint x = 0; x < Math.Min(W, stride); x++) { uint t = a + (y * stride + x) * (c32 ? 4u : 2u); if (!Phys.Has(t, 4)) continue; byte* q = Phys.Mem + (t - Phys.Base); uint o = (y * W + x) * 3; if (c32) { px[o] = q[2]; px[o + 1] = q[1]; px[o + 2] = q[0]; } else { int v = *(ushort*)q; px[o] = (byte)((v >> 11) * 255 / 31); px[o + 1] = (byte)((v >> 5 & 63) * 255 / 63); px[o + 2] = (byte)((v & 31) * 255 / 31); } } Png(Path.Combine(K.Out, name), px, W, H); }
    public static void Png(string file, byte[] rgb, int w, int h) {
        using var f = File.Create(file); f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string t, byte[] d) { var b = System.Text.Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); f.Write(BE((uint)d.Length)); f.Write(b); uint c = 0xffffffff; foreach (byte x in b) { c ^= x; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? c >> 1 ^ 0xedb88320 : c >> 1; } f.Write(BE(~c)); }
        static byte[] BE(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        Chunk("IHDR", BE((uint)w).Concat(BE((uint)h)).Concat(new byte[] { 8, 2, 0, 0, 0 }).ToArray()); var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) for (int y = 0; y < h; y++) { z.WriteByte(0); z.Write(rgb, y * w * 3, w * 3); }
        Chunk("IDAT", ms.ToArray()); Chunk("IEND", Array.Empty<byte>());
    }
}
