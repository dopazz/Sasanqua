// SYS.dll, ioctls f6000080 (write) and f6000081 (read): 64 KB of battery-backed memory in numbered blocks, one of the ways the programs, the drivers and the
// boot loader leave each other notes. Kept with the saved unit. Request: block number, length, address of the data; the length must be the block's own.
using System;
using System.Collections.Generic;
using System.Text;
static class Sram {
    // the driver's table at df30a0d0: number, place, length
    static readonly Dictionary<uint, (int At, int Size)> blocks = new() {
        [0x01] = (0x0000, 0x2c), [0x02] = (0x0100, 0x10), [0x03] = (0x0200, 0x20), [0x04] = (0x02a0, 0x10), [0x05] = (0x02c0, 0x20), [0x06] = (0x0300, 0x20), [0x07] = (0x0400, 0x80), [0x08] = (0x0500, 0x14),
        [0x09] = (0x0600, 0x24), [0x0a] = (0x0640, 0x24), [0x0b] = (0x0680, 0x24), [0x0c] = (0x06c0, 0x24), [0x0d] = (0x0700, 0x24), [0x0e] = (0x0800, 0x08), [0x0f] = (0x0900, 0x14), [0x11] = (0x1000, 0x2c0),
        [0x12] = (0x12c0, 0x20), [0x13] = (0x12e0, 0x10), [0x14] = (0x1300, 0x20), [0x15] = (0x1320, 0x10), [0x16] = (0x1330, 0x200), [0x17] = (0x1530, 0x20), [0x18] = (0x1600, 0x140), [0x1a] = (0x1800, 0x200),
        [0x1b] = (0x1b00, 0x34), [0x1f] = (0x2000, 0xd440), [0x20] = (0x2000, 0xd440), [0x21] = (0xf500, 0x440), [0xffffffff] = (0xfff0, 0x10) };
    static byte[] Mem => Store.Part("sram", 0);
    // What the boot loader leaves in block 11 before Windows starts. Known from a real unit: the version of Windows at 180 and its own at 1c0, UTF-16, 32 characters with the end.
    // The update file asks for a loader whose version begins with "H15M DA US 1" (BLD_VER in SwUpdate.mef). The rest of the block stays 0 here.
    const string System = "OS-HONDA15M-DAUS-00.03.37", Loader = "H15M DA US 1.04/2.520.401.48";
    public static void Boot() { var b = Mem.AsSpan(blocks[0x11].At, blocks[0x11].Size); b.Clear(); Encoding.Unicode.GetBytes(System).CopyTo(b[0x180..]); Encoding.Unicode.GetBytes(Loader).CopyTo(b[0x1c0..]); }
    // The piece of memory a request means, or empty if the driver would refuse it
    public static Span<byte> Block(Kernel k, uint req, uint len, out uint data) {
        data = 0; if (req == 0 || len < 12) return default; uint id = k.Cpu.R32(req), n = k.Cpu.R32(req + 4); data = k.Cpu.R32(req + 8);
        return data != 0 && blocks.TryGetValue(id, out var b) && b.Size == n ? Mem.AsSpan(b.At, b.Size) : default;
    }
}
