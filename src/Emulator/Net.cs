// Network and encryption calls that would need drivers or services that are not running here.
using System;
unsafe partial class Kernel {
    static readonly string[] netNames = { "NotifyUnicastIpAddressChange", "NotifyAddrChange", "CancelMibChangeNotify2" };      // exports of iphlpapi.dll
    class NetNotice : KObj { }
    readonly Random random = new(1);      // the same numbers in every run, so that runs can be compared
    void AddNet() {
        var c = Cpu;
        // There is no network, so no address ever changes: accept the request and never call back. NEventWatcher.exe's network handler does not start when this is refused.
        Hook("NotifyUnicastIpAddressChange", () => { uint to = Arg(4); if (to != 0) c.W32(to, NewH(new NetNotice())); Log("network: address change notice requested, there will be none"); Ret(0); });
        Hook("NotifyAddrChange", () => Ret(997)); Hook("CancelMibChangeNotify2", () => { Close(c.R[4]); Ret(0); });      // 997: pending
        Hook("CeGenRandom", () => { var b = new byte[c.R[4]]; random.NextBytes(b); Write(c.R[5], b); Ret(1); });
        // "Protected" data is simply copied: nothing here is secret. (in, description, entropy, reserved, prompt, flags, out); in and out: length, address
        Hook("CryptProtectData CryptUnprotectData", () => {
            uint i = c.R[4], to = Arg(6), n = c.R32(i), p = HAlloc(Cur.P, Math.Max(n, 1), true); Write(p, Read(c.R32(i + 4), n)); c.W32(to, n); c.W32(to + 4, p); Ret(1);
        });
    }
}
