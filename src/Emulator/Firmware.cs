// The unit's software, read straight out of the update file SwUpdate.mef; nothing is unpacked to disk.
// Section table: text in the header. NAVI = Windows CE ROM image (NK.bin): programs, which are put back into normal .exe/.dll form here, and loose files.
// SYS = program of the second processor. DATA = an archive ("UIDF") with voice files and pictures, which the unit keeps on its memory card; image.iarc in it holds the pictures.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32.SafeHandles;
sealed class Firmware : IDisposable {
    public const string FileName = "SwUpdate.mef";
    readonly SafeFileHandle file; readonly long length; public readonly string Version;
    readonly Dictionary<string, Func<byte[]>> rom = new(StringComparer.OrdinalIgnoreCase); readonly ConcurrentDictionary<string, byte[]> built = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (long at, int size)> images = new(StringComparer.OrdinalIgnoreCase);
    readonly long navi, naviSize, sys, sysSize, archive; readonly uint romBase; public readonly long ArchiveSize;

    public Firmware(string path) {
        file = File.OpenHandle(path); length = RandomAccess.GetLength(file);
        try {
            string head = Encoding.Latin1.GetString(Take(0, (int)Math.Min(0x1000, length))); int table = head.IndexOf("[MODULE_0]"); if (table < 0) throw new InvalidDataException("it is not a head unit update file");
            foreach (string line in head[table..].Split('\n')) {
                int eq = line.IndexOf('='); if (eq < 0) continue; string key = line[..eq], val = line[(eq + 1)..].Trim(); if (key == "VER_STR") Version = val; if (!key.EndsWith("_INF")) continue;
                var v = val.Split(',').Select(x => long.Parse(x[2..], NumberStyles.HexNumber)).ToArray();      // place, size, checksum, device, place in the unit
                if (v[0] + v[1] > length) throw new InvalidDataException($"it is incomplete ({length:N0} bytes)");
                switch (key) {
                    case "NAVI_INF": navi = v[0]; naviSize = v[1]; break;
                    case "SYS_INF": sys = v[0]; sysSize = v[1]; break;
                    case "DATA_INF" when v[4] == Card.ArchiveAt: archive = v[0]; ArchiveSize = v[1]; break;
                    case "DATA_INF" when archive != 0 && v[4] == Card.ArchiveAt + ArchiveSize: second = v[0]; firstSize = ArchiveSize; ArchiveSize += v[1]; break;
                }
            }
            if (navi == 0 || sys == 0 || archive == 0) throw new InvalidDataException("the system, sound or data section is missing");
            var mark = Take(navi + 0x240, 12); if (U(mark, 0) != 0x43454345) throw new InvalidDataException("it holds no Windows CE image");      // "ECEC", address and place of the ROM header
            romBase = U(mark, 4) - U(mark, 8); ReadRom(U(mark, 4)); ReadImages();
        } catch (Exception x) { file.Dispose(); if (x is InvalidDataException) throw; throw new InvalidDataException("it is damaged: " + x.Message, x); }
    }
    public void Dispose() => file.Dispose();

    // ---- raw bytes ----
    byte[] Take(long at, int n) { var b = new byte[n]; ReadAt(at, b); return b; }
    void ReadAt(long at, Span<byte> to) { while (to.Length > 0) { int n = RandomAccess.Read(file, to, at); if (n == 0) throw new EndOfStreamException("read past the end of the update file"); at += n; to = to[n..]; } }
    static uint U(byte[] b, int o) => BitConverter.ToUInt32(b, o); static ushort W(byte[] b, int o) => BitConverter.ToUInt16(b, o);

    // ---- what the unit asks for ----
    public IEnumerable<string> RomNames => rom.Keys;
    public byte[] Rom(string name) => rom.TryGetValue(name, out var make) ? built.GetOrAdd(name, _ => make()) : null;      // null: no such file. The caller must not change it
    public IEnumerable<string> ImageNames => images.Keys;
    public byte[] Image(string name) => images.TryGetValue(name, out var e) ? FromArchive(e.at, e.size) : null;      // a picture inside image.iarc
    public byte[] SecondProcessor() => Take(sys, (int)sysSize);

