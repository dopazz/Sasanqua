// The unit's MP4 splitter glues several AAC frames together without saying how long each is; its sound processor finds the ends itself, Windows' decoder cannot.
// So the frame table of the .m4a file is read here, and each piece is found again in the file by position, length and first bytes.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
class Mp4Frames {
    readonly string path; readonly List<(long at, int n)> frames = new(); int next; public bool Ok => frames.Count > 0;
    public Mp4Frames(string path) { this.path = path; try { using var f = Open(); Boxes(f, 0, f.Length, null); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException) { frames.Clear(); } }
    FileStream Open() => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    static uint U(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
    void Boxes(FileStream f, long at, long end, Dictionary<string, byte[]> track) {
        var h = new byte[16];
        while (at + 8 <= end && frames.Count == 0) {
            f.Position = at; f.ReadAtLeast(h, 16, false); long n = U(h, 0); int head = 8; string type = Encoding.Latin1.GetString(h, 4, 4); if (n == 1) { n = (long)BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(8)); head = 16; } if (n == 0) n = end - at; if (n < head || at + n > end) return;
            if (type is "moov" or "mdia" or "minf" or "stbl") Boxes(f, at + head, at + n, track);
            else if (type == "trak") { var t = new Dictionary<string, byte[]>(); Boxes(f, at + head, at + n, t); Table(t); }
            else if (track != null && type is "stsd" or "stsz" or "stsc" or "stco" or "co64" && n < 64 << 20) { var b = new byte[n - head]; f.Position = at + head; f.ReadExactly(b); track[type] = b; }
            at += n;
        }
    }
    void Table(Dictionary<string, byte[]> t) {
        if (!t.TryGetValue("stsd", out var d) || d.Length < 16 || Encoding.Latin1.GetString(d, 12, 4) != "mp4a" || !t.TryGetValue("stsz", out var z) || !t.TryGetValue("stsc", out var c)) return;
        bool big = !t.TryGetValue("stco", out var o); if (big && !t.TryGetValue("co64", out o)) return; int count = (int)U(z, 8), all = (int)U(z, 4), runs = (int)U(c, 4), chunks = (int)U(o, 4), k = 0;
        for (int r = 0; r < runs; r++) for (uint ch = U(c, 8 + 12 * r); ch <= chunks && (r + 1 == runs || ch < U(c, 20 + 12 * r)); ch++) {
            long at = big ? (long)BinaryPrimitives.ReadUInt64BigEndian(o.AsSpan(8 + 8 * (int)(ch - 1))) : U(o, 8 + 4 * (int)(ch - 1)); for (uint i = U(c, 12 + 12 * r); i > 0 && k < count; i--, k++) { int n = all != 0 ? all : (int)U(z, 12 + 4 * k); frames.Add((at, n)); at += n; }
        }
    }
    // the lengths of the frames in this piece, or null when the piece is not from this file
    public List<int> Split(byte[] b) {
        if (b.Length == 0 || !Ok) return null; using var f = Open(); var x = new byte[Math.Min(b.Length, 64)];
        for (int t = 0; t < frames.Count; t++) {
            int i = (next + t) % frames.Count, n = 0, e = i; while (e < frames.Count && n < b.Length) n += frames[e++].n; if (n != b.Length) continue;
            f.Position = frames[i].at; if (f.ReadAtLeast(x, x.Length, false) < x.Length || !b.AsSpan(0, Math.Min(x.Length, frames[i].n)).SequenceEqual(x.AsSpan(0, Math.Min(x.Length, frames[i].n)))) continue;
            next = e % frames.Count; var r = new List<int>(); for (; i < e; i++) r.Add(frames[i].n); return r;
        }
        return null;
    }
}
