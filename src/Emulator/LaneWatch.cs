// A drawn picture for LaneWatch, the camera under the right door mirror: the car's own side at the left, the lane beside it and two cars behind. Like a mirror, the picture is reversed.
// Camera and reference lines were measured on a photograph of a real one (another Honda). The unit draws only the bars above and below; the lines belong to the camera, the unit switches them (530B).
using System;
static class LaneWatch {
    const int W = 800, H = 480, N = 2, SW = W * N, SH = H * N; const double Focal = 430, EyeX = 120, EyeY = 215, Height = 1;      // N: drawn larger, then averaged; Eye: where the road vanishes; Height: metres above the ground
    static byte[] plain, lined; static float[] px;
    public static byte[] Picture(bool lines) => lines ? lined ??= Lines((byte[])Plain().Clone()) : Plain();
    static byte[] Plain() => plain ??= Draw();
    static (double x, double y) See(double x, double up, double back) => (EyeX + Focal * x / back, EyeY + Focal * (Height - up) / back);

    static byte[] Lines(byte[] p) {      // from metre 0.75 to 2.1 beside the car
        foreach (var (back, thick, r, g, b) in new[] { (3.07, 5, 214, 38, 34), (6.5, 3, 236, 122, 36), (10.7, 2, 196, 120, 60) }) {
            int y = (int)See(0, 0, back).y, a = (int)See(0.75, 0, back).x, e = (int)See(2.1, 0, back).x;
            for (int j = y; j < y + thick; j++) for (int i = a; i <= e; i++) { int o = (j * W + i) * 3; p[o] = (byte)r; p[o + 1] = (byte)g; p[o + 2] = (byte)b; }
        }
        return p;
    }
    static double Noise(int x, int y) { uint n = (uint)(x * 374761393 + y * 668265263); n = (n ^ n >> 13) * 1274126177; return ((n ^ n >> 16) & 1023) / 1023.0; }
    static double Soft(double x, double y) { int i = (int)Math.Floor(x), j = (int)Math.Floor(y); double u = x - i, v = y - j; u *= u * (3 - 2 * u); v *= v * (3 - 2 * v); return (Noise(i, j) * (1 - u) + Noise(i + 1, j) * u) * (1 - v) + (Noise(i, j + 1) * (1 - u) + Noise(i + 1, j + 1) * u) * v; }
    static void Put(int x, int y, double r, double g, double b, double a = 1) { int o = (y * SW + x) * 3; px[o] += (float)((r - px[o]) * a); px[o + 1] += (float)((g - px[o + 1]) * a); px[o + 2] += (float)((b - px[o + 2]) * a); }

    // a filled shape, points in picture coordinates; the colour may change from top to bottom
    static void Fill((double x, double y)[] p, (double r, double g, double b) top, (double r, double g, double b)? low = null, double a = 1) {
        double y0 = double.MaxValue, y1 = double.MinValue; foreach (var q in p) { y0 = Math.Min(y0, q.y); y1 = Math.Max(y1, q.y); } var end = low ?? top; var cut = new double[p.Length];
        for (int y = Math.Max(0, (int)(y0 * N)); y < Math.Min(SH, y1 * N + 1); y++) {
            double c = (y + 0.5) / N, t = y1 > y0 ? Math.Clamp((c - y0) / (y1 - y0), 0, 1) : 0; int n = 0;
            for (int i = 0; i < p.Length; i++) { var u = p[i]; var v = p[(i + 1) % p.Length]; if (u.y <= c != v.y <= c) cut[n++] = u.x + (c - u.y) * (v.x - u.x) / (v.y - u.y); }
            Array.Sort(cut, 0, n);
            for (int i = 0; i + 1 < n; i += 2) for (int x = Math.Max(0, (int)Math.Ceiling(cut[i] * N - 0.5)); x < Math.Min(SW, cut[i + 1] * N - 0.5); x++) Put(x, y, top.r + (end.r - top.r) * t, top.g + (end.g - top.g) * t, top.b + (end.b - top.b) * t, a);
        }
    }
    static (double, double)[] Round(double x, double y, double w, double h) { var p = new (double, double)[28]; for (int i = 0; i < p.Length; i++) { double t = i * Math.Tau / p.Length; p[i] = (x + w * Math.Cos(t), y + h * Math.Sin(t)); } return p; }

