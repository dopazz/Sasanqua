// Guessed answers of the second processor (device SUB2:), used when its own program is not available (SubReal.cs), and the touch messages. Messages are command (2 bytes), a routing byte, data.
// A request has bit 0x80 set in the second command byte; the answer carries the same command without that bit.
// The values are chosen to look like a car with the ignition on and an unlocked radio; most were worked out from the programs that read them.
using System;
using System.Collections.Generic;
using System.Linq;
unsafe partial class Sub : Device {
    readonly Queue<byte[]> q = new(); readonly HashSet<string> told = new();
    static readonly Dictionary<int, string> answers = new() {
        [0x718b] = "00 00 00 00 00 00 00 00",      // BootAntiTheftStatusInfo: 00 = not locked (10, 11, f0, f1 = locked, waiting for a code)
        [0x31a9] = "00 00 00 00 00 00 00",      // LoaderVideoChangeInfo: no picture from another source while starting
        [0x31a7] = "00",      // DisplayGuardDetectionInfo: 0 = finished; the display service's start-up waits for it
        [0x5380] = "00 90 00 00",      // CameraConnectInfo: 9 = a plain rear camera, drawn over by the unit itself
        [0x5383] = "00 00",      // CameraMVCStatusInfo: no camera with several views
    };
    public static readonly List<(double ms, int x, int y, int hold)> Touches = new(); bool planned;
    // Touch report: command 1100, EB, width, height, number of fingers, gesture, 8 gesture bytes, then per finger x, y (counted from the bottom), id, state (1 down, 2 moving, 3 up).
    static byte[] Finger(int x, int y, int state) { int v = 480 - y; var b = new List<byte> { 0x11, 0x00, 0x44, 0xeb, 0x03, 0x20, 0x01, 0xe0, (byte)(state == 0 ? 0 : 1), 0, 0, 0, 0, 0, 0, 0, 0, 0 }; if (state != 0) b.AddRange(new[] { (byte)(x >> 8), (byte)x, (byte)(v >> 8), (byte)v, (byte)1, (byte)state }); return b.ToArray(); }
    public static readonly List<(double ms, byte[] m)> Raw = new();
    public void Message(Kernel k, params byte[] m) { if (RealKey(k, m)) return; Key(k, m); q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; }
    public void Touch(Kernel k, int x, int y, int state) { q.Enqueue(Finger(x, y, state)); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; }      // state 0: no finger left
    public Action<byte[]> OnBeep;      // 1302: the second processor makes the beep
    void Plan(Kernel k) {
        planned = true; foreach (var r in Raw) Send(k, r.m, r.ms - k.Now); foreach (var t in Touches) {
            double d = t.ms - k.Now; Send(k, Finger(t.x, t.y, 1), d); int h; for (h = 30; h < t.hold; h += 30) Send(k, Finger(t.x, t.y, 2), d + h); Send(k, Finger(t.x, t.y, 3), d + h); Send(k, Finger(t.x, t.y, 0), d + h + 30);
        }
    }
    void Send(Kernel k, byte[] m, double ms) => Later(k.Now + ms, () => { if (RealKey(k, m)) return; Key(k, m); q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; });
    public override void Write(Kernel k, uint buf, uint n, uint pr) {
        var b = k.Read(buf, n); if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); if (!planned) Plan(k); if (n < 3) return; if (real != null) { ToReal(k, b); return; } int cmd = b[0] << 8 | b[1]; string key = b[0] == 0xff && n > 11 ? $"{cmd:x4}{Convert.ToHexString(b.AsSpan(3, 2))}{Convert.ToHexString(b.AsSpan(10))}" : $"{cmd:x4}";
        if (told.Add(key)) k.Log($"{Name} first write {n}: {Hex(k, buf, n)}");
        if (cmd == 0x1302) OnBeep?.Invoke(b); if (b[0] == 0xff && n >= 14) Answer(k, b[3], b[10] << 8 | b[11], b[14..]);
        if (cmd == 0x1300) { var m = (byte[])b.Clone(); m[1] = 1; Send(k, m, 5); }      // sound routing: 1301 with the same data says it is done; without it no voice is played
        if (cmd == 0x5380) Send(k, Gear(), 5); if (cmd == 0x5381) Send(k, CameraState(), 5); if (cmd == 0x53c1) SetCamera(k, b); if (cmd == 0x5186) AskCar(k, b); if (cmd == 0x6121) CheckNetwork(k, b);
        if (cmd == 0x3101) Show(k, b); if (cmd == 0x3180) Send(k, Shown(), 5);
        if ((k.Opts.FirstOrDefault(x => x.StartsWith($"answer={cmd:x4}:", StringComparison.OrdinalIgnoreCase))?[12..] ?? answers.GetValueOrDefault(cmd)) is string a) { var d = Convert.FromHexString(a.Replace(" ", "")); var m = new byte[3 + d.Length]; m[0] = b[0]; m[1] = (byte)(b[1] & 0x7f); m[2] = 0x44; d.CopyTo(m, 3); Send(k, m, 5); }
    }
    // Display state. The unit asks for changes with 3101, where a field of all ones means "leave it"; 3100 reports the state. Fields: 4 4 bits, 2 2 4 bits, 2 2 2 2 bits, then 5 bytes.
    readonly byte[] shown = new byte[8]; static readonly byte[][] fields = { new byte[] { 0xf0, 0x0f }, new byte[] { 0xc0, 0x30, 0x0f }, new byte[] { 0xc0, 0x30, 0x0c, 0x03 } };
    byte[] Shown() { var m = new byte[11]; m[0] = 0x31; m[2] = 0x44; shown.CopyTo(m, 3); return m; }

    // ---- rear camera: gear, camera and steering wheel ----
    // The unit is told the gear (1200), switches the camera on (53C1) and asks for its picture behind its own graphics (3101, second byte, low half: 6).
    // It draws the guide lines itself. For the bent ones it asks for the steering angle when the camera comes on; after that the car reports every change.
    static readonly byte[] SteeringId = { 0x12, 0xf9, 0x71, 0x50 };
    readonly byte[] camera = { 0x00, 0x01, 0x11, 0x00, 0x00 };      // CameraPowerViewModeInfo, in half bytes: power, view, ?, guide lines, ?, ?
    byte[] CameraState() { var m = new byte[8]; m[0] = 0x53; m[1] = 0x01; m[2] = 0x44; camera.CopyTo(m, 3); return m; }
    void SetCamera(Kernel k, byte[] b) { for (int i = 1; i < 4 && 3 + i < b.Length; i++) foreach (byte f in new byte[] { 0xf0, 0x0f }) if ((b[3 + i] & f) != f) camera[i] = (byte)(camera[i] & ~f | b[3 + i] & f); Send(k, CameraState(), 5); }
    byte[] Gear() => new byte[] { 0x12, 0x00, 0x44, (byte)(Reverse ? 1 : 2) };      // ShiftInfo: 1 and 4 mean reverse; 0, 2 and 3 do not
    int steering; bool steerDue;
    public int Steering => steering;      // tenths of a degree, up to 7560 either way
    public void Steer(Kernel k, int tenths) { if (tenths == steering) return; steering = tenths; if (steerDue || (camera[1] & 0xf0) != 0x10) return; steerDue = true; Later(k.Now + 50, () => { steerDue = false; if ((camera[1] & 0xf0) == 0x10) { q.Enqueue(SteeringAngle()); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; } }); }      // at most 20 reports a second, always the newest
    // Factory self-check of B-CAN: 6121 01 = start, 00 = stop. Answer 6123: 0, how many results, the results. Only the seventh counts, as far as read in the code (Diag.exe): 3 = good, 0 = still busy, else bad.
    // Made up, as there is no such network here; what the other results stand for is not known. Option "nobcan" leaves it out.
    void CheckNetwork(Kernel k, byte[] b) { if (b.Length > 3 && b[3] == 1 && !k.Opts.Contains("nobcan")) Send(k, new byte[] { 0x61, 0x23, 0x44, 0, 7, 0, 0, 0, 0, 0, 0, 3 }, 500); }
    // BCANReceiveDataInfo: high half of the second byte 3 = received, sixth to ninth byte = which message of the car network, then its content (steering: E0 = valid, angle)
    static byte[] FromCar(byte[] id, params byte[] content) { var m = new byte[20]; m[0] = 0x51; m[1] = 0x06; m[2] = 0x44; m[4] = 0x30; id.CopyTo(m, 8); content.CopyTo(m, 12); return m; }
    byte[] SteeringAngle() { int v = Math.Clamp(Steering, -7560, 7560); return FromCar(SteeringId, 0xe0, (byte)(v >> 8), (byte)v); }
    // Climate control status (ACINFO). The factory self-check asks for it and passes when the top bit of the sixth byte is set (UIDiag_HWConnectionHONDA_GLB, Diag.exe ee4d4).
    // A made-up answer: there is no climate control here, and what the other bits should be is not known, so they stay 0. Option "noac" leaves it out.
    static readonly byte[] ClimateId = { 0x0e, 0xf9, 0x52, 0x51 };
    void AskCar(Kernel k, byte[] b) {      // 5186 <message of the car network>: "send me that one"
        if (b.Length < 7) return; var id = b.AsSpan(3, 4);
        if (id.SequenceEqual(SteeringId)) Send(k, SteeringAngle(), 5); else if (id.SequenceEqual(ClimateId) && !k.Opts.Contains("noac")) Send(k, FromCar(ClimateId, 0, 0, 0, 0, 0, 0x80), 5);
    }
    public bool Reverse { get; private set; }
    public void SetReverse(Kernel k, bool on) { if (on == Reverse) return; Reverse = on; k.Log("== gear " + (on ? "reverse" : "park")); if (real != null) { real.Reverse = on; return; } Send(k, Gear(), 5); }
    void Show(Kernel k, byte[] b) {
        for (int i = 0; i < 3 && 3 + i < b.Length; i++) foreach (byte f in fields[i]) if ((b[3 + i] & f) != f) shown[i] = (byte)(shown[i] & ~f | b[3 + i] & f);
        Display.Camera = (shown[1] & 15) == 6; Send(k, Shown(), 5);
    }
    public override void Read(Kernel k, uint buf, uint n, uint pr) {
        uint c = 0; if (q.Count > 0) { var m = q.Dequeue(); c = (uint)Math.Min(n, m.Length); k.Write(buf, m.AsSpan(0, (int)c)); if (told.Add("r" + Convert.ToHexString(m))) k.Log($"{Name} answer {Convert.ToHexString(m)}"); }
        if (pr != 0) k.Cpu.W32(pr, c); k.Ret(1);
    }
}
