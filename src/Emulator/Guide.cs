// The lines the unit draws over the backup camera. The unit keeps them, measured for its car, in flash under the name REARCAMERA_INFO; the update file has no such record
// and the unit's built-in replacement has the same shape for every steering angle. So a unit without a record gets this one, calculated for a car like a 2015 CR-V.
// Everything here is an estimate of ours, not Honda's. The option "nolines" leaves the record out.
using System;
using System.IO;
static class Guide {
    // the camera: metres above the ground at the rear bumper, looking down; x to the right, z backwards from the bumper
    public const double Height = 1.0, Focal = 260; public const int CenterX = 400, CenterY = 240; static readonly double Sin = Math.Sin(Math.PI / 6), Cos = Math.Cos(Math.PI / 6);
    // direction in which a point of the picture looks: right, down, back
    public static (double x, double y, double z) Ray(int px, int py) { double x = (px + 0.5 - CenterX) / Focal, y = (py + 0.5 - CenterY) / Focal; return (x, y * Cos + Sin, Cos - y * Sin); }
    static (double x, double y) See((double x, double z) p) { double depth = p.z * Cos + Height * Sin; return (CenterX + Focal * p.x / depth, CenterY + Focal * (Height * Cos - p.z * Sin) / depth); }

    // the car
    const double Half = 0.95, Wheelbase = 2.62, Overhang = 1.0, Ratio = 17.7, Lock = 558;      // half the width with a small margin; rear axle to bumper; steering wheel degrees per degree of the front wheels; furthest turn of the steering wheel
    // where a point of the rear bumper (side: -1 left corner, 1 right corner) is after driving back so many metres with the steering wheel held at an angle (positive: to the right in the picture)
    static (double x, double z) Path(double side, double metres, double wheel) {
        double x = side * Half; if (Math.Abs(wheel) < 1) return (x, metres); double r = Wheelbase / Math.Tan(Math.Clamp(wheel, -Lock, Lock) / Ratio * Math.PI / 180), turn = metres / Math.Sqrt(r * r + Overhang * Overhang) * Math.Sign(r), vx = x - r;
        return (r + vx * Math.Cos(turn) + Overhang * Math.Sin(turn), -Overhang - vx * Math.Sin(turn) + Overhang * Math.Cos(turn));
    }

