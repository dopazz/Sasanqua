// Stand-in for the audio side of the second processor. It talks to the unit's programs through function calls packed into SUB2: messages with command FF<receiving part>:
//   FF <to> 44 | <from> <to> 24 00 00 <sequence number, 2 bytes> | <part> <function> <version, 2 bytes> | arguments
// Parts: 04 output manager, 16 small mode manager (both on the second processor), 0C the AV system and 17 the audio mode manager (both in AV.exe).
// A source is named by three bytes (table at bd348 in AV.exe: 00 00 00 off, 01 xx xx radio, ...), an entry is those three and two more.
using System;
using System.Linq;
unsafe partial class Sub {
    public float Loudness => (float)Math.Pow((double)volume / Loudest, 2);
    int rnSeq, volume = 12, hold; const int Loudest = 40;
    // The second processor owns the volume: it changes it on the volume keys (21 up, 22 down, 23 let go) and reports it. The unit only shows it.
    void Volume(Kernel k) { var a = new byte[35]; a[2] = (byte)volume; a[3] = 2; Call(k, 0, 0x04, 0x0c, 0x0416, 1, a); }      // position 0, kind, volume, ...; the other bytes are not known
    void Turn(Kernel k, int step, int press) {
        if (press != hold) return; int v = Math.Clamp(volume + step, 0, Loudest); if (v != volume) { volume = v; Volume(k); }
    }
    void Key(Kernel k, byte[] m) {
        if (real != null || m.Length != 4 || m[0] != 0x11 || m[1] != 0 || m[3] is not (0x21 or 0x22 or 0x23)) return; int press = ++hold; if (m[3] == 0x23) return;
        int step = m[3] == 0x21 ? 1 : -1; Turn(k, step, press); void Repeat() { if (press != hold) return; Turn(k, step, press); Later(k.Now + 120, Repeat); } Later(k.Now + 500, Repeat);
    }
    void Call(Kernel k, double ms, byte from, byte to, int function, int version, params byte[] args) {
        rnSeq++; var head = new byte[] { 0xff, to, 0x44, from, to, 0x24, 0, 0, (byte)rnSeq, (byte)(rnSeq >> 8), (byte)(function >> 8), (byte)function, (byte)version, 0 };
        Send(k, head.Concat(args).ToArray(), ms);
    }
    static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    // One call from the unit: function number and arguments.
    void Answer(Kernel k, byte from, int function, byte[] a) {
        byte[] one = { 1, 0, 0, 0 }, ok = { 1 };
        switch (function) {
            case 0x1604: Volume(k); Call(k, 20, 0x16, 0x17, 0x1605, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0); break;      // "start info?": sound may start, last source unknown
            case 0x0421 when a.Length >= 7: {                                                                  // "change to this source": accepted, start, done
                var entry = a[1..6]; Call(k, 20, 0x04, 0x17, 0x0422, 1, Join(one, entry)); Call(k, 120, 0x04, 0x17, 0x1703, 0, Join(one, entry, ok)); Call(k, 400, 0x04, 0x17, 0x0423, 1, Join(one, entry, ok)); break;
            }
            case 0x3600 when a.Length == 7: Call(k, 20, 0x36, 0x08, 0x3601, 0, Join(a[..4], new byte[4], a[4..7], new byte[23])); break;   // the Player's "where was the disc / the stick last time?" (medium, two numbers): nothing saved. It asks every second until answered, and nothing on a stick is read before that
            case 0x1705 when a.Length >= 7: Call(k, 20, 0x04, 0x17, 0x1708, 0, a[..7]); break;                 // "the change is finished": acknowledged with the same bytes
        }
    }
}