    // A car coming up from behind: its near side at so many metres beside the camera, its front so many metres back. Seen are the front and the side next to us.
    static void Car(double at, double back, (double r, double g, double b) paint) {
        const double Wide = 1.78, Long = 4.5; (double, double) P(double x, double up, double z) => See(at + x, up, back + z); (double, double)[] S(params (double x, double up, double z)[] p) => Array.ConvertAll(p, q => P(q.x, q.up, q.z));
        (double r, double g, double b) Tone(double f) => (Math.Min(255, paint.r * f), Math.Min(255, paint.g * f), Math.Min(255, paint.b * f)); var glass = (38.0, 48.0, 58.0); var black = (22.0, 22.0, 24.0);
        Fill(S((-0.25, 0, 0.1), (Wide + 1.5, 0, 0.5), (Wide + 1.7, 0, 3.6), (0.1, 0, Long)), black, a: 0.55);      // shadow, the sun is at the left
        void Wheel(double z) { var p = new (double, double)[24]; var q = new (double, double)[24]; for (int i = 0; i < 24; i++) { double t = i * Math.Tau / 24; p[i] = P(0, 0.32 + 0.33 * Math.Sin(t), z + 0.33 * Math.Cos(t)); q[i] = P(-0.01, 0.32 + 0.2 * Math.Sin(t), z + 0.2 * Math.Cos(t)); } Fill(p, black); Fill(q, (150, 152, 156)); }
        Fill(S((0, 0.28, 0.1), (0, 0.72, 0), (0, 0.92, 1.1), (0, 1.0, 3.7), (0, 0.98, Long), (0, 0.3, Long)), Tone(0.74), Tone(0.5));      // side
        Fill(S((0, 0.92, 1.15), (0.16, 1.4, 1.95), (0.16, 1.42, 3.1), (0, 1.0, 3.9)), glass); Fill(S((0.13, 1.38, 1.95), (0.16, 1.46, 1.95), (0.16, 1.46, 3.1), (0.13, 1.38, 3.1)), Tone(0.8)); Fill(S((0, 0.95, 2.4), (0.16, 1.42, 2.45), (0.16, 1.42, 2.55), (0, 0.95, 2.5)), Tone(0.6));
        Wheel(0.85); Wheel(3.55);
        Fill(S((0, 0.72, 0), (Wide, 0.72, 0), (Wide, 0.95, 1.15), (0, 0.95, 1.15)), Tone(1.12), Tone(0.98));      // hood
        Fill(S((0.05, 0.94, 1.12), (Wide - 0.05, 0.94, 1.12), (Wide - 0.2, 1.42, 1.95), (0.2, 1.42, 1.95)), (92, 112, 130), glass); Fill(S((0.16, 1.4, 1.95), (Wide - 0.16, 1.4, 1.95), (Wide - 0.24, 1.47, 2.3), (0.24, 1.47, 2.3)), Tone(1.05));
        Fill(S((0.03, 0.2, 0), (Wide - 0.03, 0.2, 0), (Wide, 0.45, 0), (Wide, 0.7, 0), (Wide - 0.1, 0.77, 0), (0.1, 0.77, 0), (0, 0.7, 0), (0, 0.45, 0)), Tone(1), Tone(0.72));      // front
        Fill(S((0.58, 0.58, 0), (Wide - 0.58, 0.58, 0), (Wide - 0.52, 0.71, 0), (0.52, 0.71, 0)), black); Fill(S((0.4, 0.25, 0), (Wide - 0.4, 0.25, 0), (Wide - 0.5, 0.4, 0), (0.5, 0.4, 0)), black);
        foreach (double x in new[] { 0.06, Wide - 0.44 }) { Fill(S((x, 0.58, 0), (x + 0.38, 0.58, 0), (x + 0.38, 0.71, 0), (x, 0.73, 0)), (120, 126, 134)); Fill(S((x + 0.08, 0.61, 0), (x + 0.3, 0.61, 0), (x + 0.3, 0.69, 0), (x + 0.08, 0.7, 0)), (250, 250, 240)); }
        Fill(S((0.64, 0.43, 0), (Wide - 0.64, 0.43, 0), (Wide - 0.64, 0.55, 0), (0.64, 0.55, 0)), (214, 220, 226));      // licence plate, left blank
        foreach (double x in new[] { -0.17, Wide }) Fill(S((x, 0.95, 1.4), (x + 0.17, 0.95, 1.4), (x + 0.17, 1.08, 1.4), (x, 1.08, 1.4)), Tone(0.8));      // mirrors
    }

