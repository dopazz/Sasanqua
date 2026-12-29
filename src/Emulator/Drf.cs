// Stand-in for DRF.dll: the unit's flash and battery-backed memory, as a new unit would have them (flash erased). Store.cs keeps the contents.
using System;
unsafe class Drf : Device {
    const int Sect = Store.Sect; static byte[] ram => Store.Ram; static readonly uint[] count = { 78, 30, 2, 0 };
    bool rom; uint kind, id; long pos;
    static byte[] S(uint k, uint i) { if (k > 3 || i >= count[k]) return null; return Store.Part($"flash_{k}_{i}", 0xff); }
    byte[] Mem(ref long p) { if (!rom) return ram; uint i = id + (uint)(p / Sect); p %= Sect; return S(kind, i); }
    public override void Read(Kernel k, uint buf, uint n, uint pr) { uint d = 0; while (d < n) { long p = pos; var m = Mem(ref p); if (m == null || p >= m.Length) break; int t = (int)Math.Min(n - d, m.Length - p); k.Write(buf + d, m.AsSpan((int)p, t)); d += (uint)t; pos += t; } if (pr != 0) k.Cpu.W32(pr, d); k.Ret(1); }
    public override void Write(Kernel k, uint buf, uint n, uint pr) { var b = k.Read(buf, n); uint d = 0; while (d < n) { long p = pos; var m = Mem(ref p); if (m == null || p >= m.Length) break; int t = (int)Math.Min(n - d, m.Length - p); b.AsSpan((int)d, t).CopyTo(m.AsSpan((int)p)); d += (uint)t; pos += t; } if (pr != 0) k.Cpu.W32(pr, d); k.Ret(1); }
    public override void Seek(Kernel k, int by, uint how) { pos = how == 0 ? by : how == 1 ? pos + by : ram.Length + by; k.Ret((uint)pos); }
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        var c = k.Cpu; uint I(uint o) => c.R32(ib + o); void Out(uint n) { if (pr != 0) c.W32(pr, n); k.Ret(1); }
        switch (code) {
            case 0xf0000000: k.Fill(ob, 0, ol); c.W32(ob, (uint)ram.Length); for (uint i = 0; i < 4; i++) { c.W32(ob + 4 + 12 * i, count[i] > 0 ? i : 0); c.W32(ob + 8 + 12 * i, count[i] > 0 ? (uint)Sect : 0); c.W32(ob + 12 + 12 * i, count[i]); } Out(52); break;
            case 0xf0000004: { var s = S(I(0), I(4)); if (s != null) Array.Fill(s, (byte)0xff); k.Ret(s != null ? 1u : 0); break; }
            case 0xf0000005: if (rom) { kind = I(0); id = I(4); pos = 0; k.Ret(S(kind, id) != null ? 1u : 0); } else { pos = I(4) * Sect; k.Ret(I(4) < 8 ? 1u : 0); } break;
            case 0xf0000008: rom = true; pos = 0; Out(0); break;
            case 0xf0000009: rom = false; pos = 0; Out(0); break;
            case 0xf000000a: case 0xf000000b: {
                var m = rom ? S(I(0), I(4)) : ram; uint at = I(8) + (rom ? 0 : I(4) * Sect), n = I(12), u = I(16), sum = 0; if (m == null || at + n > m.Length) { k.Ret(0); break; }
                for (uint i = 0; i < n; i += u == 4 || u == 2 ? u : 1) sum += u == 4 ? BitConverter.ToUInt32(m, (int)(at + i)) : u == 2 ? BitConverter.ToUInt16(m, (int)(at + i)) : m[at + i]; c.W32(ob, sum); Out(4); break; }
            case 0xf000000e: { var s = S(I(0), I(4)); if (s != null) k.Read(I(8), Sect).CopyTo(s, 0); k.Ret(s != null ? 1u : 0); break; }
            case 0xf0000006: case 0xf0000007: case 0xf000000f: case 0xf0000010: Out(0); break;
            default: base.Ioctl(k, dev, code, ib, il, ob, ol, pr); break;
        }
    }
}
