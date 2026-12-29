// SH-4A interpreter core. Memory is paged per process.
using System;
using System.Runtime.CompilerServices;

sealed class GuestFault : Exception { public uint Addr; public GuestFault(uint a, string m) : base(m) { Addr = a; } }

sealed class Ctx {                              // registers of a thread that is not running
    public uint[] R = new uint[16], F = new uint[16], X = new uint[16];
    public uint pr, gbr, mach, macl, fpul, fpscr = 0x40000, pc; public bool T, S, Q, M;
    public Ctx Clone() { var c = (Ctx)MemberwiseClone(); c.R = (uint[])R.Clone(); c.F = (uint[])F.Clone(); c.X = (uint[])X.Clone(); return c; }
}

unsafe partial class Cpu {
    public nint* Pt;                             // page table of the current process: 4 KB pages, 1M entries
    public uint[] R = new uint[16], F = new uint[16], X = new uint[16];
    public uint pr, gbr, mach, macl, fpul, fpscr, pc;
    public bool T, S, Resv; bool qB, mB;
    public long Steps;
    public Action<int> Host;                     // called for the host-call opcode (0xFFFD, index)

    public void Load(Ctx c) { R = c.R; F = c.F; X = c.X; pr = c.pr; gbr = c.gbr; mach = c.mach; macl = c.macl; fpul = c.fpul; fpscr = c.fpscr; pc = c.pc; T = c.T; S = c.S; qB = c.Q; mB = c.M; Resv = false; }
    public void Save(Ctx c) { c.R = R; c.F = F; c.X = X; c.pr = pr; c.gbr = gbr; c.mach = mach; c.macl = macl; c.fpul = fpul; c.fpscr = fpscr; c.pc = pc; c.T = T; c.S = S; c.Q = qB; c.M = mB; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    byte* A(uint a, uint n) { nint p = Pt[a >> 12]; if (p == 0 || (a & (n - 1)) != 0) Bad(a); return (byte*)p + (a & 0xfff); }
    void Bad(uint a) => throw new GuestFault(a, $"bad address {a:x}");
    public byte* Ptr(uint a) => A(a, 1);
    public uint R32(uint a) => *(uint*)A(a, 4);
    public uint R16(uint a) => *(ushort*)A(a, 2);
    public uint R8(uint a) => *A(a, 1);
    public void W32(uint a, uint v) => *(uint*)A(a, 4) = v;
    public void W16(uint a, uint v) => *(ushort*)A(a, 2) = (ushort)v;
    public void W8(uint a, uint v) => *A(a, 1) = (byte)v;
    static uint B(uint v) => (uint)(sbyte)v;
    static uint H(uint v) => (uint)(short)v;
    float Fs(int i) => BitConverter.UInt32BitsToSingle(F[i]);
    void Fs(int i, float v) => F[i] = BitConverter.SingleToUInt32Bits(v);
    public double Fd(int i) => BitConverter.UInt64BitsToDouble((ulong)F[i & 14] << 32 | F[i | 1]);
    public void Fd(int i, double v) { ulong u = BitConverter.DoubleToUInt64Bits(v); F[i & 14] = (uint)(u >> 32); F[i | 1] = (uint)u; }
    bool PR => (fpscr & 0x80000) != 0;
    bool SZ => (fpscr & 0x100000) != 0;
    void SetFpscr(uint v) { if (((v ^ fpscr) & 0x200000) != 0) (F, X) = (X, F); fpscr = v; }
    static int FtoI(double d) => double.IsNaN(d) ? int.MinValue : d >= 2147483647.0 ? int.MaxValue : d <= -2147483648.0 ? int.MinValue : (int)d;

    public bool Stop; public uint CurPc;
    // Runs up to n instructions or until Stop is set by a host call.
    public System.Collections.Generic.HashSet<uint> Trace; public System.Action<uint> OnTrace;      // debugging aid: addresses to report
    public void Run(int n) {
        Stop = false; long start = Steps, end = Steps + n;
        while (Steps < end && !Stop) { uint p = pc; CurPc = p; if (Trace != null && Trace.Contains(p)) OnTrace(p); uint op = R16(p); Steps++; if (op == 0xfffd) { Host((int)R16(p + 2)); continue; } Exec(op, p, false); }
    }
    void Slot(uint at) { Exec(R16(at), at, true); }
    void Jump(uint target, uint p) { Slot(p + 2); pc = target; }

    void Exec(uint op, uint p, bool slot) {
        int n = (int)(op >> 8 & 15), m = (int)(op >> 4 & 15); uint d4 = op & 15, i8 = op & 255;
        if (!slot) pc = p + 2;
        switch (op >> 12) {
        case 0:
            switch (op & 15) {
            case 4: W8(R[0] + R[n], R[m]); return;
            case 5: W16(R[0] + R[n], R[m]); return;
            case 6: W32(R[0] + R[n], R[m]); return;
            case 7: macl = R[n] * R[m]; return;
            case 12: R[n] = B(R8(R[0] + R[m])); return;
            case 13: R[n] = H(R16(R[0] + R[m])); return;
            case 14: R[n] = R32(R[0] + R[m]); return;
            case 15: { long mac = (long)((ulong)mach << 32 | macl) + (long)(int)R32(R[n]) * (int)R32(R[m] + (n == m ? 4u : 0)); if (S) break; R[n] += 4; R[m] += 4; mach = (uint)(mac >> 32); macl = (uint)mac; return; }
            }
            switch (op & 0xff) {
            case 0x03: { uint t = p + 4 + R[n]; Slot2(p, t, true); return; }
            case 0x23: { uint t = p + 4 + R[n]; Slot2(p, t, false); return; }
            case 0x83: case 0x93: case 0xa3: case 0xb3: case 0xd3: case 0xe3: return;   // pref / cache hints
            case 0xc3: W32(R[n], R[0]); return;                       // movca.l
            case 0x63: R[0] = R32(R[n]); Resv = true; return;         // movli.l
            case 0x73: T = Resv; if (Resv) W32(R[n], R[0]); Resv = false; return;   // movco.l
            case 0x02: break;
            case 0x12: R[n] = gbr; return;
            case 0x0a: R[n] = mach; return;
            case 0x1a: R[n] = macl; return;
            case 0x2a: R[n] = pr; return;
            case 0x5a: R[n] = fpul; return;
            case 0x6a: R[n] = fpscr; return;
            case 0x29: R[n] = T ? 1u : 0; return;
            }
            switch (op) {
            case 0x0009: case 0x00ab: return;                         // nop, synco
            case 0x0008: T = false; return;
            case 0x0018: T = true; return;
            case 0x0028: mach = macl = 0; return;
            case 0x0048: S = false; return;
            case 0x0058: S = true; return;
            case 0x0019: qB = mB = T = false; return;                 // div0u
            case 0x000b: Jump(pr, p); return;
            }
            break;
        case 1: W32(R[n] + d4 * 4, R[m]); return;
        case 2:
            switch (op & 15) {
            case 0: W8(R[n], R[m]); return;
            case 1: W16(R[n], R[m]); return;
            case 2: W32(R[n], R[m]); return;
            case 4: { uint v = R[m]; W8(R[n] - 1, v); R[n] -= 1; return; }
            case 5: { uint v = R[m]; W16(R[n] - 2, v); R[n] -= 2; return; }
            case 6: { uint v = R[m]; W32(R[n] - 4, v); R[n] -= 4; return; }
            case 7: qB = R[n] >> 31 != 0; mB = R[m] >> 31 != 0; T = qB != mB; return;   // div0s
            case 8: T = (R[n] & R[m]) == 0; return;
            case 9: R[n] &= R[m]; return;
            case 10: R[n] ^= R[m]; return;
            case 11: R[n] |= R[m]; return;
            case 12: { uint x = R[n] ^ R[m]; T = (x & 0xff) == 0 || (x & 0xff00) == 0 || (x & 0xff0000) == 0 || (x & 0xff000000) == 0; return; }
            case 13: R[n] = R[n] >> 16 | R[m] << 16; return;
            case 14: macl = (R[n] & 0xffff) * (R[m] & 0xffff); return;
            case 15: macl = (uint)((short)R[n] * (short)R[m]); return;
            }
            break;
        case 3:
            switch (op & 15) {
            case 0: T = R[n] == R[m]; return;
            case 2: T = R[n] >= R[m]; return;
            case 3: T = (int)R[n] >= (int)R[m]; return;
            case 4: {                                                                   // div1
                bool oq = qB; uint d = R[m]; qB = R[n] >> 31 != 0; uint v = R[n] << 1 | (T ? 1u : 0), t; bool cy;
                if (oq == mB) { t = v - d; cy = t > v; } else { t = v + d; cy = t < v; }
                R[n] = t; qB = qB ^ mB ^ cy; T = qB == mB; return; }
            case 5: { ulong r = (ulong)R[n] * R[m]; mach = (uint)(r >> 32); macl = (uint)r; return; }
            case 6: T = R[n] > R[m]; return;
            case 7: T = (int)R[n] > (int)R[m]; return;
            case 8: R[n] -= R[m]; return;
            case 10: { ulong r = (ulong)R[n] - R[m] - (T ? 1u : 0u); R[n] = (uint)r; T = (r >> 32) != 0; return; }
            case 11: { long r = (long)(int)R[n] - (int)R[m]; R[n] = (uint)r; T = r != (int)r; return; }
            case 12: R[n] += R[m]; return;
            case 13: { long r = (long)(int)R[n] * (int)R[m]; mach = (uint)(r >> 32); macl = (uint)r; return; }
            case 14: { ulong r = (ulong)R[n] + R[m] + (T ? 1u : 0u); R[n] = (uint)r; T = (r >> 32) != 0; return; }
            case 15: { long r = (long)(int)R[n] + (int)R[m]; R[n] = (uint)r; T = r != (int)r; return; }
            }
            break;
        case 4:
            if (d4 == 12) { int s = (int)R[m]; uint v = R[n]; R[n] = s >= 0 ? v << (s & 31) : (s & 31) == 0 ? (uint)((int)v >> 31) : (uint)((int)v >> (32 - (s & 31))); return; }
            if (d4 == 13) { int s = (int)R[m]; uint v = R[n]; R[n] = s >= 0 ? v << (s & 31) : (s & 31) == 0 ? 0 : v >> (32 - (s & 31)); return; }
            if (d4 == 15) {
                if (S) break;
                short a = (short)R16(R[n]); R[n] += 2; short b = (short)R16(R[m]); R[m] += 2;
                long mac = (long)((ulong)mach << 32 | macl) + a * b; mach = (uint)(mac >> 32); macl = (uint)mac; return;
            }
            switch (op & 0xff) {
            case 0x00: case 0x20: T = R[n] >> 31 != 0; R[n] <<= 1; return;
            case 0x01: T = (R[n] & 1) != 0; R[n] >>= 1; return;
            case 0x21: T = (R[n] & 1) != 0; R[n] = (uint)((int)R[n] >> 1); return;
            case 0x04: T = R[n] >> 31 != 0; R[n] = R[n] << 1 | R[n] >> 31; return;
            case 0x05: T = (R[n] & 1) != 0; R[n] = R[n] >> 1 | R[n] << 31; return;
            case 0x24: { uint c = T ? 1u : 0; T = R[n] >> 31 != 0; R[n] = R[n] << 1 | c; return; }
            case 0x25: { uint c = T ? 0x80000000u : 0; T = (R[n] & 1) != 0; R[n] = R[n] >> 1 | c; return; }
            case 0x08: R[n] <<= 2; return;
            case 0x18: R[n] <<= 8; return;
            case 0x28: R[n] <<= 16; return;
            case 0x09: R[n] >>= 2; return;
            case 0x19: R[n] >>= 8; return;
            case 0x29: R[n] >>= 16; return;
            case 0x10: R[n]--; T = R[n] == 0; return;
            case 0x11: T = (int)R[n] >= 0; return;
            case 0x15: T = (int)R[n] > 0; return;
            case 0x0b: { uint t = R[n]; Slot2(p, t, true); return; }
            case 0x2b: { uint t = R[n]; Slot2(p, t, false); return; }
            case 0x02: R[n] -= 4; W32(R[n], mach); return;
            case 0x12: R[n] -= 4; W32(R[n], macl); return;
            case 0x22: R[n] -= 4; W32(R[n], pr); return;
            case 0x52: R[n] -= 4; W32(R[n], fpul); return;
            case 0x62: R[n] -= 4; W32(R[n], fpscr); return;
            case 0x13: R[n] -= 4; W32(R[n], gbr); return;
            case 0x06: mach = R32(R[n]); R[n] += 4; return;
            case 0x16: macl = R32(R[n]); R[n] += 4; return;
            case 0x26: pr = R32(R[n]); R[n] += 4; return;
            case 0x56: fpul = R32(R[n]); R[n] += 4; return;
            case 0x66: SetFpscr(R32(R[n])); R[n] += 4; return;
            case 0x17: gbr = R32(R[n]); R[n] += 4; return;
            case 0x0a: mach = R[n]; return;
            case 0x1a: macl = R[n]; return;
            case 0x2a: pr = R[n]; return;
            case 0x5a: fpul = R[n]; return;
            case 0x6a: SetFpscr(R[n]); return;
            case 0x1e: gbr = R[n]; return;
            case 0xa9: R[0] = *(uint*)UA(R[n]); return;               // movua.l
            case 0xe9: R[0] = *(uint*)UA(R[n]); R[n] += 4; return;
            case 0x1b: { uint v = R8(R[n]); T = v == 0; W8(R[n], v | 0x80); return; }
            }
            break;
        case 5: R[n] = R32(R[m] + d4 * 4); return;
        case 6:
            switch (op & 15) {
            case 0: R[n] = B(R8(R[m])); return;
            case 1: R[n] = H(R16(R[m])); return;
            case 2: R[n] = R32(R[m]); return;
            case 3: R[n] = R[m]; return;
            case 4: { uint v = B(R8(R[m])); R[m] += 1; R[n] = v; return; }
            case 5: { uint v = H(R16(R[m])); R[m] += 2; R[n] = v; return; }
            case 6: { uint v = R32(R[m]); R[m] += 4; R[n] = v; return; }
            case 7: R[n] = ~R[m]; return;
            case 8: { uint v = R[m]; R[n] = v & 0xffff0000 | (v & 0xff) << 8 | v >> 8 & 0xff; return; }
            case 9: R[n] = R[m] >> 16 | R[m] << 16; return;
            case 10: { ulong r = 0UL - R[m] - (T ? 1u : 0u); R[n] = (uint)r; T = (r >> 32) != 0; return; }
            case 11: R[n] = 0 - R[m]; return;
            case 12: R[n] = R[m] & 0xff; return;
            case 13: R[n] = R[m] & 0xffff; return;
            case 14: R[n] = B(R[m]); return;
            case 15: R[n] = H(R[m]); return;
            }
            break;
        case 7: R[n] += B(i8); return;
        case 8:
            switch (n) {
            case 0: W8(R[m] + d4, R[0]); return;
            case 1: W16(R[m] + d4 * 2, R[0]); return;
            case 4: R[0] = B(R8(R[m] + d4)); return;
            case 5: R[0] = H(R16(R[m] + d4 * 2)); return;
            case 8: T = R[0] == B(i8); return;
            case 9: if (T) pc = p + 4 + B(i8) * 2; return;
            case 11: if (!T) pc = p + 4 + B(i8) * 2; return;
            case 13: if (T) Jump(p + 4 + B(i8) * 2, p); return;
            case 15: if (!T) Jump(p + 4 + B(i8) * 2, p); return;
            }
            break;
        case 9: R[n] = H(R16(p + 4 + i8 * 2)); return;
        case 10: case 11: {
            uint disp = op & 0xfff; if ((disp & 0x800) != 0) disp |= 0xfffff000;
            Slot2(p, p + 4 + disp * 2, op >> 12 == 11); return; }
        case 12:
            switch (n) {
            case 0: W8(gbr + i8, R[0]); return;
            case 1: W16(gbr + i8 * 2, R[0]); return;
            case 2: W32(gbr + i8 * 4, R[0]); return;
            case 4: R[0] = B(R8(gbr + i8)); return;
            case 5: R[0] = H(R16(gbr + i8 * 2)); return;
            case 6: R[0] = R32(gbr + i8 * 4); return;
            case 7: R[0] = (p + 4 & ~3u) + i8 * 4; return;
            case 8: T = (R[0] & i8) == 0; return;
            case 9: R[0] &= i8; return;
            case 10: R[0] ^= i8; return;
            case 11: R[0] |= i8; return;
            case 12: T = (R8(R[0] + gbr) & i8) == 0; return;
            }
            break;
        case 13: R[n] = R32((p + 4 & ~3u) + i8 * 4); return;
        case 14: R[n] = B(i8); return;
        case 15: Fpu(op, n, m); return;
        }
        throw new Exception($"unhandled opcode {op:x4} at {p:x}");
    }
    // Delayed branch; the call form sets PR before the slot runs, as hardware does.
    void Slot2(uint p, uint target, bool link) { if (link) pr = p + 4; Slot(p + 2); pc = target; }

    void Fpu(uint op, int n, int m) {
        bool pr_ = PR;
        if (SZ && (op & 15) >= 6 && (op & 15) <= 12) {               // 64-bit moves
            uint[] a = (n & 1) != 0 ? X : F, b = (m & 1) != 0 ? X : F; int nn = n & 14, mm = m & 14;
            void Ld(uint ad) { a[nn] = R32(ad); a[nn + 1] = R32(ad + 4); }
            void St(uint ad) { W32(ad, b[mm]); W32(ad + 4, b[mm + 1]); }
            switch (op & 15) {
            case 6: Ld(R[0] + R[m]); return;
            case 7: St(R[0] + R[n]); return;
            case 8: Ld(R[m]); return;
            case 9: Ld(R[m]); R[m] += 8; return;
            case 10: St(R[n]); return;
            case 11: R[n] -= 8; St(R[n]); return;
            case 12: { uint u = b[mm], v = b[mm + 1]; a[nn] = u; a[nn + 1] = v; return; }
            }
        }
        switch (op & 15) {
        case 0: if (pr_) Fd(n, Fd(n) + Fd(m)); else Fs(n, Fs(n) + Fs(m)); return;
        case 1: if (pr_) Fd(n, Fd(n) - Fd(m)); else Fs(n, Fs(n) - Fs(m)); return;
        case 2: if (pr_) Fd(n, Fd(n) * Fd(m)); else Fs(n, Fs(n) * Fs(m)); return;
        case 3: if (pr_) Fd(n, Fd(n) / Fd(m)); else Fs(n, Fs(n) / Fs(m)); return;
        case 4: T = pr_ ? Fd(n) == Fd(m) : Fs(n) == Fs(m); return;
        case 5: T = pr_ ? Fd(n) > Fd(m) : Fs(n) > Fs(m); return;
        case 6: F[n] = R32(R[0] + R[m]); return;
        case 7: W32(R[0] + R[n], F[m]); return;
        case 8: F[n] = R32(R[m]); return;
        case 9: F[n] = R32(R[m]); R[m] += 4; return;
        case 10: W32(R[n], F[m]); return;
        case 11: R[n] -= 4; W32(R[n], F[m]); return;
        case 12: F[n] = F[m]; return;
        case 14: if (pr_) break; Fs(n, MathF.FusedMultiplyAdd(Fs(0), Fs(m), Fs(n))); return;
        case 13:
            switch (m) {
            case 0: F[n] = fpul; return;
            case 1: fpul = F[n]; return;
            case 2: if (pr_) Fd(n, (int)fpul); else Fs(n, (int)fpul); return;
            case 3: fpul = (uint)FtoI(pr_ ? Fd(n) : Fs(n)); return;
            case 4: F[n] ^= 0x80000000; return;
            case 5: F[n] &= 0x7fffffff; return;
            case 6: if (pr_) Fd(n, Math.Sqrt(Fd(n))); else Fs(n, MathF.Sqrt(Fs(n))); return;
            case 7: Fs(n, 1 / MathF.Sqrt(Fs(n))); return;              // fsrra
            case 8: F[n] = 0; return;
            case 9: F[n] = 0x3f800000; return;
            case 10: if (!pr_) break; Fd(n, BitConverter.UInt32BitsToSingle(fpul)); return;     // fcnvsd
            case 11: if (!pr_) break; fpul = BitConverter.SingleToUInt32Bits((float)Fd(n)); return; // fcnvds
            case 14: { if (pr_) break; int a = n & 12, b = (n & 3) * 4; float r = 0; for (int i = 0; i < 4; i++) r += Fs(a + i) * Fs(b + i); Fs(a + 3, r); return; }
            case 15:
                if (op == 0xf3fd) { fpscr ^= 0x100000; return; }
                if (op == 0xfbfd) { SetFpscr(fpscr ^ 0x200000); return; }
                if ((n & 1) == 0) { double an = (fpul & 0xffff) * Math.PI / 32768; Fs(n, (float)Math.Sin(an)); Fs(n + 1, (float)Math.Cos(an)); return; }   // fsca
                if ((n & 3) == 1) {                                                             // ftrv
                    var v = new float[4]; for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) v[r] += BitConverter.UInt32BitsToSingle(X[c * 4 + r]) * Fs((n & 12) + c);
                    for (int r = 0; r < 4; r++) Fs((n & 12) + r, v[r]); return;
                }
                break;
            }
            break;
        }
        throw new Exception($"unhandled FPU opcode {op:x4} near {pc:x} (PR={pr_})");
    }
    uint uaTmp; byte* UA(uint a) { uaTmp = R8(a) | R8(a + 1) << 8 | R8(a + 2) << 16 | R8(a + 3) << 24; fixed (uint* q = &uaTmp) return (byte*)q; }
}
