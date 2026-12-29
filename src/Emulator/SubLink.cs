#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
// The serial line between the two processors, seen from the main processor's end.
// ENQ -> ACK, then STX and a frame -> ACK. A frame is: length, message, 03, sum of all bytes before it.
// Length counts the message + 2. Messages over fb bytes start with fe and keep the length in bytes 5 and 6.
class SubLink
{
    const byte Stx = 2, Enq = 5, Ack = 6, Nak = 0x15;
    readonly Queue<byte[]> toSend = new();
    public readonly Queue<byte> Wire = new();       // bytes on their way to the second processor
    public Action<byte[]>? Message;                 // a complete message from the second processor
    public Action<string>? Problem;
    public int Pending => toSend.Count + (sending != null ? 1 : 0);

    byte[]? sending; int state, tries; double sentAt;       // 0 idle, 1 ENQ sent, 2 frame sent
    readonly List<byte> got = new(); bool receiving; int want; double lastAt;

    public void Send(byte[] message) => toSend.Enqueue(message);

    public static byte[] Frame(byte[] m)
    {
        var f = new List<byte>();
        if (m.Length <= 0xfb) { f.Add((byte)(m.Length + 2)); f.AddRange(m); }
        else
        {
            int n = m.Length + 5;
            f.Add(0xfe); f.AddRange(m[..3]); f.Add(0); f.Add((byte)(n >> 8)); f.Add((byte)n); f.AddRange(m[3..]);
        }
        f.Add(3); f.Add((byte)f.Sum(b => b));
        return f.ToArray();
    }

    // Call often; now is in milliseconds.
    public void Run(double now)
    {
        if (receiving && now - lastAt > 5) receiving = false;      // both asked at once and the second processor broke off its frame: it asks again
        if (state == 0 && !receiving && (sending != null || toSend.TryDequeue(out sending)) && now >= sentAt)
        { Wire.Enqueue(Enq); state = 1; sentAt = now; }
        else if (state != 0 && now - sentAt > 40)
        {
            state = 0; sentAt = now;
            if (++tries > 100) { Problem?.Invoke($"no answer to {Convert.ToHexString(sending!)}"); sending = null; tries = 0; }
        }
    }

    public void Received(byte b, double now)
    {
        if (receiving && now - lastAt > 5) receiving = false;
        lastAt = now;
        if (receiving)
        {
            got.Add(b);
            if (got.Count == 1) want = b == 0xfe ? 7 : b + 1;
            else if (got.Count == 7 && got[0] == 0xfe) want = (got[5] << 8 | got[6]) + 1;
            if (got.Count < want) return;
            receiving = false;
            if ((byte)got.Take(want - 1).Sum(x => x) != got[^1]) { Wire.Enqueue(Nak); Problem?.Invoke($"bad sum in {Convert.ToHexString(got.ToArray())}"); return; }
            Wire.Enqueue(Ack);
            Message?.Invoke(got[0] == 0xfe ? got.Skip(1).Take(3).Concat(got.Skip(7).Take(want - 9)).ToArray() : got.Skip(1).Take(want - 3).ToArray());
            return;
        }
        switch (b)
        {
            case Enq:           // the second processor wants to send; it goes first when both ask
                if (state == 1) state = 0;
                Wire.Enqueue(Ack); break;
            case Stx: receiving = true; got.Clear(); want = 2; break;
            case Ack when state == 1:
                Wire.Enqueue(Stx); foreach (var x in Frame(sending!)) Wire.Enqueue(x);
                state = 2; sentAt = now + Frame(sending!).Length * 0.1; break;
            case Ack when state == 2: sending = null; state = 0; tries = 0; break;
            case Nak: state = 0; sentAt = now + 10; tries++; break;
        }
    }
}
