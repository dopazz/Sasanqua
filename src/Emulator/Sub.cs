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
        [0x5380] = "00 90 00 92",      // CameraConnectInfo: 9 = a plain rear camera, drawn over by the unit itself; 92 = LaneWatch (not with "nolanewatch")
        [0x5383] = "00 00",      // CameraMVCStatusInfo: no camera with several views
    };
    public static readonly List<(double ms, int x, int y, int hold)> Touches = new(); bool planned;
    // Touch report, as the car's log has it: command 1100, EB, width, height, number of fingers, gesture and 8 bytes for it, then per finger x, y (counted from the bottom), id, state (1 down, 2 moving, 3 up).
    // A finger that keeps still sends nothing more. Lifted near where it went down: gesture 10 (tap) with the place it ended, the finger still at the start. Held for 0.5 s: gesture 20, and 21 when it is lifted.
    // Then "no finger", one byte. The car also has 11 (second tap soon after the first) and 40 (flick, with speeds); those are not made here, a slide is reported by its places as before.
    int downX, downY, lastX, lastY; double downAt; bool held, slid;
    byte[] Finger(double now, int x, int y, int state) {
        if (state == 0) return new byte[] { 0x11, 0x00, 0x28, 0x00 }; int gesture = 0, ex = 0, ey = 0;
        if (state == 1) { downX = x; downY = y; downAt = now; held = slid = false; } else {
            slid |= Math.Abs(x - downX) > 12 || Math.Abs(y - downY) > 12;
            if (state == 2) { if (!slid && !held && now - downAt >= 510) { held = true; gesture = 0x20; } else if (!slid || x == lastX && y == lastY) return null; }
            else if (!slid) { gesture = held ? 0x21 : 0x10; if (!held) { ex = x; ey = 480 - y; } x = downX; y = downY; }
        }
        lastX = x; lastY = y; int v = 480 - y; return new byte[] { 0x11, 0x00, 0x28, 0xeb, 0x03, 0x20, 0x01, 0xe0, 1, (byte)gesture, (byte)(ex >> 8), (byte)ex, (byte)(ey >> 8), (byte)ey, 0, 0, 0, 0, (byte)(x >> 8), (byte)x, (byte)(v >> 8), (byte)v, 1, (byte)state };
    }
    public static readonly List<(double ms, byte[] m)> Raw = new();
    public void Message(Kernel k, params byte[] m) { if (RealKey(k, m)) return; Key(k, m); q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; }
    public void Touch(Kernel k, int x, int y, int state) { if (Finger(k.Now, x, y, state) is not byte[] m) return; q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; }      // state 0: no finger left
    public Action<byte[]> OnBeep;      // 1302: the second processor makes the beep
    void Plan(Kernel k) {
        planned = true; foreach (var r in Raw) Send(k, r.m, r.ms - k.Now); foreach (var t in Touches) {
            void At(double ms, int state) => Later(ms, () => Touch(k, t.x, t.y, state)); At(t.ms, 1); int h; for (h = 30; h < t.hold; h += 30) At(t.ms + h, 2); At(t.ms + h, 3); At(t.ms + h + 30, 0);
        }
    }
    // The routing byte is 28 in everything that comes from the second processor (seen in the car's log), 44 in what goes to it.
    void Send(Kernel k, byte[] m, double ms) => Later(k.Now + ms, () => { if (m.Length > 2 && m[2] == 0x44) m[2] = 0x28; if (RealKey(k, m)) return; Key(k, m); q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; });
    public override void Write(Kernel k, uint buf, uint n, uint pr) {
        var b = k.Read(buf, n); if (pr != 0) k.Cpu.W32(pr, n); k.Ret(1); if (!planned) Plan(k); if (n < 3) return; if (real != null) { ToReal(k, b); return; } int cmd = b[0] << 8 | b[1]; string key = b[0] == 0xff && n > 11 ? $"{cmd:x4}{Convert.ToHexString(b.AsSpan(3, 2))}{Convert.ToHexString(b.AsSpan(10))}" : $"{cmd:x4}";
        if (told.Add(key)) k.Log($"{Name} first write {n}: {Hex(k, buf, n)}");
        if (cmd == 0x1302) OnBeep?.Invoke(b); if (b[0] == 0xff && n >= 14) Answer(k, b[3], b[10] << 8 | b[11], b[14..]);
        if (cmd == 0x1300) { var m = (byte[])b.Clone(); m[1] = 1; Send(k, m, 5); }      // sound routing: 1301 with the same data says it is done; without it no voice is played
        if (cmd == 0x5380) Send(k, Gear(), 5); if (cmd == 0x5381) Send(k, CameraState(), 5); if (cmd == 0x53c1) SetCamera(k, b); if (cmd == 0x530b) LaneLines(b); if (cmd == 0x5186) AskCar(k, b); if (cmd == 0x6121) CheckNetwork(k, b);
        if (cmd == 0x3101) Show(k, b); if (cmd == 0x3180) Send(k, Shown(), 5);
        if ((k.Opts.FirstOrDefault(x => x.StartsWith($"answer={cmd:x4}:", StringComparison.OrdinalIgnoreCase))?[12..] ?? answers.GetValueOrDefault(cmd)) is string a) { var d = Convert.FromHexString(a.Replace(" ", "")); var m = new byte[3 + d.Length]; m[0] = b[0]; m[1] = (byte)(b[1] & 0x7f); m[2] = 0x44; d.CopyTo(m, 3); if (cmd == 0x5380 && k.Opts.Contains("nolanewatch")) m[6] = 0; Send(k, m, 5); }
    }
    // Display state. The unit asks for changes with 3101, where a field of all ones means "leave it"; 3100 reports the state. Fields: 4 4 bits, 2 2 4 bits, 2 2 2 2 bits, then 5 bytes.
    readonly byte[] shown = new byte[8]; static readonly byte[][] fields = { new byte[] { 0xf0, 0x0f }, new byte[] { 0xc0, 0x30, 0x0f }, new byte[] { 0xc0, 0x30, 0x0c, 0x03 } };
    byte[] Shown() { var m = new byte[11]; m[0] = 0x31; m[2] = 0x44; shown.CopyTo(m, 3); return m; }

    // ---- rear camera: gear, camera and steering wheel ----
    // The unit is told the gear (1200), switches the camera on (53C1) and asks for its picture behind its own graphics (3101, second byte, low half: 6).
    // It draws the guide lines itself. For the bent ones it asks for the steering angle when the camera comes on; after that the car reports every change.
    static readonly byte[] SteeringId = { 0x12, 0xf9, 0x71, 0x50 };
    readonly byte[] camera = { 0x00, 0x01, 0x11, 0x01, 0x00 };      // CameraPowerViewModeInfo, in half bytes: power, view, ?, guide lines, ?, LaneWatch
    byte[] CameraState() { var m = new byte[8]; m[0] = 0x53; m[1] = 0x01; m[2] = 0x44; camera.CopyTo(m, 3); return m; }
    void SetCamera(Kernel k, byte[] b) { for (int i = 1; i < 4 && 3 + i < b.Length; i++) foreach (byte f in new byte[] { 0xf0, 0x0f }) if ((b[3 + i] & f) != f) camera[i] = (byte)(camera[i] & ~f | b[3 + i] & f); Send(k, CameraState(), 5); }
    byte[] Gear() => new byte[] { 0x12, 0x00, 0x44, (byte)(Reverse ? 1 : 2) };      // ShiftInfo: 1 and 4 mean reverse; 0, 2 and 3 do not
    int steering; bool steerDue;
    public int Steering => steering;      // tenths of a degree, up to 7560 either way
    public void Steer(Kernel k, int tenths) { if (tenths == steering) return; steering = tenths; if (steerDue || (camera[1] & 0xf0) != 0x10) return; steerDue = true; Later(k.Now + 50, () => { steerDue = false; if ((camera[1] & 0xf0) == 0x10) { q.Enqueue(SteeringAngle()); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; } }); }      // at most 20 reports a second, always the newest
    // Factory self-check of B-CAN: 6121 01 = start, 00 = stop. Answer 6123: 0, how many results, the results. Only the seventh counts, as far as read in the code (Diag.exe): 3 = good, 0 = still busy, else bad.
    // Made up, as there is no such network here; what the other results stand for is not known. Option "nobcan" leaves it out.
    void CheckNetwork(Kernel k, byte[] b) { if (b.Length > 3 && b[3] == 1 && !k.Opts.Contains("nobcan")) Send(k, new byte[] { 0x61, 0x23, 0x44, 0, 7, 0, 0, 0, 0, 0, 0, 3 }, 500); }
    // BCANReceiveDataInfo: second byte 32 (31 for steering and 12F85050) = received, 02 = nobody answered; fifth byte = length of the content, then which message of the car network and its content (steering: E0 = valid, angle)
    static byte[] FromCar(byte[] id, params byte[] content) { var m = new byte[12 + content.Length]; m[0] = 0x51; m[1] = 0x06; m[2] = 0x28; m[4] = (byte)(id.AsSpan().SequenceEqual(SteeringId) || id[2] == 0x50 && id[1] == 0xf8 ? 0x31 : 0x32); m[7] = (byte)content.Length; id.CopyTo(m, 8); content.CopyTo(m, 12); return m; }
    static byte[] NobodyThere(ReadOnlySpan<byte> id) { var m = new byte[12]; m[0] = 0x51; m[1] = 0x06; m[2] = 0x28; m[4] = 0x02; id.CopyTo(m.AsSpan(8)); return m; }
    // What a 2015 CR-V sent by itself on B-CAN, standing with the ignition on, and how often (ms; 0: only when asked). Contents as in the car's log; what they mean was not worked out. Left out: steering (every 300 ms there),
    // and three messages that may tell something about that one car. Option "nobcan": the network is silent.
    static readonly (string id, string content, int every)[] carSays = {
        ("12F96050", "00000000400700", 1000), ("12F85050", "0000000000", 1000), ("12F96150", "57FE07FEFEFE00", 5000), ("12F96750", "F3FFFF000000", 5000), ("12F96B50", "7FF7FEFFDFF80000", 5000), ("12F96250", "87FE007F3F7F3F", 30000),
        ("12F81010", "2000800000", 0), ("0AF87010", "0024", 0), ("12F97350", "0000", 0), ("12F85150", "0000020060", 0), ("12F95F50", "83FFFE0000000000", 0) };
    void CarNetwork(Kernel k) {
        if (k.Opts.Contains("nobcan")) return; double at = k.Now + 500;
        foreach (var s in carSays) { if (s.every == 0) continue; void Say() { if (Power.Ignition) { q.Enqueue(FromCar(Convert.FromHexString(s.id), Convert.FromHexString(s.content))); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true; } Later(k.Now + s.every, Say); } Later(at += 20, Say); }
    }
    byte[] SteeringAngle() { int v = Math.Clamp(Steering, -7560, 7560); return FromCar(SteeringId, 0xe0, (byte)(v >> 8), (byte)v); }
    // Climate control status (ACINFO). The factory self-check asks for it and passes when the top bit of the sixth byte is set (UIDiag_HWConnectionHONDA_GLB, Diag.exe ee4d4).
    // A made-up answer, only for the self-check (option "factory", unless "noac"): in the 2015 CR-V nobody answers this one.
    static readonly byte[] ClimateId = { 0x0e, 0xf9, 0x52, 0x51 };
    void AskCar(Kernel k, byte[] b) {      // 5186 <message of the car network>: "send me that one"
        if (b.Length < 7) return; var id = b.AsSpan(3, 4);
        if (id.SequenceEqual(SteeringId)) Send(k, SteeringAngle(), 5); else if (id.SequenceEqual(ClimateId) && k.Opts.Contains("factory") && !k.Opts.Contains("noac")) Send(k, FromCar(ClimateId, 0, 0, 0, 0, 0, 0x80), 5);
        else if (!k.Opts.Contains("nobcan")) { string name = Convert.ToHexString(id); string says = CarSays(name); Send(k, says != null ? FromCar(id.ToArray(), Convert.FromHexString(says)) : NobodyThere(id), 35); }
    }
    // ---- LaneWatch: the camera under the right mirror ----
    // Read in the code of HMIManager.exe and tried here; the car's log has no LaneWatch in it. Two ways lead to its page: the button at the end of the turn signal lever (5304, each press opens or closes it),
    // and the right turn signal, if "Show with Turn Signal" is on. The unit takes the signal from the car network: the two top bits of the last byte of 0AF87010 and of 12F81010, 80 left, 40 right; one message is enough.
    // It then asks for picture source 7. The lines over the picture are the camera's own: 530B, third byte 1 = on, 0 = off.
    static readonly string[] SignalIds = { "0AF87010", "12F81010" };
    public int Signal { get; private set; }      // -1 left, 0 off, 1 right
    string CarSays(string id) { string s = carSays.FirstOrDefault(x => x.id == id).content; if (s == null || Signal == 0 || !SignalIds.Contains(id)) return s; var b = Convert.FromHexString(s); b[^1] |= (byte)(Signal > 0 ? 0x40 : 0x80); return Convert.ToHexString(b); }
    public void SetSignal(Kernel k, int side) {
        if (side == Signal) return; Signal = side; k.Log("== turn signal " + (side < 0 ? "left" : side > 0 ? "right" : "off")); if (k.Opts.Contains("nobcan")) return;
        foreach (string id in SignalIds) q.Enqueue(FromCar(Convert.FromHexString(id), Convert.FromHexString(CarSays(id)))); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true;
    }
    public void LaneWatchButton(Kernel k) { if (k.Opts.Contains("nolanewatch")) return; k.Log("== LaneWatch button"); Send(k, new byte[] { 0x53, 0x04, 0x28, 0x01 }, 0); }
    void LaneLines(byte[] b) { if (b.Length > 5) Display.LaneLines = b[5] != 0; }

    public bool Reverse { get; private set; }
    public void SetReverse(Kernel k, bool on) { if (on == Reverse) return; Reverse = on; k.Log("== gear " + (on ? "reverse" : "park")); if (real != null) { real.Reverse = on; return; } Send(k, Gear(), 5); }
    void Show(Kernel k, byte[] b) {
        for (int i = 0; i < 3 && 3 + i < b.Length; i++) foreach (byte f in fields[i]) if ((b[3 + i] & f) != f) shown[i] = (byte)(shown[i] & ~f | b[3 + i] & f);
        Display.Camera = shown[1] & 15; Send(k, Shown(), 5);
    }
    public override void Read(Kernel k, uint buf, uint n, uint pr) {
        uint c = 0; if (q.Count > 0) { var m = q.Dequeue(); c = (uint)Math.Min(n, m.Length); k.Write(buf, m.AsSpan(0, (int)c)); if (told.Add("r" + Convert.ToHexString(m))) k.Log($"{Name} answer {Convert.ToHexString(m)}"); }
        if (pr != 0) k.Cpu.W32(pr, c); k.Ret(1);
    }
}
