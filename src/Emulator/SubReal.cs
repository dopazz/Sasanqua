// The second processor for real: its own program (SubCpu.cs) behind SUB2:, in step with the unit's clock. Used unless
// the option "standin" is given; the answers of Sub.cs and Rn.cs then stay unused.
using System;
using System.Collections.Generic;
using System.IO;
unsafe partial class Sub {
    SubCpu real; StreamWriter subLog; public bool IsReal => real != null;
    public void Start(Kernel k) => Later(0, () => Begin(k));      // at the first moment, when the options are known
    void Begin(Kernel k) {
        CarNetwork(k);
        if (k.Opts.Contains("standin")) return;
        real = new SubCpu(k.Fw.SecondProcessor(), Store.Part("sub_settings", 0xff)) { Ignition = Power.Ignition, Reverse = Reverse, Antenna = !k.Opts.Contains("noantenna") };
        real.Link.Message = m => FromReal(k, m); real.Link.Problem = p => k.Log("SUB2: line: " + p);
        if (k.Opts.Contains("sublog")) { subLog = new StreamWriter(Path.Combine(k.Out, "sub.log")); real.Log = l => subLog.WriteLine($"{real.Now:f0} {l}"); }
        if (real.Wake(Store.Part("sub_memory", 0), Store.Part("sub_state", 0))) k.Log("SUB2: the second processor wakes up with what it knew");
        real.Run(950); real.Link.Send(new byte[] { 0x71, 0x00, 0x44, 0x00, 0x00 });      // boot status "normal": the car's unit sends it before Windows CE is up
        void Go() { real.Run(k.Now); if (real.Cpu.Fault != null) { k.Log("SUB2: the second processor's program stopped: " + real.Cpu.Fault); return; } Later(k.Now + 2, Go); }
        Later(0, Go);
    }
    // A button: the unit's own ones go through the second processor's inputs. False: it has no input for this code, so the message is made up as before.
    bool RealKey(Kernel k, byte[] m) {
        if (real == null || m.Length != 4 || m[0] != 0x11 || m[1] != 0) return false;
        if (m[3] is 0x00 or 0x05 or 0x0b or 0x13 or 0x23 or 0x37 or 0x5b) { real.LetGo(); return true; }
        if (m[3] == 0xf1) { real.PressServiceKeys(); return true; }
        return real.Press(m[3] == 0x36 ? 0x37 : m[3]);
    }
    // One of the service codes F1-F4, as the program reports it once its buttons were held long enough; 0 = let go. The buttons themselves are not touched.
    public void ServiceCode(Kernel k, byte code) {
        k.Log($"SUB2: service code {code:X2} sent by hand"); q.Enqueue(code == 0 ? new byte[] { 0x11, 0x00, 0x28, 0x00 } : new byte[] { 0x11, 0x00, 0x28, code, 0, 0, 0, 0xa0 }); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true;
    }
    public void SetIgnition(bool on) { if (real != null) real.Ignition = on; }
    public void Settle() { if (real == null) return; real.Ignition = false; real.LetGo(); real.Run(real.Now + 6000); if (real.Cpu.Fault == null) real.Save(Store.Part("sub_memory", 0), Store.Part("sub_state", 0)); subLog?.Dispose(); subLog = null; real.Log = null; }      // it outlives the main processor by about 5 s, then sleeps
    void ToReal(Kernel k, byte[] b) {
        string key = b[0] == 0xff && b.Length > 11 ? $"w{Convert.ToHexString(b[..5])}{Convert.ToHexString(b[10..12])}" : $"w{b[0]:x2}{b[1]:x2}";
        if (told.Add(key)) k.Log($"{Name} first write {b.Length}: {Convert.ToHexString(b)}");
        if (b[0] == 0x13 && b[1] == 0x02) OnBeep?.Invoke(b);
        if (b[0] == 0x53 && b[1] == 0x0b) LaneLines(b);
        if (b[0] == 0x51 && b[1] == 0x86) AskCar(k, b); if (b[0] == 0x61 && b[1] == 0x21) CheckNetwork(k, b);      // the car network is not there: steering angle and climate control still come from the stand-in
        subLog?.WriteLine($"{real.Now:f0} IN {Convert.ToHexString(b)}"); real.Link.Send(b);
    }
    void FromReal(Kernel k, byte[] m) {
        if (m[0] == 0x31 && m[1] == 0x00 && m.Length > 4) Display.Camera = m[4] & 15;
        // The 2015 CR-V EX-L also has LaneWatch, a camera in the right mirror: 92 in the fourth byte of the camera list. Where the program gets it from was not found, so its answers are changed here. Option "nolanewatch" leaves them.
        if (m[0] == 0x53 && !k.Opts.Contains("nolanewatch")) { if (m[1] == 0x00 && m.Length >= 7 && m[4] >> 4 == 9 && m[6] == 0) m[6] = 0x92; if (m[1] == 0x01 && m.Length >= 8) m[6] |= 1; if (m[1] == 0x03 && m.Length >= 5) m[4] = 0; }
        if (m[0] == 0x53 && m[1] == 0x01 && m.Length >= 8) m.AsSpan(3, 5).CopyTo(camera);
        if (m[0] == 0xff && m.Length > 16 && m[10] == 0x04 && m[11] == 0x16 && m[14] <= 1) { volume = m[16]; k.Log($"SUB2: volume {volume}: {Convert.ToHexString(m)}"); }
        // List of what is connected (part 16, code 0016). The factory self-check's "Center display" goes by one flag in it (Diag.exe 7f550 -> f0df4). That display is not there, so the program
        // reports 0; the self-check gets a made-up 1. Only there: in normal use the unit might act on it. Option "nodisplay" leaves it as it is.
        if (m[0] == 0xff && m[1] == 0x83 && m.Length > 28 && m[9] == 0x00 && m[10] == 0x16 && k.Opts.Contains("factory") && !k.Opts.Contains("nodisplay")) m[24] = 1;
        q.Enqueue(m); k.NamedEvent("NSUBCPU_RCV_EVENT_NAME_2", false).Set = true;
    }
}
