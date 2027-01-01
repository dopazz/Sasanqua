// The unit's own description (region, equipment), which it keeps in flash under the name MODEL_INFO. A blank unit has none and Startup.exe then uses a built-in one that says
// "no CarPlay". So a unit without a record gets that built-in one with CarPlay switched on, which puts the Apple CarPlay button on the home screen.
// It also says "RealVNC" (showing a phone's screen through that program), which the car this unit comes from does not have: its log says RVFeatureDisabled. So that is switched off,
// also in a unit saved before this was known. The option "nocarplay" leaves the record out, "realvnc" leaves RealVNC on.
using System;
static class Model {
    const int Kind = 1, Section = 10, At = 0, Size = 0xd64, Name = 0x28, CarPlay = 0xcd4, RealVnc = 0x958;
    public static void Keep(Kernel k) {
        if (k.Opts.Contains("nocarplay")) return; var flash = Store.Part($"flash_{Kind}_{Section}", 0xff).AsSpan(At, Size); int vnc = k.Opts.Contains("realvnc") ? 1 : 0;
        if (flash.IndexOfAnyExcept((byte)0xff) >= 0) {      // a saved unit: only our own record is touched
            if (!flash[Name..].StartsWith("DA KA Default"u8) || BitConverter.ToInt32(flash[RealVnc..]) == vnc) return;
            BitConverter.TryWriteBytes(flash[RealVnc..], vnc); Sum(flash); k.Log($"== RealVNC switched {(vnc == 1 ? "on" : "off")} in the stored model record"); return;
        }
        var rom = k.Fw.Rom("Startup.exe"); int p = rom.AsSpan().IndexOf("DA KA Default"u8) - Name; if (p < 0 || p + Size > rom.Length) { k.Log("== no built-in model record found, none stored"); return; }
        var d = rom[p..(p + Size)]; BitConverter.TryWriteBytes(d.AsSpan(CarPlay), 1); BitConverter.TryWriteBytes(d.AsSpan(RealVnc), vnc); Sum(d);
        d.CopyTo(flash); k.Log("== model record with CarPlay stored in the unit's flash");
    }
    // checksum: sum of the words after it
    static void Sum(Span<byte> d) { uint sum = 0; for (int i = 4; i < Size; i += 4) sum += BitConverter.ToUInt32(d[i..]); BitConverter.TryWriteBytes(d, sum); }
}
