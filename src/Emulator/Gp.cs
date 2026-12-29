// The 2D graphics engine (Renesas 2DG): follows command lists in graphics memory and draws into it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
unsafe static class Gp {
    static StreamWriter w; static int n, kept; static double? from; static bool log; static readonly Dictionary<uint, int> ops = new(); public static readonly uint[] G = new uint[0x400];   // engine registers, by offset / 4
    static int surf; static uint pc; static int ox, oy; static Kernel K;
    static uint R(uint i) => Phys.R32(pc + 4 * i); static int Hi(uint v) => (short)(v >> 16); static int Lo(uint v) => (short)v;
    static void L(string s) { if (log) w.WriteLine(s); }
    public static void Reset() { w?.Dispose(); w = null; n = kept = 0; from = null; ops.Clear(); Array.Clear(G); K = null; D = null; }
    static void Unknown(string what) { ops[R(0)] = ops.GetValueOrDefault(R(0)) + 1; if (ops[R(0)] > 3) return; string s = $"{pc:x} ??? {what} " + string.Join(" ", Enumerable.Range(0, 24).Select(i => R((uint)i).ToString("x8"))); w.WriteLine(s); K.Log("!! 2DG command " + s); }

    // ---- target ----
    static bool C32 => (G[0xc0 / 4] & 0x00300000) != 0; static int x0, y0, x1, y1;
    static void Clip() { (x0, y0, x1, y1) = (0, 0, Hi(G[0xd0 / 4]), Lo(G[0xd0 / 4])); if (userClip) { uint a = G[0xd4 / 4], b = G[0xd8 / 4]; x0 = Math.Max(x0, Hi(a)); y0 = Math.Max(y0, Lo(a)); x1 = Math.Min(x1, Hi(b)); y1 = Math.Min(y1, Lo(b)); }
        if (relClip) { uint a = G[0xdc / 4], b = G[0xe0 / 4]; x0 = Math.Max(x0, Hi(a) + ox); y0 = Math.Max(y0, Lo(a) + oy); x1 = Math.Min(x1, Hi(b) + ox); y1 = Math.Min(y1, Lo(b) + oy); } }
    static bool userClip, relClip;
    static void Put(int x, int y, uint argb, int a) {
        if (x < x0 || y < y0 || x > x1 || y > y1 || a <= 0) return; uint t = G[0x50 / 4] + ((uint)y * G[0x5c / 4] + (uint)x) * (C32 ? 4u : 2u); if (!Phys.Has(t, 4)) return; byte* p = Phys.Mem + (t - Phys.Base);
        if (C32) { if (a >= 255) { *(uint*)p = argb; return; } for (int i = 0; i < 3; i++) { int s = (int)(argb >> 8 * i & 255); p[i] = (byte)((s * a + p[i] * (255 - a) + 127) / 255); } p[3] = (byte)(a + p[3] * (255 - a) / 255); }
        else { int r = (int)(argb >> 16 & 255), g = (int)(argb >> 8 & 255), b = (int)(argb & 255); ushort* q = (ushort*)p; if (a < 255) { int v = *q; r = (r * a + (v >> 11) * 255 / 31 * (255 - a)) / 255; g = (g * a + (v >> 5 & 63) * 255 / 63 * (255 - a)) / 255; b = (b * a + (v & 31) * 255 / 31 * (255 - a)) / 255; } *q = (ushort)(r >> 3 << 11 | g >> 2 << 5 | b >> 3); }
    }
    // corner-to-corner fill, edges included
    static void Quad(Span<int> px, Span<int> py, Action<int, int> put) {
        int top = int.MaxValue, bot = int.MinValue; foreach (int v in py) { top = Math.Min(top, v); bot = Math.Max(bot, v); }
        for (int y = Math.Max(top, y0); y <= Math.Min(bot, y1); y++) {
            double lo = 1e9, hi = -1e9; for (int i = 0; i < 4; i++) { int j = i + 1 & 3; int ya = py[i], yb = py[j], xa = px[i], xb = px[j]; if (y < Math.Min(ya, yb) || y > Math.Max(ya, yb)) continue; if (ya == yb) { lo = Math.Min(lo, Math.Min(xa, xb)); hi = Math.Max(hi, Math.Max(xa, xb)); } else { double x = xa + (double)(xb - xa) * (y - ya) / (yb - ya); lo = Math.Min(lo, x); hi = Math.Max(hi, x); } }
            for (int x = Math.Max(x0, (int)Math.Round(lo)); x <= Math.Min(x1, (int)Math.Round(hi)); x++) put(x, y);
        }
    }

