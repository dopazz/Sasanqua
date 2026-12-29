// A drawn picture for the backup camera, because the emulated car has none: a driveway with a garage behind the car. The guide lines over it are drawn by the unit itself.
// It is seen through the same camera (Guide.cs) for which the lines were calculated, so both agree about the ground.
using System;
static class Backup {
    public static byte[] Picture;
    public static byte[] Draw() {
        const int W = 800, H = 480; var px = new byte[W * H * 3]; const double Wall = 8, Drive = 1.75;      // metres: garage behind the bumper, half the width of the driveway
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) {
            int o = (y * W + x) * 3, grain = (x * 31 + y * 57 ^ x * y) & 7; void Put(int r, int g, int b) { px[o] = (byte)r; px[o + 1] = (byte)g; px[o + 2] = (byte)b; }
            var (dx, dy, dz) = Guide.Ray(x, y); double ground = dy > 1e-6 ? Guide.Height / dy : 1e9, wall = dz > 1e-6 ? Wall / dz : 1e9;
            if (wall < ground && Math.Abs(dx * wall) < 3) {      // garage front, 6 m wide
                double s = dx * wall, up = Guide.Height - dy * wall; if (up > 2.7) { Put(104, 62, 52); continue; } if (Math.Abs(s) > 2.45 || up > 2.2) { Put(196, 184, 164); continue; }
                int l = up % 0.55 < 0.04 || (s + 2.45) % 1.225 < 0.04 ? 170 : 226; Put(l, l, l); continue;
            }
            if (ground > 60) { int s = y / 2; if (dy / dz > -0.12 - (x * 7 % 23) * 0.001) Put(58, 92 + x % 7, 52); else Put(150 + s, 185 + s, 228); continue; }
            double side = dx * ground, back = dz * ground;
            if (Math.Abs(side) < Drive) { bool gap = (back + 0.4) % 1.5 < 0.05; int v = (gap ? 95 : 150) + grain; Put(v, v, v - 4); } else Put(66 + grain, 118 + grain * 2, 58 + grain);
        }
        return px;
    }
}
