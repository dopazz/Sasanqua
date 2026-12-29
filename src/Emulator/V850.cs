// NEC/Renesas V850ES processor core, enough for the program of the unit's second processor. Addresses are 26 bits wide; the last 4 KB are the hardware registers.
using System;
unsafe class V850 {
    public const uint Mask = 0x3ffffff, Io = 0x3fff000;
    public readonly byte[] M = new byte[Mask + 5]; public readonly uint[] R = new uint[32]; public uint PC; public long Steps;
    bool cy, ov, s, z, sat, id = true, ep, np; uint eipc, eipsw, fepc, fepsw, ecr, ctpc, ctpsw, ctbp; public bool Halted; public string Fault;
    public Func<uint, uint, uint> IoRead; public Action<uint, uint> IoWrite;      // (address, value in memory) -> value; (address, value), a byte at a time
    // Everything that is kept while the processor sleeps, apart from memory.
    public uint[] State { get { var a = new uint[41]; R.CopyTo(a, 0); uint[] x = { PC, Psw, eipc, eipsw, fepc, fepsw, ctpc, ctpsw, ctbp }; x.CopyTo(a, 32); return a; }
        set { Array.Copy(value, R, 32); PC = value[32]; Psw = value[33]; eipc = value[34]; eipsw = value[35]; fepc = value[36]; fepsw = value[37]; ctpc = value[38]; ctpsw = value[39]; ctbp = value[40]; Halted = false; } }
    public uint Psw { get => (z ? 1u : 0) | (s ? 2u : 0) | (ov ? 4u : 0) | (cy ? 8u : 0) | (sat ? 16u : 0) | (id ? 32u : 0) | (ep ? 64u : 0) | (np ? 128u : 0); set { z = (value & 1) != 0; s = (value & 2) != 0; ov = (value & 4) != 0; cy = (value & 8) != 0; sat = (value & 16) != 0; id = (value & 32) != 0; ep = (value & 64) != 0; np = (value & 128) != 0; check = true; } }
    public uint R8(uint a) { a &= Mask; return a >= Io && IoRead != null ? IoRead(a, M[a]) & 255 : M[a]; }
    public uint R16(uint a) { a &= Mask & ~1u; return a >= Io ? R8(a) | R8(a + 1) << 8 : (uint)(M[a] | M[a + 1] << 8); }
    public uint R32(uint a) { a &= Mask & ~3u; return a >= Io ? R16(a) | R16(a + 2) << 16 : BitConverter.ToUInt32(M, (int)a); }
    public void W8(uint a, uint v) { a &= Mask; if (a < 0x180000) { Fault ??= $"write to program memory {a:x} at {PC:x}"; return; } M[a] = (byte)v; if (a >= Io) { check = true; IoWrite?.Invoke(a, v & 255); } }
    public void W16(uint a, uint v) { a &= ~1u; W8(a, v); W8(a + 1, v >> 8); }
    public void W32(uint a, uint v) { a &= ~3u; W16(a, v); W16(a + 2, v >> 16); }
    uint F(uint a) => (uint)(M[a & Mask] | M[(a + 1) & Mask] << 8);
    static uint S16(uint v) => (uint)(short)v; static uint S5(uint v) => (uint)((int)(v << 27) >> 27);
    bool Cond(uint c) { bool r = (c & 7) switch { 0 => ov, 1 => cy, 2 => z, 3 => cy | z, 4 => s, 5 => true, 6 => s ^ ov, _ => (s ^ ov) | z }; return c == 13 ? sat : (c & 8) != 0 ? !r : r; }
    uint SZ(uint v) { s = (int)v < 0; z = v == 0; return v; }
    uint Logic(uint v) { ov = false; return SZ(v); }
    uint Add(uint a, uint b) { uint r = a + b; cy = r < a; ov = ((a ^ r) & (b ^ r)) >> 31 != 0; return SZ(r); }
    uint Sub(uint a, uint b) { uint r = a - b; cy = a < b; ov = ((a ^ b) & (a ^ r)) >> 31 != 0; return SZ(r); }
    uint Sat(uint r, uint a) { if (ov) { sat = true; r = (int)a < 0 ? 0x80000000 : 0x7fffffff; SZ(r); } return r; }
    uint Shift(int kind, uint v, int n) {
        ov = false; if (n == 0) { cy = false; return SZ(v); }
        if (kind == 2) { cy = (v >> (32 - n) & 1) != 0; return SZ(v << n); }
        cy = (v >> (n - 1) & 1) != 0; return SZ(kind == 1 ? (uint)((int)v >> n) : v >> n);
    }
    void Set(uint r, uint v) { if (r != 0) R[r] = v; }
    static readonly int[] list = { 24, 25, 26, 27, 20, 21, 22, 23, 28, 29, 31 };
    // Interrupt: a source is identified by its vector address (80, 90, ...); its control register holds request (7), mask (6) and priority (2-0).
    public static uint Ic(int vector) => 0x3fff110 + (uint)(vector - 0x80) / 8;
    public void Request(int vector) { M[Ic(vector)] |= 0x80; check = true; }
    bool check = true;       // something changed that could let an interrupt through
    public bool Pending { get { for (uint a = 0x3fff110; a < 0x3fff1f8; a += 2) if ((M[a] & 0xc0) == 0x80) return true; return false; } }
    const uint Ispr = 0x3fff1fa; uint vectors = 0x15000;
    public bool Interrupt() {
        if (id || np || !check) return false; check = false; int best = 8, which = -1;
        for (uint a = 0x3fff110; a < 0x3fff1f8; a += 2) { byte c = M[a]; if ((c & 0xc0) == 0x80 && (c & 7) < best) { best = c & 7; which = (int)(a - 0x3fff110) * 8 + 0x80; } }
        if (which < 0) return false; byte busy = M[Ispr]; for (int p = 0; p <= best; p++) if ((busy >> p & 1) != 0) return false;
        M[Ic(which)] &= 0x7f; M[Ispr] |= (byte)(1 << best); eipc = PC; eipsw = Psw; ecr = (uint)which; id = true; ep = false; Halted = false; PC = vectors + (uint)which;
        saved.Push(((uint[])R.Clone(), eipc, eipsw, ctpc, ctpsw)); R[31] = Return; return true;
    }
    // The interrupt routines are ordinary functions: the unit's boot program, which we do not have, keeps the registers around them. This does the same.
    const uint Return = 0x10000; readonly System.Collections.Generic.Stack<(uint[] r, uint pc, uint psw, uint cpc, uint cpsw)> saved = new();
    void EndInterrupt() { var q = saved.Pop(); q.r.CopyTo(R, 0); eipc = q.pc; eipsw = q.psw; ctpc = q.cpc; ctpsw = q.cpsw; ep = np = false; Reti(); }
    void Reti() { check = true; if (ep) { PC = eipc; Psw = eipsw; return; } if (np) { PC = fepc; Psw = fepsw; return; } PC = eipc; Psw = eipsw; int b = M[Ispr]; M[Ispr] = (byte)(b & (b - 1)); }
    public void Step() {
        if (PC == Return && saved.Count > 0) { EndInterrupt(); return; }
        uint pc = PC, x = F(pc), r1 = x & 31, r2 = x >> 11, op = x >> 5 & 63; Steps++;
        if (op < 32 + 16 && op >= 24) {      // short loads, stores and branches
            uint d = x & 127, e = R[30]; PC = pc + 2;
            switch (x >> 7 & 15) {
                case 6: Set(r2, (uint)(sbyte)R8(e + d)); return; case 7: W8(e + d, R[r2]); return;
                case 8: Set(r2, S16(R16(e + d * 2))); return; case 9: W16(e + d * 2, R[r2]); return;
                case 10: if ((x & 1) != 0) W32(e + (d & 126) * 2, R[r2]); else Set(r2, R32(e + (d & 126) * 2)); return;
                case 11: if (Cond(x & 15)) PC = pc + (uint)((int)(((x >> 11) << 4 | (x >> 4 & 7) << 1) << 23) >> 23); return;
            }
        }
        if (op < 24) {
            PC = pc + 2; uint a = R[r1], b = R[r2];
            switch (op) {
                case 0: Set(r2, a); return; case 1: Set(r2, Logic(~a)); return;
                case 2: if (r2 == 0) { uint t = pc + 2 + (a << 1); PC = pc + 2 + (S16(R16(t)) << 1); return; } if (r1 == 0) break; if ((short)a == 0) { ov = true; return; } ov = b == 0x80000000 && (short)a == -1; Set(r2, SZ(ov ? b : (uint)((int)b / (short)a))); return;
                case 3: if (r2 == 0) { PC = a & Mask & ~1u; return; } R[r2] = (x & 16) != 0 ? R16(R[30] + (x & 15) * 2) : R8(R[30] + (x & 15)); return;
                case 4: if (r2 == 0) { Set(r1, a & 0xff); return; } Set(r2, Sat(Sub(a, b), a)); return;
                case 5: if (r2 == 0) { Set(r1, (uint)(sbyte)a); return; } Set(r2, Sat(Sub(b, a), b)); return;
                case 6: if (r2 == 0) { Set(r1, a & 0xffff); return; } Set(r2, Sat(Add(b, a), b)); return;
                case 7: if (r2 == 0) { Set(r1, S16(a)); return; } Set(r2, (uint)((short)a * (short)b)); return;
                case 8: Set(r2, Logic(b | a)); return; case 9: Set(r2, Logic(b ^ a)); return; case 10: Set(r2, Logic(b & a)); return; case 11: Logic(b & a); return;
                case 12: Set(r2, Sub(a, b)); return; case 13: Set(r2, Sub(b, a)); return; case 14: Set(r2, Add(b, a)); return; case 15: Sub(b, a); return;
                case 16: case 17: if (r2 == 0) { ctpc = pc + 2; ctpsw = Psw; PC = ctbp + R16(ctbp + (x & 63) * 2); return; } Set(r2, op == 16 ? S5(r1) : Sat(Add(b, S5(r1)), b)); return;
                case 18: Set(r2, Add(b, S5(r1))); return; case 19: Sub(b, S5(r1)); return;
                case 20: Set(r2, Shift(0, b, (int)r1)); return; case 21: Set(r2, Shift(1, b, (int)r1)); return; case 22: Set(r2, Shift(2, b, (int)r1)); return;
                case 23: Set(r2, (uint)((short)b * (int)S5(r1))); return;
            }
        }
        uint y = F(pc + 2), i = S16(y); PC = pc + 4;
        switch (op) {
            case 0x30: Set(r2, Add(R[r1], i)); return;
            case 0x31: if (r2 == 0) { Set(r1, y | F(pc + 4) << 16); PC = pc + 6; return; } Set(r2, R[r1] + i); return;
            case 0x32: case 0x33:
                if (r2 == 0) { uint p = R[3] + (x >> 1 & 31) * 4; for (int k = 10; k >= 0; k--) if ((y >> (15 - k) & 1) != 0) { R[list[k]] = R32(p); p += 4; } if ((x & 1) != 0) { R[30] = R32(p); p += 4; } R[3] = p; if ((y & 31) != 0) PC = R[y & 31] & Mask & ~1u; return; }
                if (op == 0x32) Set(r2, R[r1] + (y << 16)); else Set(r2, Sat(Sub(R[r1], i), R[r1])); return;
            case 0x34: Set(r2, Logic(R[r1] | y)); return; case 0x35: Set(r2, Logic(R[r1] ^ y)); return; case 0x36: Set(r2, Logic(R[r1] & y)); return; case 0x37: Set(r2, (uint)((short)R[r1] * (short)y)); return;
            case 0x38: Set(r2, (uint)(sbyte)R8(R[r1] + i)); return;
            case 0x39: Set(r2, (y & 1) != 0 ? R32(R[r1] + i - 1) : S16(R16(R[r1] + i))); return;
            case 0x3a: W8(R[r1] + i, R[r2]); return; case 0x3b: if ((y & 1) != 0) W32(R[r1] + i - 1, R[r2]); else W16(R[r1] + i, R[r2]); return;
            case 0x3c: case 0x3d:
                if ((y & 1) == 0) { Set(r2, pc + 4); PC = pc + (uint)((int)(((x & 63) << 16 | y) << 10) >> 10) & Mask; return; }
                if (r2 != 0) { R[r2] = R8(R[r1] + S16(y & 0xfffe | x >> 5 & 1)); return; }
                { uint p = R[3]; if ((x & 1) != 0) W32(p -= 4, R[30]); for (int k = 0; k < 11; k++) if ((y >> (15 - k) & 1) != 0) W32(p -= 4, R[list[k]]); R[3] = p - (x >> 1 & 31) * 4;
                  if ((y & 7) == 3) switch (y >> 3 & 3) { case 0: R[30] = R[3]; break; case 1: R[30] = S16(F(pc + 4)); PC += 2; break; case 2: R[30] = F(pc + 4) << 16; PC += 2; break; default: R[30] = F(pc + 4) | F(pc + 6) << 16; PC += 4; break; } return; }
            case 0x3e: Bit(x >> 14, x >> 11 & 7, R[r1] + i); return;
            case 0x3f: if ((y & 1) != 0 && r2 != 0) { R[r2] = R16(R[r1] + i - 1); return; } if (Extended(pc, x, y, r1, r2)) return; break;
        }
        Fault ??= $"unknown instruction {x:x4} {y:x4} at {pc:x}";
    }
    void Bit(uint kind, uint n, uint a) { uint v = R8(a); z = (v >> (int)n & 1) == 0; if (kind == 3) return; uint m = 1u << (int)n; W8(a, kind == 0 ? v | m : kind == 1 ? v ^ m : v & ~m); }
    bool Extended(uint pc, uint x, uint y, uint r1, uint r2) {
        uint a = R[r1], b = R[r2], r3 = y >> 11, k = y & 0x7ff;
        switch (y) {
            case 0: Set(r2, Cond(x & 15) ? 1u : 0); return true; case 0x200: Set(r2, b << 1 | (Cond(x & 15) ? 1u : 0)); return true;
            case 0x20: switch (r2) { case 0: eipc = a; break; case 1: eipsw = a; break; case 2: fepc = a; break; case 3: fepsw = a; break; case 5: Psw = a; break; case 16: ctpc = a; break; case 17: ctpsw = a; break; case 20: ctbp = a; break; } return true;
            case 0x40: Set(r2, r1 switch { 0 => eipc, 1 => eipsw, 2 => fepc, 3 => fepsw, 4 => ecr, 5 => Psw, 16 => ctpc, 17 => ctpsw, 20 => ctbp, _ => 0 }); return true;
            case 0x80: Set(r2, Shift(0, b, (int)(a & 31))); return true; case 0xa0: Set(r2, Shift(1, b, (int)(a & 31))); return true; case 0xc0: Set(r2, Shift(2, b, (int)(a & 31))); return true;
            case 0xe0: case 0xe2: case 0xe4: case 0xe6: Bit(y == 0xe0 ? 0 : y == 0xe2 ? 1u : y == 0xe4 ? 2u : 3u, b & 7, a); return true;
            case 0x120: Halted = true; return true; case 0x140: Reti(); return true; case 0x144: PC = ctpc; Psw = Psw & ~31u | ctpsw & 31; return true;
            case 0x160: id = x >> 15 == 0; return true;
        }
        switch (k) {
            case 0x220: { long v = (long)(int)a * (int)b; Set(r2, (uint)v); Set(r3, (uint)(v >> 32)); return true; }
            case 0x222: { ulong v = (ulong)a * b; Set(r2, (uint)v); Set(r3, (uint)(v >> 32)); return true; }
            case 0x280: case 0x2c0: { int n = (int)b, d = k == 0x280 ? (short)a : (int)a; if (d == 0) { ov = true; return true; } if (n == int.MinValue && d == -1) { ov = true; Set(r2, SZ(b)); Set(r3, 0); return true; } ov = false; Set(r2, SZ((uint)(n / d))); Set(r3, (uint)(n % d)); return true; }
            case 0x282: case 0x2c2: { uint d = k == 0x282 ? a & 0xffff : a; if (d == 0) { ov = true; return true; } ov = false; Set(r2, SZ(b / d)); Set(r3, b % d); return true; }
            case 0x340: { uint v = b >> 24 | b >> 8 & 0xff00 | b << 8 & 0xff0000 | b << 24; cy = (v & 0xff) == 0 || (v & 0xff00) == 0 || (v & 0xff0000) == 0 || v >> 24 == 0; ov = false; Set(r3, SZ(v)); return true; }
            case 0x342: { uint v = b >> 8 & 0xff00ff | b << 8 & 0xff00ff00; cy = (v & 0xff) == 0 || (v & 0xff00) == 0; ov = false; Set(r3, SZ(v)); z = (v & 0xffff) == 0; return true; }
            case 0x344: { uint v = b >> 16 | b << 16; cy = (v & 0xffff) == 0 || v >> 16 == 0; ov = false; Set(r3, SZ(v)); return true; }
        }
        if ((k & 0x7c1) == 0x240) { uint n = (k >> 2 & 15) << 5 | r1; if ((k & 2) != 0) { ulong v = (ulong)n * b; Set(r2, (uint)v); Set(r3, (uint)(v >> 32)); } else { long v = (long)((int)(n << 23) >> 23) * (int)b; Set(r2, (uint)v); Set(r3, (uint)(v >> 32)); } return true; }
        if ((k & 0x7e1) == 0x300) { Set(r3, Cond(k >> 1 & 15) ? S5(r1) : b); return true; } if ((k & 0x7e1) == 0x320) { Set(r3, Cond(k >> 1 & 15) ? a : b); return true; }
        return false;
    }
}
