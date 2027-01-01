#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
// The second processor of the unit, running its own program: the V850 core (V850.cs) plus what is wired to it.
// Works in steps of virtual time. Its serial line to the main processor is SubLink.
class SubCpu
{
    const int PerMs = 32000;                        // instructions per millisecond
    const uint Idle = 0xcce7a, IdleEnd = 0xccd38;   // the task loop found no message / goes round again
    const uint Delay = 0x87674, PinCall = 0x88ca6, I2cTask = 0xa578c, I2cTask2 = 0xa45c4, AfterReady = 0x10010, Post = 0xcced8;
    const int RxInt = 0x350, TxInt = 0x360, TickInt = 0x170;
    const uint TxReg = 0xa27, RxReg = 0xa26, RxStatus = 0xa24;

    public readonly V850 Cpu = new();
    public readonly SubLink Link = new();
    public readonly byte[] Eeprom;                          // settings memory (I2C, a4), 64 KB
    public readonly Dictionary<int, int> Pins = new();      // levels put on input pins from outside, by the program's own pin numbers
    public readonly int[] Adc = new int[24];                // analogue inputs, 0-3ff
    public bool EepromChanged;
    public double Now { get; private set; }                 // ms since power
    public Action<string>? Log;                             // everything the tasks tell each other
    public Action? BeforeStep;                              // for tests
    long tick, rxAt = long.MaxValue, txAt = long.MaxValue;

    public SubCpu(byte[] sysSection, byte[]? settings = null)
    {
        Eeprom = settings ?? Enumerable.Repeat((byte)0xff, 0x10000).ToArray();
        Array.Copy(sysSection, 0x200, Cpu.M, 0x14f00, sysSection.Length - 0x200);
        Array.Fill(Adc, 0x250);                     // battery and the rest: normal
        Antenna = true;
        // Which unit this is: three voltages, set by resistors on the board and measured once at the start (cc9d6, cca8a, ccbfc). Channel 7 picks one of 11 models (table 222cc), channel 6 is
        // the kind of board (1-4 behave alike), 8 a number passed on to Windows CE. The values are those of a 2015 CR-V EX-L, from its own answers: 7109 "40.50...H52" = board 4, model 2; 6130 = number 5. A voltage that fits no model leaves the program with a wrong table and the radio in a box that does not exist.
        Adc[6] = 0x110; Adc[7] = Model * 0x40 + 0x10; Adc[8] = 0x150;
        PrepareSettings();
        LetGo();
        Cpu.PC = 0x2aff0;
        Cpu.IoRead = Read; Cpu.IoWrite = Write;
    }

    // A new settings chip, as the factory might leave it. It holds 46 records (table 1f890), each valid if its last byte is 5a. Without the first one the program takes the chip for blank: it
    // refuses to write to it, and each time the key is turned it goes back to its built-in values (station, presets ...). Without the format mark at 0 it erases 0-7ff first.
    // The other records stay empty; for them the program uses its built-in values.
    void PrepareSettings()
    {
        const int First = 0x800, Length = 0x4f, BuiltIn = 0x221e4, Market = 0x2e, Mark = 0x20;
        if (Eeprom[First + Length - 1] != 0x5a)
        {
            Array.Copy(Cpu.M, BuiltIn, Eeprom, First, Length - 1);
            Eeprom[First + Market] = 4;      // radio steps: 1 (built in) = 9 and 100 kHz; 3 or 4 = USA, 10 and 200 kHz
            Eeprom[First + Length - 1] = 0x5a; EepromChanged = true;
        }
        if (Eeprom[0] != 0x5a || Eeprom[Mark - 1] != 0x5a)
        {
            Array.Clear(Eeprom, 0, Mark); Eeprom[0] = 0x5a; Eeprom[1] = 5; Eeprom[Mark - 1] = 0x5a; EepromChanged = true;
        }
    }

    // With the key off the program shuts most things down in about 5 s and then sleeps: volume, radio and so on stay in its memory, and
    // it goes on from there when the key is turned. Save: 64 KB of memory and registers, and the processor's state with a mark for the program.
    const int Model = 2;
    const int Ram = 0x3ff0000, Part = 0x10000;
    uint Mark() { uint h = 2166136261; for (int i = 0x15000; i < 0x180000; i += 4) h = (h ^ BitConverter.ToUInt32(Cpu.M, i)) * 16777619; return (h ^ Model * 0x1000193) | 1; }
    public void Save(byte[] memory, byte[] state)
    {
        Array.Copy(Cpu.M, Ram, memory, 0, Part); BitConverter.TryWriteBytes(state, Mark());
        Buffer.BlockCopy(Cpu.State, 0, state, 4, 41 * 4);
    }
    // False: nothing saved, or by another version of the program; it starts from the beginning.
    public bool Wake(byte[] memory, byte[] state)
    {
        if (BitConverter.ToUInt32(state) != Mark()) return false;
        Array.Copy(memory, 0, Cpu.M, Ram, Part); var a = new uint[41]; Buffer.BlockCopy(state, 4, a, 0, 41 * 4); Cpu.State = a;
        return true;
    }