    // ---- mask ("work") plane: polygons are drawn into it, and commands with flag 0x20 only draw where it is set ----
    const int MW = 2048, MH = 1024; static readonly byte[] mask = new byte[MW * MH];
    static bool Masked(uint op, int x, int y) => (op & 0x20) != 0 && (x < 0 || y < 0 || x >= MW || y >= MH || mask[y * MW + x] == 0);
    static void Trap((int x, int y)[] p) {
        int top = Math.Max(0, p.Min(q => q.y)), bot = Math.Min(MH - 1, p.Max(q => q.y)); var xs = new List<double>();
        for (int y = top; y <= bot; y++) {
            double at = y == p.Max(q => q.y) ? y - 0.01 : y + 0.01; xs.Clear(); for (int i = 0; i + 1 < p.Length; i++) { var (a, b) = (p[i], p[i + 1]); if (a.y == b.y) continue; if (at >= Math.Min(a.y, b.y) && at < Math.Max(a.y, b.y)) xs.Add(a.x + (double)(b.x - a.x) * (at - a.y) / (b.y - a.y)); }
            xs.Sort(); for (int i = 0; i + 1 < xs.Count; i += 2) for (int x = Math.Max(0, (int)Math.Round(xs[i])); x <= Math.Min(MW - 1, (int)Math.Round(xs[i + 1])); x++) mask[y * MW + x] ^= 1;
        }
    }
    // without 0x20000 in register c0 a command does not bring its own transparency: the pixel gets the value in register 98
    static uint Solid(uint col) => (G[0xc0 / 4] & 0x20000) == 0 ? col & 0xffffff | (G[0x98 / 4] & 255) << 24 : col;
    static void Line(int xa, int ya, int xb, int yb, int wd, uint col, int al, Func<double, uint?> at = null, bool alone = false) {
        double dx = xb - xa, dy = yb - ya, len = Math.Sqrt(dx * dx + dy * dy), h = wd / 2.0; int m = wd / 2 + 1; if (len == 0 && !alone) return;      // a repeated corner inside a line adds nothing
        for (int y = Math.Max(-64, Math.Min(ya, yb) - m); y <= Math.Min(2048, Math.Max(ya, yb) + m); y++) for (int x = Math.Max(-64, Math.Min(xa, xb) - m); x <= Math.Min(2048, Math.Max(xa, xb) + m); x++) { double t = len == 0 ? 0 : ((x - xa) * dx + (y - ya) * dy) / len, o = len == 0 ? 0 : Math.Abs((x - xa) * dy - (y - ya) * dx) / len; if (t < -.5 || t > len + .5 || o > h) continue; if (at == null) Put(x, y, col, al); else if (at(t) is uint c) Put(x, y, c, al); }
    }
    static Dtd D;
    static void Tri((float u, float v, int x, int y) a, (float u, float v, int x, int y) b, (float u, float v, int x, int y) c, Action<int, int, float, float> put) {
        double d = (double)(b.x - a.x) * (c.y - a.y) - (double)(c.x - a.x) * (b.y - a.y); if (d == 0) return; bool second = d < 0;      // the shared edge belongs to only one of the two triangles
        for (int y = Math.Max(-2048, Math.Min(a.y, Math.Min(b.y, c.y))); y < Math.Min(4096, Math.Max(a.y, Math.Max(b.y, c.y))); y++) for (int x = Math.Max(-2048, Math.Min(a.x, Math.Min(b.x, c.x))); x < Math.Min(4096, Math.Max(a.x, Math.Max(b.x, c.x))); x++) {
            double X = x + .5 - a.x, Y = y + .5 - a.y, p = (X * (c.y - a.y) - (c.x - a.x) * Y) / d, q = ((b.x - a.x) * Y - X * (b.y - a.y)) / d, r = 1 - p - q; if (p < 0 || q < 0 || r < 0 || second && (p == 0 || q == 0 || r == 0)) continue; put(x, y, (float)(a.u * r + b.u * p + c.u * q), (float)(a.v * r + b.v * p + c.v * q));
        }
    }
    static uint Pixel(uint a, uint stride, int x, int y, bool c32) { uint t = a + ((uint)y * stride + (uint)x) * (c32 ? 4u : 2u); if (!Phys.Has(t, 4)) return 0; if (c32) return *(uint*)(Phys.Mem + (t - Phys.Base)); uint v = *(ushort*)(Phys.Mem + (t - Phys.Base)); return 0xff000000 | (v >> 11) * 255 / 31 << 16 | (v >> 5 & 63) * 255 / 63 << 8 | (v & 31) * 255 / 31; }