    const int Kind = 1, Section = 10, At = 0x7400, Size = 0x1214, Fixed = 0x20, Bent = 0xfc; const double Far = 3, Middle = 2, Near = 1, Stop = 0.6, End = 0.48;      // metres behind the bumper: the bars, the dashed line, the lower end of the side lines
    // After its first start the unit uses its own copy of the lines, kept with the saved settings in the backup memory (block UI_BACKUP_DATA_S, "Camera"). A unit saved before it had
    // the calculated lines still has the built-in ones there: exactly those are replaced, anything else is left alone. Checksum of a block's contents: all bits of the sum of its words, inverted.
    // Two parts, each at its own place there: the plain camera, and the camera with several views (fixed lines normal, wide and from above; bent shapes normal and wide).
    const int Length = 0x440, Sum = 0x4c4, Data = 0x518, Several = 0x604, Normal = Several, Wide = 0x6e0, NormalBent = 0x80c, WideBent = 0xd0c;
    static readonly (int record, int saved, int size)[] parts = { (Fixed, 4, 0x5dc), (Several, 0x5e4, 0xc08) };
    static void Replace(Kernel k, byte[] old, byte[] now) {
        var ram = Store.Ram; var name = "UI_BACKUP_DATA_S"u8;
        for (int b = 0; b + Data <= ram.Length; b += 0x200) {
            if (!ram.AsSpan(b, name.Length).SequenceEqual(name)) continue; int n = BitConverter.ToInt32(ram, b + Length);
            foreach (var (record, saved, size) in parts) {
                if (n < saved + size || n % 4 != 0 || b + Data + n > ram.Length || !ram.AsSpan(b + Data + saved, size).SequenceEqual(old.AsSpan(record, size)) || BitConverter.ToUInt32(ram, b + Sum) != Total(n)) continue;
                now.AsSpan(record, size).CopyTo(ram.AsSpan(b + Data + saved)); BitConverter.TryWriteBytes(ram.AsSpan(b + Sum), Total(n)); k.Log($"== camera lines in the unit's saved settings replaced by the calculated ones ({(record == Fixed ? "plain camera" : "several views")})");
            }
            uint Total(int size) { uint t = 0; for (int i = 0; i < size; i += 4) t += BitConverter.ToUInt32(ram, b + Data + i); return ~t; }
        }
    }
    public static void Keep(Kernel k) {
        if (k.Opts.Contains("nolines")) return; var flash = Store.Part($"flash_{Kind}_{Section}", 0xff);
        // the rest of the record (the view from above) stays as in the unit's built-in one, found by its first line: 200,100 190,130
        var rom = k.Fw.Rom("Startup.exe"); int p = rom.AsSpan().IndexOf(new byte[] { 200, 0, 100, 0, 190, 0, 130, 0 }) - Fixed; if (p < 0) { k.Log("== no built-in camera lines found, none stored"); return; }
        byte[] old = rom[p..(p + Size)], d = (byte[])old.Clone(); int o = Fixed; void Put((double x, double y) q) { BitConverter.TryWriteBytes(d.AsSpan(o), (short)Math.Clamp(Math.Round(q.x), -2000, 2000)); BitConverter.TryWriteBytes(d.AsSpan(o + 2), (short)Math.Clamp(Math.Round(q.y), -2000, 2000)); o += 4; }
        void Straight((double x, double y) a, (double x, double y) b, int n) { for (int i = 0; i < n; i++) Put((a.x + (b.x - a.x) * i / (n - 1), a.y + (b.y - a.y) * i / (n - 1))); }
        (double x, double y) S(double side, double m, double w = 0) => See(Path(side, m, w));
        void Straights(int at) {
            o = at; Straight(S(-1, Far), S(-1, End), 10); Straight(S(1, Far), S(1, End), 10); Straight(S(-1, Far), S(1, Far), 5); Straight(S(-1, Middle), S(1, Middle), 10); Straight(S(-1, Near), S(1, Near), 10); Straight(S(-0.9, Stop), S(0.9, Stop), 10);
        }
        void Shapes(int at) {
            o = at; const double Inner = 0.65;      // where the short bars end
            for (int i = 0; i < 16; i++) {
                double w = (i < 8 ? i - 8 : i - 7) * 90;
                foreach (int side in new[] { -1, 1 }) { foreach (double m in new[] { Far, Middle, 1.45, Near, 0.7, End }) Put(S(side, m, w)); Put(S(side * Inner, Middle, w)); Put(S(side * Inner, Near, w)); }
                Put(S(-1, Far, w)); Put(S(1, Far, w)); Put(S(-0.9, Stop, w)); Put(S(0.9, Stop, w));
            }
        }
        void Check() { uint sum = 0; for (int i = 4; i < Size; i += 4) sum += BitConverter.ToUInt32(d, i); BitConverter.TryWriteBytes(d, sum); }
        Straights(Fixed); Shapes(Bent); Check(); var before = (byte[])d.Clone();      // what the emulator stored until 2026-12-29: the plain camera only
        Straights(Normal); Straights(Wide); Shapes(NormalBent); Shapes(WideBent); Check();
        if (flash.AsSpan(At, Size).IndexOfAnyExcept((byte)0xff) < 0 || flash.AsSpan(At, Size).SequenceEqual(before)) { d.CopyTo(flash, At); k.Log("== camera lines calculated for this car and stored in the unit's flash"); }
        if (flash.AsSpan(At, Size).SequenceEqual(d)) Replace(k, old, d);
    }
}
