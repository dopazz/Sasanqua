// vpu5hd2.dll, the driver of the chip's video decoder (Renesas VPU5HD2): it hands out the decoder's memory and its registers, the filters (DecoderFilterH264, DecoderFilterMp4v) do the rest.
// Register 0 is the chip's name (55f4), register 20 its state (low bits 0 = idle). The decoder itself is not here, so nothing would come out of it; no page of the unit opens a video file.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
unsafe class Vpu : Device {
    const uint Base = 0x58000000, Size = 0x4e00000;      // registry, Drivers\BuiltIn\vpu5hd2
    readonly uint[] reg = new uint[0x3000 / 4]; readonly Dictionary<Proc, uint> at = new(); static nint block; static byte* Mem;
    public Vpu() { reg[0] = 0x55f4; if (block != 0) NativeMemory.Free((void*)block); block = 0; Mem = null; }
    // one block that Windows only fills in where it is used: the unit reserves 78 MB and touches little of it
    static void Need() { if (block == 0) { block = (nint)NativeMemory.AllocZeroed(Size + 4096); Mem = (byte*)((block + 4095) & ~4095); } }
    uint Map(Kernel k) {
        var p = k.Cur.P; if (at.TryGetValue(p, out uint va)) return va; Need(); va = k.VAlloc(p, Size); p.VSize.Remove(va);
        for (uint o = 0; o < Size; o += 4096) p.Pt[(va + o) >> 12] = (nint)(Mem + o); k.Log($"{Name}: memory {Base:x} size {Size:x} at {va:x}"); return at[p] = va;
    }
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        Note(k, code, ib, il, ob, ol); var c = k.Cpu; void Out(uint v) { if (ob != 0) c.W32(ob, v); }
        switch (code) {
            case 0x13d7: Out(Base); break; case 0x13d8: Out(Size); break; case 0x13dc: Out(Map(k)); break;
            case 0x13de: break;      // give the memory back: kept, the next 13dc gets the same place
            case 0x13db: Out(0x55); break;      // priority of its interrupt thread
            case 0x13df: for (uint i = 0, r = ib == 0 ? 0 : c.R32(ib) / 4; i < il && ob != 0; i++, r++) if (r < reg.Length) reg[r] = c.R32(ob + 4 * i); break;      // write registers: "in" says from where, "in size" how many
            case 0x13e0: for (uint i = 0, r = ib == 0 ? 0 : c.R32(ib) / 4; i < il && ob != 0; i++, r++) c.W32(ob + 4 * i, r < reg.Length ? reg[r] : 0); break;
        }
        k.Ret(1);
    }
}