    // ---- the archive, in two sections of the update file ----
    readonly long firstSize = long.MaxValue, second;
    public void ReadArchive(long at, Span<byte> to) { int n = (int)Math.Clamp(firstSize - at, 0, to.Length); if (n > 0) ReadAt(archive + at, to[..n]); if (n < to.Length) ReadAt(second + at + n - firstSize, to[n..]); }
    byte[] FromArchive(long at, int n) { var b = new byte[n]; ReadArchive(at, b); return b; }
    // 'UIDF', size of the names, checksum, size of the data, ?; names: length in characters, name, size of the file; then the files one after another
    void ReadImages() {
        var h = FromArchive(0, 20); if (U(h, 0) != 0x46444955) throw new InvalidDataException("the data section is not an archive"); int size = (int)U(h, 4); var t = FromArchive(20, size); long at = 20 + size, arc = 0;
        for (int p = 0; p < size;) { int n = 2 * W(t, p); string name = Encoding.Unicode.GetString(t, p + 2, n); p += 2 + n; if (name.Replace('/', '\\').Equals("windows\\image.iarc", StringComparison.OrdinalIgnoreCase)) arc = at; at += U(t, p); p += 4; }
        if (arc == 0) throw new InvalidDataException("the pictures (image.iarc) are missing");
        var i = FromArchive(arc, 44); uint entries = U(i, 20), entrySize = U(i, 24), names = U(i, 28), nameSize = U(i, 32), data = U(i, 36); byte[] e = FromArchive(arc + entries, (int)entrySize), s = FromArchive(arc + names, (int)nameSize);
        for (int o = 0; o + 16 <= e.Length; o += 16) { int a = (int)U(e, o + 4), z = a; while (W(s, z) != 0) z += 2; images[Encoding.Unicode.GetString(s, a, z - a).Replace('/', '\\')] = (arc + data + U(e, o + 8), (int)U(e, o + 12)); }
    }

