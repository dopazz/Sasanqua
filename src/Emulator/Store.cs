// What the unit keeps while it is off: flash and battery-backed memory (DRF1:) and the end of the built-in memory card (DSK7:).
// Without a file it is a blank unit and everything is forgotten at the end of the run.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
static class Store {
    public const int Sect = 0x10000, RamSize = 8 * Sect; public static readonly byte[] Ram = new byte[RamSize];
    static readonly Dictionary<string, byte[]> parts = new();      // "flash_<kind>_<section>" and "card_<block>", 64 KB each
    public static string File; static FileStream guard;
    static Store() => Blank();
    static void Blank() { parts.Clear(); Array.Clear(Ram); for (int i = 0; i < 8; i++) Array.Fill(Ram, (byte)0xff, i * Sect, 32); }
    public static bool Has(string name) => parts.ContainsKey(name);
    public static byte[] Part(string name, byte fill) { if (!parts.TryGetValue(name, out var b)) { parts[name] = b = new byte[Sect]; Array.Fill(b, fill); } return b; }
    // One emulator at a time may use a file. False: another one has it, so this run starts from the saved state but saves nothing.
    public static bool Use(string file, bool blank) {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))); bool mine = true;
        try { guard = new FileStream(file + ".lock", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { mine = false; }
        Blank(); if (!blank && System.IO.File.Exists(file)) Load(file); File = mine ? file : null; return mine;
    }
    static void Load(string file) {
        using var z = ZipFile.OpenRead(file); foreach (var e in z.Entries) { var b = e.FullName == "ram" ? Ram : new byte[Sect]; if (e.Length != b.Length) throw new InvalidDataException($"{file}: {e.FullName} has the wrong size"); using var s = e.Open(); s.ReadExactly(b); if (b != Ram) parts[e.FullName] = b; }
    }
    public static void Save() {
        if (File == null) return; string t = File + ".new";
        using (var z = new ZipArchive(System.IO.File.Create(t), ZipArchiveMode.Create)) { void Put(string n, byte[] b) { using var s = z.CreateEntry(n, CompressionLevel.Fastest).Open(); s.Write(b); } Put("ram", Ram); foreach (var (n, b) in parts) Put(n, b); }
        System.IO.File.Move(t, File, true);
    }
}
// sdbus.dll: 2c = state of a card slot. The built-in card of DSK7: sits in slot 0; there are no other slots
unsafe class SdBus : Device {
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        if (code != 0x2c || ob == 0 || ol < 208) { base.Ioctl(k, dev, code, ib, il, ob, ol, pr); return; }
        Note(k, code, ib, il, ob, ol); k.Fill(ob, 0, ol); if (il > 0 && k.Read(ib, 1)[0] == 0) k.Cpu.W32(ob + 0x90, 1);      // 90: card there; a4 on: error reports, none
        if (pr != 0) k.Cpu.W32(pr, 208); k.Ret(1);
    }
}
// the storage calls for DSK7:, which has one partition (made up: its real contents are not in the update file), mounted as \SD
unsafe partial class Kernel {
    class StoreObj : KObj { } class PartObj : KObj { } bool sdMounted; string sdPart;
    void PartInfo(uint p) {
        Fill(p + 4, 0, 292); PutW(p + 4, sdPart); PutW(p + 68, "FATFS.DLL"); PutW(p + 132, sdMounted ? "SD" : ""); Cpu.W32(p + 264, 0x120000); Cpu.W32(p + 288, sdMounted ? 0x10u : 0); Cpu.W32(p + 292, 0x0c);      // size in sectors, attributes (10: mounted), type
    }
    void AddStores() {
        var c = Cpu; sdMounted = false; sdPart = "Part00";
        Hook("OpenStore", () => { string n = WStr(c.R[4]); if (n.Trim('\\') != "DSK7:") { Log($"OpenStore {n} refused, from {Where(c.pr)}"); Fail(2, 0xffffffff); return; } Log("OpenStore " + n); Ret(NewH(new StoreObj())); });
        Hook("FindFirstPartition", () => { if (Obj<StoreObj>(c.R[4]) == null) { Fail(6, 0xffffffff); return; } PartInfo(c.R[5]); Ret(NewH(new PartObj())); });
        Hook("FindNextPartition", () => Fail(18)); Hook("FindClosePartition", () => { Close(c.R[4]); Ret(1); });
        Hook("OpenPartition", () => { if (Obj<StoreObj>(c.R[4]) == null || WStr(c.R[5]) != sdPart) { Fail(2, 0xffffffff); return; } Ret(NewH(new PartObj())); });
        Hook("GetPartitionInfo", () => { if (Obj<PartObj>(c.R[4]) == null) { Fail(6); return; } PartInfo(c.R[5]); Ret(1); });
        Hook("RenamePartition", () => { if (Obj<PartObj>(c.R[4]) == null) { Fail(6); return; } sdPart = WStr(c.R[5]); Log("DSK7: partition renamed to " + sdPart); Ret(1); });
        Hook("MountPartition", () => { if (Obj<PartObj>(c.R[4]) == null) { Fail(6); return; } if (sdMounted) { Fail(170); return; } sdMounted = true; Directory.CreateDirectory(Overlay("SD")); Log("DSK7: partition mounted as \\SD"); Ret(1); });
        Hook("DismountPartition", () => { if (Obj<PartObj>(c.R[4]) == null) { Fail(6); return; } sdMounted = false; Log("DSK7: partition dismounted"); Ret(1); });
    }
}
// The built-in memory card as a bare disk: what was written, else the archive with the voice and picture files (section DATA of the update file) at its place, else zeros.
unsafe class Card : Device {
    public const long ArchiveAt = 0x25000000; const uint Sectors = 0x752000;      // size: as far as the unit itself uses the card (made up, the real one may be bigger)
    static void Archive(Kernel k, long at, Span<byte> to) {
        long s = Math.Max(at, ArchiveAt), e = Math.Min(at + to.Length, ArchiveAt + k.Fw.ArchiveSize); if (s < e) k.Fw.ReadArchive(s - ArchiveAt, to.Slice((int)(s - at), (int)(e - s)));
    }
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        var c = k.Cpu;
        if (code == 0x71c00) { Note(k, code, ib, il, ob, ol); uint o = ob != 0 ? ob : ib; if (o != 0 && (ob != 0 ? ol : il) >= 24) { k.Fill(o, 0, 24); c.W32(o, Sectors); c.W32(o + 4, 512); } if (pr != 0) c.W32(pr, 24); k.Ret(1); return; }      // DISK_INFO
        bool read = code is 2 or 0x75c08; if (!read && code is not (3 or 0x79c0c) || il < 28) { base.Ioctl(k, dev, code, ib, il, ob, ol, pr); return; }
        Note(k, code, ib, il, ob, ol); long at = c.R32(ib) * 512L; uint total = 0;      // request: first sector, sectors, pieces, status, callback, then per piece address and length
        for (uint i = 0; i < c.R32(ib + 8) && 20 + 8 * i + 8 <= il; i++) {
            uint buf = c.R32(ib + 20 + 8 * i), n = c.R32(ib + 24 + 8 * i);
            for (uint d = 0; d < n;) {
                int o = (int)(at % Store.Sect); uint t = Math.Min(n - d, (uint)(Store.Sect - o)); string name = $"card_{at / Store.Sect:x}";
                if (read && !Store.Has(name)) { var e = new byte[t]; Archive(k, at, e); k.Write(buf + d, e); }
                else if (read) k.Write(buf + d, Store.Part(name, 0).AsSpan(o, (int)t));
                else { if (!Store.Has(name)) Archive(k, at - o, Store.Part(name, 0)); k.Read(buf + d, t).CopyTo(Store.Part(name, 0), o); }
                d += t; at += t;
            }
            total += n;
        }
        c.W32(ib + 12, 0); if (pr != 0) c.W32(pr, total); k.Ret(1);
    }
}
