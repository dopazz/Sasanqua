// The factory self-check. The unit keeps its result in battery-backed memory, in the block of Diag.exe (key UI_DIAG_SECURE2); 2 = passed, anything else shows the self-check at the start.
// A unit that never did it gets the 2 here, as if it had left the factory. A blank unit has no such block yet, so it gets a new one, the same as Diag.exe writes at its first start.
// Option "factory" leaves the unit as it is.
using System;
using System.Text;
static class Passed {
    const int Block = 0x2800, HeaderSum = 0x494, Valid = 0x498, Sum = 0x4bc, Contents = 0x518, Result = 0x618, Size = 0x6e4;
    static readonly string[] parts = { "Diag", "DiagScenario", "AutoTest", "ErrorDiag", "Loading", "ModelSetting", "Version" };
    static Span<byte> B => Store.Ram.AsSpan(Block, Size);
    static uint Word(int a) => BitConverter.ToUInt32(B[a..]);
    static void Put(int a, uint v) => BitConverter.TryWriteBytes(B[a..], v);
    static uint Inverted(int from, int to) { uint s = 0; for (int a = from; a < to; a += 4) s += Word(a); return ~s; }      // both checksums: sum of the words, all bits inverted
    public static void Keep(Kernel k) {
        if (k.Opts.Contains("factory") || !Store.Ram.AsSpan(0x200, 16).SequenceEqual("UI_DIAG_SECURE2\0"u8)) return;      // the unit enters the key just before it reads the block for the first time
        if (B.IndexOfAnyExcept((byte)0xff) < 0) {      // erased
            Store.Ram.AsSpan(Block, Size + 2).Clear(); "UI_BACKUP_DATA"u8.CopyTo(B); Put(0x10, 0x20); for (int i = 0; i < parts.Length; i++) Encoding.Unicode.GetBytes(parts[i]).CopyTo(B[(0x14 + 0x20 * i)..]);
            Put(0x414, 0x60); Put(0x424, 8); Put(0x4d8, 0xffffffff); Put(0x4dc, 0xffffffff); Put(HeaderSum, Inverted(0, HeaderSum)); Put(Sum, Inverted(Contents, Size));
        }
        if (Word(Result) == 2 || Word(HeaderSum) != Inverted(0, HeaderSum) || Word(Sum) != Inverted(Contents, Size)) return;      // passed already, or not a valid block: leave it to the unit
        Put(Result, 2); Put(Sum, Inverted(Contents, Size)); Put(Valid, 1); k.Log("== factory self-check stored as passed in the unit's memory");
    }
}