    // ---- Windows CE ROM ----
    long Rva(uint address) { long o = (long)address - romBase; if (o < 0 || o > naviSize) throw new InvalidDataException($"address {address:x} is outside the ROM"); return navi + 0x200 + o; }
    byte[] At(uint address, int n) => Take(Rva(address), n);
    string Name(uint address) { long p = Rva(address); var b = Take(p, (int)Math.Min(64, length - p)); string s = Encoding.ASCII.GetString(b, 0, Array.IndexOf(b, (byte)0)); return s[(s.LastIndexOfAny(new[] { '\\', '/' }) + 1)..]; }
    void ReadRom(uint header) {
        var h = At(header, 84); int programs = (int)U(h, 16), files = (int)U(h, 48); var t = At(header + 84, programs * 32 + files * 28);
        for (int i = 0; i < files; i++) { int o = programs * 32 + i * 28; int real = (int)U(t, o + 12), packed = (int)U(t, o + 16); uint at = U(t, o + 24); rom[Name(U(t, o + 20))] = () => { var d = At(at, packed); return packed == real ? d : Unpack(d, real); }; }
        for (int i = 0; i < programs; i++) { int o = i * 32; uint e32 = U(t, o + 20), o32 = U(t, o + 24); rom[Name(U(t, o + 16))] = () => Program(e32, o32); }
    }
    // A program lies in the ROM as sections without a file header: write the header anew.
    byte[] Program(uint e32, uint o32) {
        const int Align = 0x200; var e = At(e32, 110); int n = W(e, 0); var s = At(o32, 24 * n); var body = new byte[n][]; uint image = 0; int hs = 0x80 + 24 + 224 + 40 * n + Align - 1 & ~(Align - 1), total = hs;
        for (int i = 0; i < n; i++) {
            uint vs = U(s, 24 * i), rva = U(s, 24 * i + 4), ps = U(s, 24 * i + 8), at = U(s, 24 * i + 12); bool packed = (U(s, 24 * i + 20) & 0x2000) != 0; var d = At(at, (int)(packed ? ps : Math.Min(ps, vs)));
            if (packed) d = Unpack(d, (int)Math.Min(vs, U3(d, 0))); body[i] = d; image = Math.Max(image, rva + vs); total += d.Length + Align - 1 & ~(Align - 1);
        }
        var f = new byte[total]; void P4(int o, uint v) => BitConverter.TryWriteBytes(f.AsSpan(o), v); void P2(int o, int v) => BitConverter.TryWriteBytes(f.AsSpan(o), (ushort)v);
        P2(0, 0x5a4d); P4(60, 0x80); P4(0x80, 0x4550); P2(0x84, 0x1a6); P2(0x86, n); P2(0x94, 224); P2(0x96, W(e, 2));
        const int Opt = 0x98; P2(Opt, 0x10b); f[Opt + 2] = 9; P4(Opt + 16, U(e, 4)); P4(Opt + 20, 0x1000); P4(Opt + 24, 0x1000); P4(Opt + 28, U(e, 8)); P4(Opt + 32, 0x1000); P4(Opt + 36, Align); P2(Opt + 40, 7); P2(Opt + 48, W(e, 12)); P2(Opt + 50, W(e, 14));
        P4(Opt + 56, image + 0xfff & ~0xfffu); P4(Opt + 60, (uint)hs); P2(Opt + 68, W(e, 108)); P4(Opt + 72, 0x10000); P4(Opt + 76, 0x1000); P4(Opt + 80, 0x100000); P4(Opt + 84, 0x1000); P4(Opt + 92, 16);
        e.AsSpan(36, 7 * 8).CopyTo(f.AsSpan(Opt + 96));      // the first seven directories; the ROM uses the others for something else
        for (int i = 0, p = hs; i < n; i++) {
            int q = Opt + 224 + 40 * i, len = body[i].Length + Align - 1 & ~(Align - 1); Encoding.ASCII.GetBytes(".sec" + i).CopyTo(f, q);
            P4(q + 8, U(s, 24 * i)); P4(q + 12, U(s, 24 * i + 4)); P4(q + 16, (uint)len); P4(q + 20, (uint)p); P4(q + 36, U(s, 24 * i + 20) & ~0x2000u); body[i].CopyTo(f, p); p += len;
        }
        return f;
    }
    static int U3(byte[] b, int o) => b[o] | b[o + 1] << 8 | b[o + 2] << 16;
    // Packed in pages of 4 KB. First the unpacked size and the end of each page's data, 3 bytes each.
    static byte[] Unpack(byte[] d, int size) {
        int n = (size + 4095) / 4096, p = 3 * (n + 1); if (U3(d, 0) != size) throw new InvalidDataException("packed file with a wrong size"); var o = new byte[size];
        for (int i = 0; i < n; i++) {
            int e = U3(d, 3 * (i + 1)), want = Math.Min(4096, size - 4096 * i), have = e - p; var to = o.AsSpan(4096 * i, want);
            if (have == want) d.AsSpan(p, have).CopyTo(to);
            else if (have != 0) { if (U(d, p) != 16 || U(d, p + 4) != want || U(d, p + 8) != have - 16) throw new InvalidDataException("packed page with a wrong header"); new Lzx(d, p + 16, e).Page(to); }      // nothing stored: zeros
            p = e;
        }
        return o;
    }