    public static void Run(Kernel k, Dtd d, uint list) {
        K = k; D = d; w ??= new StreamWriter(Path.Combine(k.Out, "lists.txt")) { AutoFlush = true }; ++n; log = k.Now >= (from ??= double.Parse(k.Opts.FirstOrDefault(x => x.StartsWith("lists="))?[6..] ?? "0") + 5000) && ++kept <= 200; /* lists=<screen time ms>: where to start writing lists down */ G[0x50 / 4] = d.Reg[80]; G[0x5c / 4] = d.Reg[92]; ox = oy = 0; userClip = relClip = false;
        L($"# list {n} at {list:x} time {k.Now:f1} from {k.Cur.P.Exe} regs 50={d.Reg[80]:x} 5c={d.Reg[92]:x}");
        pc = list; var ret = new Stack<uint>(); Span<int> px = stackalloc int[4], py = stackalloc int[4];
        for (int step = 0; step < 200000; step++) {
            uint op = R(0); Clip();
            switch (op >> 24) {
                case 0x00: L($"{pc:x} trap {op:x}"); if (k.Opts.Contains("surfaces") && surf < 80) d.Surface($"surface_{++surf:d3}_{G[0x50 / 4]:x}.png", G[0x50 / 4], G[0x5c / 4], C32); return;
                case 0x18: { uint c = R(1) >> 16, r = R(1) & 0xffff; for (uint i = 0; i <= c; i++) if (r / 4 + i < G.Length) G[r / 4 + i] = R(2 + i); if (r <= 0xd4 && r + 4 * c >= 0xd4) userClip = true; if (r <= 0xdc && r + 4 * c >= 0xdc) relClip = true; L($"{pc:x} regs {r:x}: " + string.Join(" ", Enumerable.Range(0, (int)c + 1).Select(i => R(2 + (uint)i).ToString("x8")))); pc += 12 + 4 * c; break; }
                case 0x28: pc = R(1); break;
                case 0x30: ret.Push(pc + 8); pc = R(1); break;
                case 0x38: if (ret.Count == 0) { L("ret without call"); return; } pc = ret.Pop(); break;
                case 0x40: ox = Hi(R(1)); oy = Lo(R(1)); L($"{pc:x} offset {ox},{oy}"); pc += 8; break;
                case 0x80: { uint col = Solid(R(1)); for (int i = 0; i < 4; i++) { px[i] = Hi(R(2 + (uint)i)) + ox; py[i] = Lo(R(2 + (uint)i)) + oy; } L($"{pc:x} fill {op:x} colour {col:x} {px[0]},{py[0]} {px[1]},{py[1]} {px[2]},{py[2]} {px[3]},{py[3]}"); int al = (op & 0x200) != 0 ? (int)(G[0x88 / 4] & 255) : 255; uint o = op; Quad(px, py, (x, y) => { if (!Masked(o, x, y)) Put(x, y, col, al); }); pc += 24; break; }
                case 0xa8: {
                    uint col = R(1), src = R(2); int l = Hi(R(3)), r = Lo(R(3)), u = Hi(R(4)), b = Lo(R(4)), cx = Hi(R(5)) + ox, cy = Lo(R(5)) + oy, gw = l + r + 1; L($"{pc:x} glyph {op:x} colour {col:x} from {src:x} {gw}x{u + b + 1} at {cx},{cy}");
                    for (int y = 0; y <= u + b; y++) for (int x = 0; x < gw; x++) { uint s = src + (uint)(y * gw + x); if (Phys.Has(s)) Put(cx - l + x, cy - u + y, col | 0xff000000, Phys.Mem[s - Phys.Base]); } pc += 24; break; }
                case 0xe0: { int xa = Hi(R(1)) + ox, ya = Lo(R(1)) + oy, xb = Hi(R(2)) + ox, yb = Lo(R(2)) + oy; L($"{pc:x} mask clear {op:x} {xa},{ya} to {xb},{yb}"); for (int y = Math.Max(0, ya); y <= Math.Min(MH - 1, yb); y++) for (int x = Math.Max(0, xa); x <= Math.Min(MW - 1, xb); x++) mask[y * MW + x] = 0; pc += 12; break; }
                case 0xd0: { int c = (int)R(1); if (c < 2 || c > 20000) { Unknown("point count"); return; } var P = new (int x, int y)[c]; for (int i = 0; i < c; i++) P[i] = (Hi(R(4 + (uint)i)) + ox, Lo(R(4 + (uint)i)) + oy); L($"{pc:x} mask polygon {op:x} " + string.Join(" ", P.Take(20).Select(q => q.x + "," + q.y))); Trap(P); pc += 16 + 4 * (uint)c; break; }
                case 0xa2: {
                    int sx = Hi(R(2)), sy = Lo(R(2)), l = Hi(R(3)), r = Lo(R(3)), u = Hi(R(4)), b = Lo(R(4)), cx = Hi(R(5)) + ox, cy = Lo(R(5)) + oy; uint sa = G[0x4c / 4], ss = G[0x58 / 4]; bool c32 = C32, blend = (op & 0x200) != 0;
                    L($"{pc:x} copy {op:x} rop {R(1):x} from {sa:x} stride {ss} at {sx},{sy} size {l + r + 1}x{u + b + 1} to {cx - l},{cy - u}  c0={G[0x30]:x} 88={G[0x22]:x} 98={G[0x26]:x} 1fc={G[0x7f]:x}"); if ((op & 0x100) == 0) { Unknown("copy without surface"); return; }
                    for (int y = 0; y <= u + b; y++) for (int x = 0; x <= l + r; x++) { int X = cx - l + x, Y = cy - u + y; if (Masked(op, X, Y)) continue; uint v = Pixel(sa, ss, sx + x, sy + y, c32); Put(X, Y, v, blend ? (int)(c32 ? v >> 24 : 255) * (int)(G[0x88 / 4] & 255) / 255 : 255); } pc += 24; break; }
                case 0x90: {      // textured triangle strip; each corner: depth, u, v (0..1 of a 1024 x 1024 texture), x<<16|y. The constant alpha is in register c20
                    int c = (int)(op & 0xffff); if (c < 3 || c > 64 || (op & 0x00ff0000) != 0) { Unknown("strip"); return; } var V = new (float u, float v, int x, int y)[c]; for (uint i = 0; i < c; i++) V[i] = (BitConverter.UInt32BitsToSingle(R(2 + 4 * i)) * 1024, BitConverter.UInt32BitsToSingle(R(3 + 4 * i)) * 1024, Hi(R(4 + 4 * i)) + ox, Lo(R(4 + 4 * i)) + oy);
                    uint sa = G[0x4c / 4], ss = G[0x58 / 4]; bool c32 = C32; int ca = (int)(G[0xc20 / 4] >> 24); bool pix = G[0xc18 / 4] != 0; L($"{pc:x} strip {op:x} from {sa:x} stride {ss} alpha {ca} c18={G[0xc18 / 4]:x} " + string.Join(" ", V.Select(q => $"{q.u:f0},{q.v:f0}>{q.x},{q.y}")));
                    if (K.Opts.Contains("surfaces") && surf < 80) D.Surface($"surface_{++surf:d3}_src_{sa:x}.png", sa, ss, c32);
                    for (int t = 0; t + 2 < c; t++) Tri(V[t], V[t + 1], V[t + 2], (x, y, fu, fv) => { uint v = Pixel(sa, ss, (int)fu, (int)fv, c32); Put(x, y, v, (int)(v >> 24) * ca / 255); }); pc += 4 + 16 * (uint)c; break; }
                case 0x08: pc += 4; break;      // synchronise, nothing to wait for here
                case 0xb0: {      // connected lines; with flag 0x400 the corners are read from an address
                    uint col = R(1); int c = (int)R(2), wd = Math.Clamp((int)R(3), 1, 64); if (c < 1 || c > 20000) { Unknown("line"); return; } bool far = (op & 0x400) != 0; uint at = far ? R(4) : pc + 16; uint q = op; int al = (op & 0x200) != 0 ? (int)(G[0x88 / 4] & 255) : 255;
                    var P = Enumerable.Range(0, c).Select(i => Phys.R32(at + 4 * (uint)i)).Select(v => (x: Hi(v) + ox, y: Lo(v) + oy)).ToArray(); L($"{pc:x} line {op:x} colour {col:x} width {R(3):x} " + string.Join(" ", P.Take(16).Select(v => v.x + "," + v.y)));
                    for (int i = 0; i + 1 < c; i++) Line(P[i].x, P[i].y, P[i + 1].x, P[i + 1].y, wd, Solid(col), al, null, c == 2); pc += far ? 20 : 16 + 4 * (uint)c; break; }
                case 0x82: {      // picture stretched onto four corners (clockwise, inclusive): address (or point in the source surface, flag 0x100), width|height, colour offset, corners
                    int sw = Hi(R(2)), sh = Lo(R(2)); bool surf82 = (op & 0x100) != 0, c32 = C32; uint sa = surf82 ? G[0x4c / 4] : R(1), ss = surf82 ? G[0x58 / 4] : (uint)sw; int ux = surf82 ? Hi(R(1)) : 0, uy = surf82 ? Lo(R(1)) : 0; bool pa = (op & 0x240) != 0; int ga = (op & 0x200) != 0 ? (int)(G[0x88 / 4] & 255) : 255; uint o = op;
                    var X = new int[4]; var Y = new int[4]; for (int i = 0; i < 4; i++) { X[i] = Hi(R(4 + (uint)i)) + ox; Y[i] = Lo(R(4 + (uint)i)) + oy; } L($"{pc:x} picture {op:x} from {sa:x} {ux},{uy} {sw}x{sh} w3={R(3):x} first {Pixel(sa, ss, ux, uy, c32):x} middle {Pixel(sa, ss, ux + sw / 2, uy + sh / 2, c32):x} to " + string.Join(" ", Enumerable.Range(0, 4).Select(i => $"{X[i]},{Y[i]}")));
                    void Dot(int x, int y, float u, float v) { if (x < 0 || y < 0 || Masked(o, x, y)) return; uint c = Pixel(sa, ss, ux + Math.Clamp((int)u, 0, sw - 1), uy + Math.Clamp((int)v, 0, sh - 1), c32); Put(x, y, c, pa && c32 ? (int)(c >> 24) * ga / 255 : ga); }
                    if (Y[0] == Y[1] && X[1] == X[2] && Y[2] == Y[3] && X[3] == X[0] && X[1] >= X[0] && Y[2] >= Y[1]) { int w = X[1] - X[0] + 1, h = Y[2] - Y[1] + 1; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) Dot(X[0] + x, Y[0] + y, (x + .5f) * sw / w, (y + .5f) * sh / h); }
                    else { Tri((0, 0, X[0], Y[0]), (sw, 0, X[1], Y[1]), (0, sh, X[3], Y[3]), Dot); Tri((sw, 0, X[1], Y[1]), (0, sh, X[3], Y[3]), (sw, sh, X[2], Y[2]), Dot); }
                    pc += 32; break; }
                case 0xb1: {      // connected lines with a dash pattern: colour of the gaps, colour of the dashes, pattern address, pattern width|height, number of points, line width, points
                    uint gap = R(1), dash = R(2), pat = R(3); int plen = Math.Clamp(Hi(R(4)), 1, 64), c = (int)R(5), wd = Math.Clamp((int)R(6), 1, 64); if (c < 1 || c > 20000 || !Phys.Has(pat, 8)) { Unknown("dashed line"); return; } bool clear = (op & 0x40) != 0; int al = (op & 0x200) != 0 ? (int)(G[0x88 / 4] & 255) : 255;
                    var P = Enumerable.Range(0, c).Select(i => R(7 + (uint)i)).Select(v => (x: Hi(v) + ox, y: Lo(v) + oy)).ToArray(); L($"{pc:x} dashes {op:x} colours {gap:x} {dash:x} pattern {pat:x} {R(4):x}: {Phys.R32(pat):x8} {Phys.R32(pat + 4):x8} {Phys.R32(pat + 8):x8} {Phys.R32(pat + 12):x8} width {wd} " + string.Join(" ", P.Take(16).Select(v => v.x + "," + v.y)));
                    double done = 0; for (int i = 0; i + 1 < c; i++) { double d0 = done; Line(P[i].x, P[i].y, P[i + 1].x, P[i + 1].y, wd, 0, al, t => { int b = (int)Math.Max(0, d0 + t) % plen; return (Phys.Mem[pat + (uint)b / 8 - Phys.Base] >> 7 - b % 8 & 1) != 0 ? Solid(dash) : clear ? null : Solid(gap); }); done += Math.Sqrt(Math.Pow(P[i + 1].x - P[i].x, 2) + Math.Pow(P[i + 1].y - P[i].y, 2)); } pc += 28 + 4 * (uint)c; break; }
                default: Unknown(""); return;
            }
        }
        L("list too long");
    }
}
