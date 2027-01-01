// The start from a saved memory image. The real unit never starts Windows CE from nothing: the update file holds an image of its memory (section SSI), taken once by the maker, and every power-on
// goes on from it. The image itself belongs to the real kernel, which does not run here, so the same way is gone each time: first ssbmode.exe is told to take an image, starts NEventWatcher.exe and
// Startup.exe, waits 20 s and asks for suspend; that is the moment of the image. Then the power comes on. The first part has no devices, no waiting in the window and lies before the screen time 0.
// The unit's own clock runs on over the gap, as in the real image: 1546 ms at the start of ssbmode.exe, 21658 ms at power-on. The option "coldboot" leaves all this out.
unsafe partial class Kernel {
    const double PowerOn = 5000, Resumed = 21658, Before = Resumed - 1546, Drivers = 140;      // Drivers: until resume_load.dll has loaded the USB drivers, as in the log of a real unit
    public bool Taking; double ahead;      // Taking: before the image; ahead: what the unit's clock shows more than Now
    public double Uptime => Now + ahead;
    void BeginImage() { if (Opts.Contains("coldboot") || Procs.Count == 0 || !Procs[0].Exe.Equals("ssbmode.exe", System.StringComparison.OrdinalIgnoreCase)) return; Taking = true; ahead = Resumed - PowerOn; IdleMs -= Before; }
    void AddSnapshot() {
        var c = Cpu;
        Hook("GetSystemPowerState", () => { if (c.R[4] != 0 && c.R[5] >= 3) PutW(c.R[4], "on"); if (c.R[6] != 0) c.W32(c.R[6], 0x10000); Ret(0); });
        Hook("SetSystemPowerState", () => { Log($"SetSystemPowerState {c.R[5]:x}"); if (Taking && c.R[5] == 0x200000) PowerUp(); Ret(0); });
    }
    void PowerUp() {
        Taking = false; if (Now < PowerOn) IdleMs += PowerOn - Now; Log("== power on: the unit goes on from its memory image");
        Device.Later(Now + Drivers, () => { NamedEvent("EVT_WAIT_SNAP", true).Set = true; Log("resume_load: delayed drivers loaded, EVT_WAIT_SNAP set"); });
    }
}