    // Settings of the car, as the program sees them
    public bool Ignition { set => Pins[0x4a] = value ? 1 : 0; }
    public bool Reverse { set => Pins[0x52] = value ? 1 : 0; }
    // GPS antenna: two voltages, probably either side of a resistor in its supply line, so the difference is the current it draws. The program (request 5182) calls a
    // difference of about 20-af good (tried: 20-70 good; 10 and less: nothing connected; b0 and more or clearly negative: short circuit).
    public bool Antenna { set { Adc[4] = value ? 0x200 : 0x250; Adc[5] = 0x250; } }

    // Buttons are resistor ladders: one analogue input, a voltage for each button (codes: table at 17de0, one column for each input).
    static readonly Dictionary<int, (int input, int level)> buttons = new()
    {
        [0x22] = (0xa, 0xa8), [0x21] = (0xa, 0x128), [0x12] = (0xa, 0x1a8), [0x04] = (0xa, 0x228), [0x5a] = (0xa, 0x2a8),      // volume down, up, HOME, MENU, BACK
        [0x37] = (3, 0xa0), [0x09] = (3, 0x128),                                                                              // power, day/night
        [0x82] = (0, 0x100), [0x81] = (0, 0x248), [0x84] = (0, 0x2d8), [0x83] = (0, 0x348), [0x85] = (0, 0x3a0),
        [0x92] = (9, 0xd8), [0x93] = (9, 0x238), [0x91] = (9, 0x338), [0x7c] = (0xc, 0xe8), [0x77] = (0xc, 0x280),
        [0x62] = (0xd, 0x100), [0x61] = (0xd, 0x248), [0x68] = (0xd, 0x2d8), [0x67] = (0xd, 0x348), [0x79] = (0xd, 0x3a0),
    };
    public bool Press(int code) { if (!buttons.TryGetValue(code, out var b)) return false; Adc[b.input] = b.level; return true; }
    // EJECT (its own pin, low = pressed), power and HOME held together: after about 1 s the program sends F1, which opens the service menu.
    public void PressServiceKeys() { Press(0x37); Press(0x12); Pins[0x10] = 0; }
    public void LetGo() { Pins[0x10] = 1; foreach (var (input, _) in buttons.Values) Adc[input] = 0x3ff; }

    uint Read(uint ad, uint v)
    {
        uint off = ad & 0xfff;
        if (off >= 0x400 && off < 0x420 || off < 0x20) return v & (uint)~Cpu.M[ad + 0x20];     // input pins without anything on them read 0
        if (off >= 0x210 && off < 0x240) { int w = Adc[(off - 0x210) / 2] << 6; return (off & 1) == 0 ? (uint)w & 255 : (uint)w >> 8; }
        return off switch { 0x16e => v | 0x80, RxStatus => 0, _ => v };
    }

    void Write(uint ad, uint v)
    {
        if ((ad & 0xfff) != TxReg) return;
        txAt = Cpu.Steps + PerMs / 11;                                          // 115200 baud
        Link.Received((byte)v, Now);
        if (rxAt == long.MaxValue && Link.Wire.Count > 0) rxAt = txAt + PerMs / 11;
    }

    // Runs until this time (ms since power).
    public void Run(double until)
    {
        var c = Cpu;
        while (Now < until && c.Fault == null)
        {
            long end = tick + PerMs;
            c.Request(TickInt);
            Link.Run(Now);
            while (c.Steps < end && c.Fault == null)
            {
                if (rxAt == long.MaxValue && Link.Wire.Count > 0) rxAt = c.Steps + PerMs / 11;
                if (c.Steps >= txAt) { txAt = long.MaxValue; c.Request(TxInt); }
                if (c.Steps >= rxAt)
                {
                    c.M[0x3fff000 | RxReg] = Link.Wire.Dequeue(); c.Request(RxInt);
                    rxAt = Link.Wire.Count > 0 ? c.Steps + PerMs / 11 : long.MaxValue;
                }
                if (!Slice(Math.Min(end, Math.Min(rxAt, txAt)))) c.Steps = Math.Max(c.Steps, Math.Min(end, Math.Min(rxAt, txAt)));
            }
            tick = Math.Max(end, c.Steps); Now++;
        }
    }

