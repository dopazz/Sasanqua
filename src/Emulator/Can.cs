// Stand-in for CAN.dll (CAN1:), the main processor's own link to F-CAN, the car's fast network.
// NEventWatcher.exe (NCanHandler) hands the driver a table of the messages it wants (ioctl 1, 44 bytes a row: number, period in ms, length, ...; number -1 = empty row).
// Messages would come through CAN_RecvEvent and a read of 9 bytes (which row, and the 8 bytes of the message). There is no car, so none come.
// The state of the link comes through CAN_GenParEvent and ioctl 4, 104 bytes: byte 1 = the controller, from byte 2 on one byte for each row, 0 = no fault
// (NEventWatcher.exe af844). The factory self-check goes by these bytes, not by the messages (UIDiag_FCANCheck, Diag.exe 42058).
// So with option "factory" the link reports no faults, once; in normal use it stays silent. Option "nofcan" keeps it silent in the self-check too.
class Can : Device {
    const int StateSize = 104; int turn;
    public override void Ioctl(Kernel k, string dev, uint code, uint ib, uint il, uint ob, uint ol, uint pr) {
        if (k.Opts.Contains("factory") && !k.Opts.Contains("nofcan")) {
            if (code == 1) { int mine = ++turn; Later(k.Now + 1000, () => { if (mine == turn) k.NamedEvent("CAN_GenParEvent", false).Set = true; }); }      // a new table starts over
            if (code == 4 && ol >= StateSize) { k.NamedEvent("CAN_GenParEvent", false).Set = false; k.Log($"{Name} link state: no faults"); }      // the zeros come from Device.Ioctl
        }
        base.Ioctl(k, dev, code, ib, il, ob, ol, pr);
    }
}
