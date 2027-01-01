// Network and encryption calls that would need drivers or services that are not running here.
using System;
using System.Collections.Generic;
using System.Linq;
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
        AddWifi();
    }

    // Option "wifi" (or wifi=<screen time ms>: the driver is ready only then): pretends that the Wi-Fi module and its driver are there. Only WifiDKCore.dll's answers and the adapters' power states are made up; NEventWatcher.exe
    // runs as it is. No network comes of it. Without the option nothing here is used, and NEventWatcher.exe asks for its driver again and again, as it always did.
    static readonly string[] wifiNames = ("InitApi CleanupApi LoadDriver GetAdapterName GetCurrentHardwareAddress SetCountryCode GetInfoString GetEepromPsKey SetMode GetMode").Split(' ').Select(x => "WDK_DMW_" + x).Concat(new[] { "WDK_AP_SetDefaultSettings", "WDK_AP_SetCurrentSettings" }).ToArray();
    static bool WifiOther(string n) => n.StartsWith("WDK_AP_") || n.StartsWith("WDK_ACS_") || n.StartsWith("WDK_STA_") || n.StartsWith("WDK_WFD_") || n.StartsWith("WDK_WPS_") || n.StartsWith("WDK_DMW_") || n.StartsWith("WIFI_STA_");
    readonly Dictionary<uint, string> wifiAt = new(); uint wifiMode; double wifiOn;
    void AddWifi() {
        var c = Cpu; void Say(string s) => Log("wifi: " + s);
        Hook("WDK_DMW_InitApi", () => { bool ready = Now - 5000 >= WifiReady; Say(ready ? "InitApi" : "InitApi: not ready yet"); Ret(ready ? 0 : 0x80004005); });
        Hook("WDK_DMW_CleanupApi", () => { Say("CleanupApi"); Ret(0); });
        Hook("WDK_AP_SetDefaultSettings WDK_AP_SetCurrentSettings", () => { Say($"{wifiAt.GetValueOrDefault(c.pc & ~3u, "?")} {Convert.ToHexString(Read(c.R[4], 0xc0))}"); Ret(0); });
        Hook("WDK_DMW_LoadDriver", () => { Say($"LoadDriver {c.R[4]}"); Ret(0); });
        Hook("WDK_DMW_GetAdapterName", () => { WifiText(c.R[5], c.R[6], $"NDCUFMP{c.R[4]}"); Ret(0); });
        Hook("WDK_DMW_SetCountryCode", () => { Say($"SetCountryCode adapter {c.R[4]} \"{WStr(c.R[5])}\""); Ret(0); });
        Hook("WDK_DMW_SetMode", () => { wifiMode = c.R[4]; wifiOn = Now + 1000; Say($"SetMode {wifiMode}"); Ret(0); });      // the radio follows a second later
        Hook("WDK_DMW_GetMode", () => { c.W32(c.R[4], wifiMode); Ret(0); });
        Hook("WDK_DMW_GetCurrentHardwareAddress WDK_DMW_GetInfoString WDK_DMW_GetEepromPsKey wifi:other", () => { Say($"{wifiAt.GetValueOrDefault(c.pc & ~3u, "?")} {c.R[4]:x} {c.R[5]:x} {c.R[6]:x} {c.R[7]:x} from {Where(c.pr)}"); Ret(0); });
        Hook("wifi:power", () => {
            string n = WStr(c.R[4]); int at = n.IndexOf("NDCUFMP", StringComparison.OrdinalIgnoreCase); if (at < 0 || at + 7 >= n.Length) { Ret(2); return; }
            uint adapter = wifiMode == 2 ? 2u : wifiMode == 0 ? 0u : 1u; bool on = Now >= wifiOn && n[at + 7] - '0' == adapter; c.W32(c.R[6], on ? 0u : 4u); Ret(0);
        });
    }
    double? WifiReady => Opts.Contains("wifi") ? 0 : Opts.FirstOrDefault(x => x.StartsWith("wifi=")) is string s ? double.Parse(s[5..]) : null;      // null: no pretend driver
    void WifiText(uint to, uint most, string s) { if (most > 0) Write(to, System.Text.Encoding.Unicode.GetBytes(s[..Math.Min(s.Length, (int)most - 1)] + "\0")); }
    void PretendWifi(string file, Module m) {
        var c = Cpu; void Put(uint at, string hook) { c.W16(at, 0xfffd); c.W16(at + 2, (uint)hookIdx[hook]); }
        if (file.Equals("coredll.dll", StringComparison.OrdinalIgnoreCase) && m.Exp.TryGetValue("GetDevicePower", out uint p)) Put(p, "wifi:power");
        if (file.Equals("WifiDKCore.dll", StringComparison.OrdinalIgnoreCase)) foreach (var (n, at) in m.Exp) if (WifiOther(n)) { wifiAt[at & ~3u] = n; Put(at, wifiNames.Contains(n) ? n : "wifi:other"); }
    }
}