    // One page of LZX, as in Microsoft's cabinet files, with a window of 64 KB.
    struct Lzx {
        readonly byte[] d; int at; readonly int end; ulong bits; int count;
        public Lzx(byte[] d, int at, int end) { this.d = d; this.at = at; this.end = end; bits = 0; count = 0; }
        int Byte(int o) => o < end ? d[o] : 0;
        int Peek(int k) { while (count < k) { bits = bits << 16 | (uint)(Byte(at) | Byte(at + 1) << 8); at += 2; count += 16; } return (int)(bits >> count - k & (1ul << k) - 1); }
        int Get(int k) { if (k == 0) return 0; int v = Peek(k); count -= k; return v; }
        // a code table: 'max' bits looked up at once; each entry is symbol << 5 | length
        int Symbol((int max, int[] t) c) { int v = c.t[Peek(c.max)]; if (v == 0) throw new InvalidDataException("bad code in packed data"); count -= v & 31; return v >> 5; }
        static (int, int[]) Codes(ReadOnlySpan<byte> len) {
            int max = 0; foreach (byte l in len) max = Math.Max(max, l); if (max == 0) return (1, new int[2]); var t = new int[1 << max]; int p = 0;
            for (int l = 1; l <= max; l++) for (int i = 0; i < len.Length; i++) if (len[i] == l) { int k = 1 << max - l; if (p + k > t.Length) throw new InvalidDataException("bad code table in packed data"); Array.Fill(t, i << 5 | l, p, k); p += k; }
            return (max, t);
        }
        void Lengths(Span<byte> L) {
            Span<byte> pre = stackalloc byte[20]; for (int k = 0; k < 20; k++) pre[k] = (byte)Get(4); var c = Codes(pre);
            for (int i = 0; i < L.Length;) {
                int s = Symbol(c), n = 1, v = 0;
                if (s == 17) n = Get(4) + 4; else if (s == 18) n = Get(5) + 20; else { if (s == 19) { n = Get(1) + 4; s = Symbol(c); } v = (L[i] - s + 17) % 17; }
                for (; n > 0 && i < L.Length; n--) L[i++] = (byte)v;
            }
        }
        const int Slots = 32;
        static int Extra(int slot) => slot < 4 ? 0 : Math.Min(slot / 2 - 1, 17);
        static readonly int[] Start = Starts(); static int[] Starts() { var s = new int[Slots]; for (int i = 1; i < Slots; i++) s[i] = s[i - 1] + (1 << Extra(i - 1)); return s; }
        public void Page(Span<byte> o) {
            int calls = Get(1) != 0 ? Get(16) << 16 | Get(16) : 0, p = 0, r0 = 1, r1 = 1, r2 = 1; Span<byte> main = stackalloc byte[256 + 8 * Slots], more = stackalloc byte[249], low = stackalloc byte[8]; main.Clear(); more.Clear();
            while (p < o.Length) {
                int kind = Get(3), n = Get(16) << 8 | Get(8), stop = p + n; if (stop > o.Length || n == 0) throw new InvalidDataException("packed block with a wrong size");
                if (kind == 3) {      // stored as it is
                    Get(count % 16 == 0 ? 16 : count % 16); at -= count / 16 * 2; bits = 0; count = 0; if (at + 12 + n > end) throw new InvalidDataException("packed data too short");
                    r0 = BitConverter.ToInt32(d, at); r1 = BitConverter.ToInt32(d, at + 4); r2 = BitConverter.ToInt32(d, at + 8); d.AsSpan(at + 12, n).CopyTo(o[p..]); p = stop; at += 12 + n + (n & 1); continue;
                }
                if (kind is not (1 or 2)) throw new InvalidDataException("unknown packed block"); (int, int[]) aligned = default; if (kind == 2) { for (int k = 0; k < 8; k++) low[k] = (byte)Get(3); aligned = Codes(low); }
                Lengths(main[..256]); Lengths(main[256..]); var mt = Codes(main); Lengths(more); var lt = Codes(more);
                while (p < stop) {
                    int c = Symbol(mt); if (c < 256) { o[p++] = (byte)c; continue; }
                    c -= 256; int l = c & 7, slot = c >> 3, from; if (l == 7) l += Symbol(lt); l += 2;
                    if (slot == 0) from = r0; else if (slot == 1) { from = r1; r1 = r0; r0 = from; } else if (slot == 2) { from = r2; r2 = r0; r0 = from; }
                    else { int x = Extra(slot); from = Start[slot] - 2 + (kind == 2 && x >= 3 ? (Get(x - 3) << 3) + Symbol(aligned) : Get(x)); r2 = r1; r1 = r0; r0 = from; }
                    if (from <= 0 || from > p || p + l > stop) throw new InvalidDataException("packed data points outside the page"); for (; l > 0; l--, p++) o[p] = o[p - from];
                }
            }
            if (calls != 0) for (int i = 0; i < o.Length - 10;) {      // targets of x86 calls were made absolute before packing, also in SH-4 code
                if (o[i] != 0xe8) { i++; continue; } int a = BitConverter.ToInt32(o[(i + 1)..]); if (a >= -i && a < calls) BitConverter.TryWriteBytes(o[(i + 1)..], a >= 0 ? a - i : a + calls); i += 5;
            }
        }
    }
}
