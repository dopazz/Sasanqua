// A folder or drive of the PC seen by the unit as a USB memory stick. Read-only unless asked for: files are then opened for reading only, and everything that would change the stick is refused here.
// A plain folder can be plugged in so that the unit may write to it (never a whole drive). Only files and folders inside it can change; the disk below them (UsbDisk) always refuses writes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
unsafe class UsbDisk : Device {
    public string Port = "00&01";      // host controller & port, two digits each
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        Note(k, code, ib, il, ob, ol);
        if (code == Topology) { if (ob == 0 || ol < 2 * (Port.Length + 1)) { k.Fail(122); return; } k.PutW(ob, Port); if (pr != 0) k.Cpu.W32(pr, (uint)(2 * (Port.Length + 1))); k.Ret(1); return; }
        k.Fail(50);
    }
    public override void Read(Kernel k, uint buf, uint n, uint pr) => k.Fail(50);
    public override void Write(Kernel k, uint buf, uint n, uint pr) => k.Fail(19);
    public const uint Topology = 0x222f04;
}
// USB host controllers HCD1: to HCD3:. One root hub port each is enough; the stick sits on the first controller.
unsafe class Hcd : Device {
    public bool Stick; public string Port = "00&01"; const uint Status = 0x42ee0, Devices = 0x42ee4; const int Entry = 572;
    // Status, 100 bytes: +2 number of ports, +72 hub handle, +76 per port 1 = something connected. The devices call takes the hub handle and returns six records of 572 bytes:
    // +0 device descriptor, +18 configuration descriptor, +27 per interface 23 bytes (interface and two endpoint descriptors), +396 status of a hub, +496 port, +498 port address as text, +568 2 = could not be configured
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        if (code == Status && ol >= 100) { k.Fill(ob, 0, ol); k.Write(ob + 2, new byte[] { 1 }); k.Cpu.W32(ob + 72, 1); k.Cpu.W32(ob + 76, Stick ? 1u : 0); if (pr != 0) k.Cpu.W32(pr, 100); k.Ret(1); return; }
        if (code == Devices && ol >= Entry) {
            k.Fill(ob, 0, ol); if (Stick) {
                k.Write(ob, Convert.FromHexString("1201000200000040" + "34127856" + "0001" + "000000" + "01" + "0902200001010080FA" + "090400000208065000" + "07058102000200" + "07050202000200"));      // USB 2.0, class in the interface: 8, 6, 50 = memory stick
                k.Write(ob + 496, new byte[] { 1 }); k.PutW(ob + 498, Port);
            }
            if (pr != 0) k.Cpu.W32(pr, ol); k.Log($"{Name} device list, {(Stick ? "memory stick" : "empty")}"); k.Ret(1); return;
        }
        Note(k, code, ib, il, ob, ol); k.Fail(50);
    }
}
unsafe partial class Kernel {
    class NoteReq : KObj { public Guid Kind; public MsgQ Q; }
    static readonly Guid DiskKind = new("a4e7edda-e575-4252-9d6b-4195d48bb865"), StoreKind = new("c1115848-46fd-4976-bde9-d79448457004"), FolderKind = new("8c77ede8-47b9-45ae-8bc9-86e7b8d00edd");
    const string UsbName = "DSK3:", UsbFolder = "UH"; readonly List<NoteReq> noteReqs = new(); string usbRoot; bool usbWrite, diskThere, folderThere; Hcd hub;
    public string UsbRoot => usbRoot;
    public static bool MayWrite(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) != Path.TrimEndingDirectorySeparator(Path.GetPathRoot(Path.GetFullPath(root)));      // a folder, not a whole drive
    static bool OnUsb(string g) { g = Norm(g); return g.Equals(UsbFolder, StringComparison.OrdinalIgnoreCase) || g.StartsWith(UsbFolder + "\\", StringComparison.OrdinalIgnoreCase); }
    bool Locked(params string[] paths) { foreach (var g in paths) if (OnUsb(g) && (!usbWrite || usbRoot == null || Norm(g).Length == UsbFolder.Length)) { Log($"USB: change refused, {g}"); Fail(19); return true; } return false; }      // 19: write protected
    static void Notice(MsgQ q, Guid kind, string name, bool there) {
        var m = new byte[28 + 2 * (name.Length + 1)]; kind.TryWriteBytes(m); m[20] = (byte)(there ? 1 : 0); m[24] = (byte)(2 * (name.Length + 1)); Encoding.Unicode.GetBytes(name).CopyTo(m, 28); if (q.MaxLen == 0 || m.Length <= q.MaxLen) q.Q.Enqueue(m);
    }
    void Tell(Guid kind, string name, bool there) { foreach (var r in noteReqs) if (r.Kind == kind || r.Kind == Guid.Empty) Notice(r.Q, kind, name, there); }
    public void PlugUsb(string root, bool write = false) {
        if (usbRoot != null) UnplugUsb(); if (!Directory.Exists(root)) { Log("USB: no folder " + root); return; }
        usbRoot = Path.GetFullPath(root); Mount(UsbFolder, usbRoot); Device.Add(UsbName, new UsbDisk { Name = UsbName }); usbWrite = write && MayWrite(usbRoot); if (write && !usbWrite) Log("USB: a whole drive is only plugged in read-only"); notFound.RemoveWhere(OnUsb); Log($"USB: stick plugged in, {usbRoot} {(usbWrite ? "read/write" : "read-only")} as \\{UsbFolder}");
        hub.Stick = true; NamedEvent("UsbDeviceChange", false).Set = true; string mine = usbRoot; Device.Later(Now + 300, () => { if (usbRoot == mine) { diskThere = true; Tell(DiskKind, UsbName, true); Tell(StoreKind, UsbName, true); } });
        Device.Later(Now + 600, () => { if (usbRoot == mine && diskThere) { folderThere = true; Tell(FolderKind, UsbFolder, true); } });
    }
    public void UnplugUsb() {
        if (usbRoot == null) return; usbRoot = null; usbWrite = false; mounts.Remove(UsbFolder); Device.Add(UsbName, null); Log("USB: stick taken out"); hub.Stick = diskThere = folderThere = false; NamedEvent("UsbDeviceChange", false).Set = true; Tell(FolderKind, UsbFolder, false); Tell(StoreKind, UsbName, false); Tell(DiskKind, UsbName, false);
    }
    void AddUsb() {
        var c = Cpu; Device.Add("\\HCD1:", hub = new Hcd { Name = "HCD1:" }); Device.Add("\\HCD2:", new Hcd { Name = "HCD2:" }); Device.Add("\\HCD3:", new Hcd { Name = "HCD3:" });
        Hook("RequestDeviceNotifications", () => {
            var e = Obj<QEnd>(c.R[5]); if (e == null) { Fail(6); return; } Guid g = c.R[4] == 0 ? Guid.Empty : new Guid(Read(c.R[4], 16)); bool all = c.R[6] != 0; if (g != DiskKind && g != StoreKind && g != FolderKind) { Log($"device notices for {g} refused: no such driver here"); Fail(50); return; } var r = new NoteReq { Kind = g, Q = e.Q }; noteReqs.Add(r); Log($"device notices: {g}{(all ? ", present ones too" : "")} from {Where(c.pr)}");
            if (all) { if (g == StoreKind) Notice(r.Q, g, "DSK7:", true); if (diskThere && (g == DiskKind || g == StoreKind)) Notice(r.Q, g, UsbName, true); if (folderThere && g == FolderKind) Notice(r.Q, g, UsbFolder, true); }      // DSK7: is the built-in memory
            Ret(NewH(r));
        });
        Hook("StopDeviceNotifications", () => { var r = Obj<NoteReq>(c.R[4]); if (r != null) { noteReqs.Remove(r); Close(c.R[4]); } Ret(r != null ? 1u : 0); });
        Hook("CeGetVolumeInfoW", () => {
            string g = WStr(c.R[4]); uint p = c.R[6]; if (usbRoot == null || !OnUsb(g)) { Log($"volume info {g} from {Where(c.pr)}"); Fail(3); return; }
            Fill(p + 4, 0, 140); c.W32(p + 4, 4); c.W32(p + 12, 4096); PutW(p + 16, UsbName); PutW(p + 80, "Part00"); Log("volume info " + g); Ret(1);      // attribute 4: removable
        });
    }
}
