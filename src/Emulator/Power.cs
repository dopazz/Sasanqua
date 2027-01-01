// Stand-in for SYS.dll (SYS1:), which watches the ignition and battery lines, tells the programs, and switches the unit off or restarts it.
using System;
unsafe class Sys : Device {
    bool booted; public override void Opened(Kernel k) { if (!booted) Sram.Boot(); booted = true; }      // not earlier: the saved unit is read after the drivers are made
    bool on = true; int turn;
    public bool Ignition => on;
    public enum End { None, Off, Restart } public End Ended;
    public void SetIgnition(Kernel k, bool now) {
        if (now == on) return; on = now; Second.SetIgnition(on); int mine = ++turn; k.Log("== ignition " + (on ? "on" : "off")); double since = k.Now;
        void Signal() { if (mine != turn || Ended != End.None) return; k.NamedEvent("SYS_POWER_EVENT", true).Set = true; if (!on) Later(k.Now + 100, Signal); }      // while the ignition is off the driver keeps calling
        Later(k.Now + 20, Signal);
    }
    void Finish(Kernel k, End how, string why) { if (Ended != End.None) return; Ended = how; k.Log("== " + why); k.Quit = true; }
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        switch (code) {
            case 0xf6000010 when ol >= 8: Note(k, code, ib, il, ob, ol); k.Fill(ob, 0, ol); k.Cpu.W32(ob, 1); k.Cpu.W32(ob + 4, on ? 1u : 0); if (pr != 0) k.Cpu.W32(pr, ol); k.Ret(1); return;      // battery, ignition: 1 = present
            case 0xf6000080: case 0xf6000081: {
                bool read = code == 0xf6000081; uint req = read ? ob : ib; Note(k, code, req, read ? ol : il, ob, ol); var m = Sram.Block(k, req, read ? ol : il, out uint data);
                if (m.IsEmpty) { k.Log($"SYS1: block request refused: {Hex(k, req, read ? ol : il)}"); k.Ret(0); return; }
                if (read) k.Write(data, m); else k.Read(data, (uint)m.Length).CopyTo(m);
                if (pr != 0) k.Cpu.W32(pr, read ? 12u : 0); k.Ret(1); return;
            }
            case 0xf6000091 when ob != 0 && ol >= 1: Note(k, code, ib, il, ob, ol); k.Cpu.W8(ob, (byte)(k.Taking ? 1 : 0)); if (pr != 0) k.Cpu.W32(pr, 1); k.Ret(1); return;      // ssbmode.exe: take an image?
            case 0xf6000023: Finish(k, End.Off, "the unit switched itself off"); break;
            case 0xf6000021: case 0xf6000024: Finish(k, End.Restart, "the unit restarts itself"); break;
        }
        base.Ioctl(k, dev, code, ib, il, ob, ol, pr);
    }
}
