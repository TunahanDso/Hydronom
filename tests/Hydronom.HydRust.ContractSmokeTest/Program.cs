using Hydronom.Core.Communication.HydRust;

static void Require(bool ok, string name) { if (!ok) throw new Exception(name); }
var expected = Convert.FromHexString("48520101785634120000e8b7");
var buffer = new byte[HydRustWire.MaxFrame];
int n = HydRustWire.Encode(HydRustMessageKind.Heartbeat, 0x12345678, [], buffer);
Require(buffer.AsSpan(0,n).SequenceEqual(expected), "Rust/C# shared vector");
Require(HydRustWire.Crc16("123456789"u8) == 0x29b1, "CRC reference");
Require(HydRustWire.TryDecode(expected, out var kind, out var seq, out var p)
    && kind == HydRustMessageKind.Heartbeat && seq == 0x12345678 && p.Length == 0, "Decode");
for (int i = 0; i < expected.Length; i++) {
    Require(!HydRustWire.TryDecode(expected.AsSpan(0,i), out _, out _, out _), "Truncated");
    var bad = (byte[])expected.Clone(); bad[i] ^= 1;
    Require(!HydRustWire.TryDecode(bad, out _, out _, out _), "Corrupt");
}
var max = Enumerable.Repeat((byte)42, HydRustWire.MaxPayload).ToArray();
n = HydRustWire.Encode(HydRustMessageKind.SensorSample, uint.MaxValue, max, buffer);
Require(n == HydRustWire.MaxFrame, "Bound");
Require(HydRustWire.TryDecode(buffer, out kind, out seq, out p)
    && kind == HydRustMessageKind.SensorSample && seq == uint.MaxValue && p.SequenceEqual(max), "Max payload");
Require(!HydRustWire.TryDecode(expected.Concat(new byte[]{0}).ToArray(), out _, out _, out _), "Trailing byte");
Console.WriteLine("HydRust HR/1 contract smoke checks passed.");
