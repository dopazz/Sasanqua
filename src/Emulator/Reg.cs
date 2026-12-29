// Registry: reads the unit's own hives (EKIM format). Changes stay in memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
class Reg {
    public class Node { public string Name; public SortedDictionary<string, Node> Sub = new(StringComparer.OrdinalIgnoreCase); public Dictionary<string, (uint type, byte[] data)> Val = new(StringComparer.OrdinalIgnoreCase); }
    public Node LM = new() { Name = "HKLM" }, CU = new() { Name = "HKCU" };
    public Reg(Firmware fw) { void Hive(string n, Node to) => Load(fw.Rom(n) ?? throw new InvalidDataException(n + " is missing in the update file"), to); Hive("boot.hv", LM); Hive("default.hv", LM); Hive("user.hv", CU); }
    static void Load(byte[] b, Node root) {
        uint U(int o) => BitConverter.ToUInt32(b, o); ushort W(int o) => BitConverter.ToUInt16(b, o);
        var K = new Dictionary<uint, (string n, uint nx, uint ch, uint va)>(); var V = new Dictionary<uint, (string n, uint nx, uint ty, byte[] d)>();
        for (int o = b.Length > 0x5000 ? 0x5000 : 0; o + 24 < b.Length; o += 4) {
            uint h = U(o), i = U(o + 8), t = h >> 28; int n = (int)(h & 0xfffffff) + 12; if (t != 0xc && t != 0xd || U(o + 4) != 0 || n < 24 || n > 0x10000 || n % 4 != 0 || o + n > b.Length || i == 0 || i >= 0x100000) continue;
            if (t == 0xc) { if (n < 28) continue; uint nx = U(o + 12), ch = U(o + 16), va = U(o + 20); int ln = W(o + 24); bool Ok(uint x) => x == 0 || x >> 28 == 2; if (!Ok(nx) || !Ok(ch) || !Ok(va) || ln == 0 || 28 + 2 * ln > n) continue; K[i] = (Encoding.Unicode.GetString(b, o + 28, 2 * ln), nx & 0xfffffff, ch & 0xfffffff, va & 0xfffffff); }
            else { uint nx = U(o + 12); int ty = W(o + 16), dl = W(o + 18), ln = W(o + 20); if (nx != 0 && nx >> 28 != 2 || 22 + 2 * ln + dl > n) continue; V[i] = (Encoding.Unicode.GetString(b, o + 22, 2 * ln), nx & 0xfffffff, (uint)ty, b.AsSpan(o + 22 + 2 * ln, dl).ToArray()); }
        }
        var refd = new HashSet<uint>(); foreach (var k in K.Values) { refd.Add(k.nx); refd.Add(k.ch); }
        var seen = new HashSet<uint>();
        void Walk(uint i, Node p) { while (i != 0 && K.TryGetValue(i, out var k) && seen.Add(i)) { if (!p.Sub.TryGetValue(k.n, out var nd)) p.Sub[k.n] = nd = new Node { Name = k.n }; uint v = k.va; var sv = new HashSet<uint>(); while (V.TryGetValue(v, out var x) && sv.Add(v)) { nd.Val[x.n] = (x.ty, x.d); v = x.nx; } Walk(k.ch, nd); i = k.nx; } }
        foreach (uint i in K.Keys) if (!refd.Contains(i)) Walk(i, root);
    }
    public static Node Find(Node n, string path, bool create) { foreach (string s in path.Split('\\', StringSplitOptions.RemoveEmptyEntries)) { if (!n.Sub.TryGetValue(s, out var c)) { if (!create) return null; n.Sub[s] = c = new Node { Name = s }; } n = c; } return n; }
}