    static byte[] Draw() {
        px = new float[SW * SH * 3];
        for (int y = 0; y < SH; y++) for (int x = 0; x < SW; x++) {
            double cx = (x + 0.5) / N, cy = (y + 0.5) / N, back = Focal * Height / Math.Max(cy - EyeY, 0.01), side = (cx - EyeX) * back / Focal, grain = Noise(x, y) - 0.5;
            if (cy < EyeY) {      // sky, and trees that grow taller to the right, where they are nearer
                double t = cy / EyeY, tall = 10 + Math.Max(0, cx - EyeX) * 0.16; tall = Math.Min(tall, 112) * (0.72 + 0.4 * Soft(cx / 46 + 3, 1) + 0.22 * Soft(cx / 13, 7)) + 5 * Soft(cx / 3.5, 11);
                if (cx < EyeX) tall = 9 + 9 * Soft(cx / 18, 5); double up = EyeY - cy;
                if (up < tall) { double leaf = Soft(cx / 5, cy / 5) * 0.6 + Soft(cx / 2, cy / 2) * 0.4, light = 0.65 + 0.5 * up / tall; Put(x, y, (24 + 34 * leaf) * light, (36 + 42 * leaf) * light, (30 + 22 * leaf) * light); }
                else Put(x, y, 118 + 92 * t, 164 + 58 * t, 208 + 26 * t); continue;
            }
            if (back > 250) { Put(x, y, 128, 134, 134); continue; }
            double far = Math.Min(1, back / 90), worn = 7 * (Soft(side * 2.2, back * 0.35) - 0.5) + 9 * grain * (1 - far); bool line = side is > 1.03 and < 1.17 && (back + 1.2) % 12 < 3.4 || side is > 4.72 and < 4.86;
            if (line) Put(x, y, 206 + worn, 206 + worn, 200 + worn);
            else if (side < 7.4) { double v = 112 + 24 * far + worn - (Math.Abs(side - 2.1) < 0.3 || Math.Abs(side - 3.8) < 0.3 ? 5 : 0) + (side > 4.86 ? 9 : 0); Put(x, y, v, v + 2, v + 4); }      // lane with wheel tracks, shoulder
            else { double g = Soft(side * 3, back * 1.5); Put(x, y, 94 + 26 * g, 104 + 26 * g, 62 + 18 * g); }
        }
        Car(1.75, 34, (72, 84, 104)); Car(-1.9, 21, (150, 30, 34)); Car(1.62, 5.6, (214, 218, 222));
        // the own car: silver, rear door and rear fender, drawn flat
        Fill(new (double, double)[] { (0.0, 0), (22, 0), (36, 58), (67, 172), (90, 214), (106, 264), (124, 316), (133, 372), (134, 432), (130, 480), (0.0, 480) }, (188, 196, 206), (112, 120, 132));
        Fill(new (double, double)[] { (0.0, 0), (16, 0), (29, 60), (55, 166), (58, 182), (0.0, 194) }, (74, 98, 122), (24, 30, 38)); Fill(new (double, double)[] { (0.0, 60), (18, 70), (44, 168), (0.0, 178) }, (150, 176, 198), (60, 78, 94), 0.35);      // window and what it mirrors
        Fill(new (double, double)[] { (0.0, 194), (58, 182), (62, 188), (0.0, 201) }, (30, 32, 36)); Fill(new (double, double)[] { (0.0, 262), (84, 246), (101, 262), (0.0, 284) }, (232, 238, 244), (178, 186, 196), 0.75);      // trim below the window, light on the edge along the side
        Fill(new (double, double)[] { (0.0, 372), (114, 352), (130, 366), (134, 432), (130, 480), (0.0, 480) }, (92, 100, 112), (44, 48, 54), 0.8); Fill(new (double, double)[] { (98.0, 480), (104, 420), (118, 388), (131, 384), (134, 432), (130, 480) }, (26, 27, 30));      // lower side, plastic at the wheel arch
        Fill(new (double, double)[] { (66.0, 190), (69, 188), (86, 262), (92, 330), (90, 372), (87, 372), (89, 330), (83, 262) }, (52, 58, 66), a: 0.8);      // gap of the rear door
        Fill(Round(56, 300, 20, 9), (96, 102, 112)); Fill(Round(55, 297, 21, 5), (240, 244, 248), (150, 158, 168));      // door handle
        var rgb = new byte[W * H * 3];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) for (int c = 0; c < 3; c++) { double s = 0; for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) s += px[((y * N + j) * SW + x * N + i) * 3 + c]; rgb[(y * W + x) * 3 + c] = (byte)Math.Clamp(s / (N * N), 0, 255); }
        px = null; return rgb;
    }
}