    // Runs up to this step; false = nothing to do until the next interrupt.
    bool Slice(long end)
    {
        var c = Cpu; bool idle = false;
        while (c.Steps < end && c.Fault == null)
        {
            c.Interrupt();
            if (c.Halted) return false;
            BeforeStep?.Invoke();
            switch (c.PC)
            {
                case Delay: c.Steps += (c.R[6] & 0xffff) * PerMs / 1000; c.PC = c.R[31]; continue;
                case PinCall when (c.R[7] & 255) == 2 && Pins.TryGetValue((int)(c.R[6] & 255), out int level):
                    c.R[12] = (uint)level; c.PC = 0x88ce0; break;              // the end of the function, which returns r12
                case I2cTask or I2cTask2 when c.R8(c.R[6] + 2) == 3: back = c.R[31]; ready = c.R32(c.R[6] + 4); request = c.R32(c.R[6] + 12); which = c.R8(c.R[6] + 3); I2c(); continue;
                case AfterReady: if ((c.R[10] & 255) == 1) I2c(); else c.PC = back; continue;      // 1: the request was filled in again with the next part
                case Post when Log != null: LogPost(); break;
                case Idle: idle = true; break;
                case IdleEnd when idle: if (!c.Pending) return false; idle = false; break;
            }
            c.Step();
            if (c.PC < 0x15000 && c.PC != 0x10000 && c.PC != AfterReady || c.PC >= 0x180000) c.Fault ??= $"jump to {c.PC:x}, lp {c.R[31]:x}";
        }
        return true;
    }

    // A transfer asked of an I2C task: done at once, then its "ready" function is called as the task would.
    // Other chips accept every write and read back what was last written at the same address (three bytes for the sound chip 38, else one).
    readonly Dictionary<uint, byte[]> cells = new();

    // The radio tuner is part of the sound chip. These stations are made up: a strong signal there, almost none elsewhere. There is no radio sound.
    // The program stops seeking where the signal level is at least 0.24 (FM) or 0.35 (AM) of full scale; frequency offset, noise and reflections stay 0 (perfect).
    static readonly int[] FmStations = { 885, 933, 971, 1015, 1059 }, AmStations = { 630, 810, 1080, 1350, 1530 };      // in 100 kHz and in kHz
    const uint FmLevel = 0x38030106, AmLevel = 0x380300d5;
    void Tune(uint high, uint low)
    {
        int f = (int)((high & 0x1f) << 8 | low); bool am = (high & 0x80) == 0;      // the upper three bits are the band (4 = FM, in 50 kHz; 1 = AM in steps of 9, 2 = of 10 kHz)
        bool station = am ? AmStations.Contains(f) : f % 2 == 0 && FmStations.Contains(f / 2);
        cells[FmLevel] = cells[AmLevel] = station ? new byte[] { 0x4c, 0xcc, 0xcd } : new byte[] { 2, 0, 0 };      // 0.6 or 0.016 of full scale
    }

    uint back, ready, request, which;
    void I2c()
    {
        var c = Cpu; uint q = request;
        uint kind = c.R8(q), dev = c.R8(q + 2), address = c.R32(q + 4), data = c.R32(q + 8), n = c.R16(q + 16), len = c.R16(q + 18);
        bool settings = (dev & 0xf0) == 0xa0;
        uint head = kind != 4 ? n : settings ? c.M[0x3ffd22f] : (dev & 0xfe) == 0x38 ? 3u : 1u;      // a write has address and data in one piece
        uint at = 0; for (uint i = 0; i < head; i++) at = at << 8 | c.R8(address + i);
        if (settings && head == 1) at |= (dev >> 1 & 7) << 8;
        Log?.Invoke($"chip {dev:x}: kind {kind} address {at:x} {(kind == 5 ? "tuner " + Convert.ToHexString(c.M, (int)(data & V850.Mask), (int)Math.Min(len, 64)) : kind == 4 ? "write " + Convert.ToHexString(c.M, (int)(address + head & V850.Mask), (int)Math.Clamp((long)n - head, 0, 64)) : "read " + len)}");
        uint key = (dev & 0xfe) << 24 | at & 0xffffff;
        if (kind == 4 && settings) { for (uint i = head; i < n; i++) Eeprom[at + i - head & 0xffff] = (byte)c.R8(address + i); EepromChanged = true; }
        else if (kind == 4 && n > head) { var b = new byte[n - head]; for (uint i = head; i < n; i++) b[i - head] = (byte)c.R8(address + i); cells[key] = b; }
        else if (kind == 5 && (dev & 0xfe) == 0x38 && len >= 3) Tune(c.R8(data + 1), c.R8(data + 2));
        else if (kind == 2) { cells.TryGetValue(key, out var b); for (uint i = 0; i < len; i++) c.M[data + i & V850.Mask] = settings ? Eeprom[at + i & 0xffff] : b != null && i < b.Length ? b[i] : (byte)0; }
        c.R[6] = 0; c.R[7] = which; c.R[31] = AfterReady; c.PC = ready & V850.Mask;
    }

    void LogPost()
    {
        var c = Cpu; uint p = c.R[6], to = c.R8(p), from = c.R8(p + 1), code = c.R8(p + 2), x = c.R32(p + 12), len = c.R16(p + 8);
        if (to is 8 or 0x24 || to == from && code is 1 or 0xc or 0xf) return;
        Log!($"{from:x2}>{to:x2} {code:x2}/{c.R8(p + 3):x2} ptr {c.R32(p + 4):x} {(len is > 0 and < 300 && x >= 0x15000 ? Convert.ToHexString(c.M, (int)(x & V850.Mask), (int)len) : x.ToString("x"))} from {c.R[31]:x}");
    }
}
