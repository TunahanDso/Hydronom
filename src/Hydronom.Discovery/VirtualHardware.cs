using System.Text;
using Hydronom.Contracts;

namespace Hydronom.Discovery;

public sealed class VirtualHardwareFabric
{
    public VirtualUsbBus Usb { get; } = new();
    public List<VirtualUartPort> UartPorts { get; } = new();
    public VirtualI2cBus I2c { get; } = new();
    public VirtualSpiBus Spi { get; } = new();
    public VirtualCanBus Can { get; } = new();
    public VirtualEthernetFabric Ethernet { get; } = new();
    public List<byte[]> HydroLinkPages { get; } = new();
    public Dictionary<ushort, string> HydroLinkHardwareUids { get; } = new();
    public List<DeclaredChannel> DeclaredChannels { get; } = new();
}

public sealed record DeclaredChannel(TransportKind Transport, string Locator, string MountId);

public sealed class VirtualUsbDevice
{
    public required ushort VendorId { get; init; }
    public required ushort ProductId { get; init; }
    public string? Serial { get; init; }
    public string? ClaimedSerial { get; init; }
    public string? HardwareRevision { get; init; }
    public string? FirmwareRevision { get; init; }
    public required string Locator { get; init; }

    public byte[] GetDeviceDescriptor()
    {
        var d = new byte[18];
        d[0] = 18;
        d[1] = 1;
        d[8] = (byte)(VendorId & 0xFF);
        d[9] = (byte)(VendorId >> 8);
        d[10] = (byte)(ProductId & 0xFF);
        d[11] = (byte)(ProductId >> 8);
        d[16] = Serial is null ? (byte)0 : (byte)3;
        return d;
    }

    public string? GetSerialString() => Serial;
}

public sealed class VirtualUsbBus
{
    private readonly List<VirtualUsbDevice> _devices = new();
    public IReadOnlyList<VirtualUsbDevice> Devices => _devices;
    public void Attach(VirtualUsbDevice device) => _devices.Add(device);
}

public sealed class VirtualUartPort
{
    public required string Locator { get; init; }
    public required int DeviceBaud { get; init; }
    public required byte[] Payload { get; init; }

    public UartListenResult Listen(int listenerBaud)
    {
        if (listenerBaud != DeviceBaud)
        {
            var garbage = Payload.Select(b => (byte)(b ^ 0xA5)).ToArray();
            return new UartListenResult(false, garbage, "BAUD_MISMATCH");
        }

        return new UartListenResult(true, Payload, "BAUD_MATCH");
    }
}

public sealed record UartListenResult(bool FramingOk, byte[] Bytes, string Status);

public interface I2cSlave
{
    byte Address { get; }
    bool TryRead(byte register, out byte value);
}

public sealed class I2cRegisterDevice : I2cSlave
{
    private readonly Dictionary<byte, byte> _registers;
    public byte Address { get; }
    public I2cRegisterDevice(byte address, Dictionary<byte, byte> registers)
    {
        Address = address;
        _registers = registers;
    }

    public bool TryRead(byte register, out byte value) => _registers.TryGetValue(register, out value);
}

public sealed class VirtualI2cBus
{
    private readonly List<I2cSlave> _slaves = new();
    public void Attach(I2cSlave slave) => _slaves.Add(slave);

    public I2cProbeResult Probe(byte address)
    {
        var hits = _slaves.Where(s => s.Address == address).ToArray();
        if (hits.Length == 0) return new I2cProbeResult(false, false, null);
        if (hits.Length > 1) return new I2cProbeResult(true, true, null);
        return new I2cProbeResult(true, false, hits[0]);
    }
}

public sealed record I2cProbeResult(bool Ack, bool Conflict, I2cSlave? Slave);

public interface ISpiDevice
{
    string ChipSelect { get; }
    byte[] Transfer(ReadOnlySpan<byte> tx);
}

public sealed class SpiWhoAmIDevice : ISpiDevice
{
    private readonly byte _whoAmI;
    public string ChipSelect { get; }
    public SpiWhoAmIDevice(string chipSelect, byte whoAmI)
    {
        ChipSelect = chipSelect;
        _whoAmI = whoAmI;
    }

    public byte[] Transfer(ReadOnlySpan<byte> tx)
    {
        var rx = new byte[tx.Length];
        if (tx.Length >= 2 && (tx[0] & 0x7F) == 0x0F)
            rx[1] = _whoAmI;
        return rx;
    }
}

public sealed class VirtualSpiBus
{
    private readonly List<ISpiDevice> _devices = new();
    public IReadOnlyList<ISpiDevice> Devices => _devices;
    public void Attach(ISpiDevice device) => _devices.Add(device);

    public byte[] Transfer(string chipSelect, ReadOnlySpan<byte> tx)
    {
        var device = _devices.FirstOrDefault(d => d.ChipSelect == chipSelect)
            ?? throw new InvalidOperationException($"SPI_CS_NOT_FOUND:{chipSelect}");
        return device.Transfer(tx);
    }
}

public sealed class VirtualCanNode
{
    public required byte DynamicNodeId { get; init; }
    public required string PersistentUid { get; init; }
    public required string Name { get; init; }
    public string? HardwareRevision { get; init; }
    public string? FirmwareRevision { get; init; }

    public byte[] GetNodeInfoResponse()
    {
        var uid = Encoding.ASCII.GetBytes(PersistentUid.PadRight(16)[..16]);
        var name = Encoding.ASCII.GetBytes(Name);
        var buf = new byte[1 + 16 + 1 + name.Length + 2];
        buf[0] = DynamicNodeId;
        Array.Copy(uid, 0, buf, 1, 16);
        buf[17] = (byte)name.Length;
        Array.Copy(name, 0, buf, 18, name.Length);
        return buf;
    }
}

public sealed class VirtualCanBus
{
    private readonly List<VirtualCanNode> _nodes = new();
    public IReadOnlyList<VirtualCanNode> Nodes => _nodes;
    public void Attach(VirtualCanNode node) => _nodes.Add(node);

    public byte[] RequestNodeInfo(byte nodeId)
    {
        var node = _nodes.FirstOrDefault(n => n.DynamicNodeId == nodeId)
            ?? throw new InvalidOperationException($"CAN_NODE_SILENT:{nodeId}");
        return node.GetNodeInfoResponse();
    }
}

public sealed class VirtualEthernetAnnouncement
{
    public required string Mac { get; init; }
    public required string Service { get; init; }
    public string? ProductHint { get; init; }

    public byte[] Encode()
    {
        string text = $"HYD-ANN|{Mac}|{Service}|{ProductHint ?? ""}";
        return Encoding.UTF8.GetBytes(text);
    }

    public static VirtualEthernetAnnouncement Decode(byte[] bytes)
    {
        var parts = Encoding.UTF8.GetString(bytes).Split('|');
        if (parts.Length < 3 || parts[0] != "HYD-ANN")
            throw new InvalidOperationException("ETHERNET_ANNOUNCEMENT_INVALID");
        return new VirtualEthernetAnnouncement
        {
            Mac = parts[1],
            Service = parts[2],
            ProductHint = parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null
        };
    }
}

public sealed class VirtualEthernetFabric
{
    private readonly List<VirtualEthernetAnnouncement> _announcements = new();
    public IReadOnlyList<VirtualEthernetAnnouncement> Announcements => _announcements;
    public void Attach(VirtualEthernetAnnouncement announcement) => _announcements.Add(announcement);
}

public static class NmeaCodec
{
    public static byte[] EncodeGga()
    {
        const string body = "GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,";
        byte cs = 0;
        foreach (char c in body) cs ^= (byte)c;
        return Encoding.ASCII.GetBytes($"${body}*{cs:X2}\r\n");
    }

    public static bool TryParse(byte[] bytes, out string sentenceId)
    {
        sentenceId = "";
        string text = Encoding.ASCII.GetString(bytes);
        int start = text.IndexOf('$');
        int star = text.IndexOf('*');
        if (start < 0 || star < start + 6) return false;
        string body = text.Substring(start + 1, star - start - 1);
        byte cs = 0;
        foreach (char c in body) cs ^= (byte)c;
        string got = text.Substring(star + 1, Math.Min(2, text.Length - star - 1)).Trim();
        if (!byte.TryParse(got, System.Globalization.NumberStyles.HexNumber, null, out var expected) || expected != cs)
            return false;
        sentenceId = body.Split(',')[0];
        return sentenceId.Length >= 5;
    }
}

public static class UbxCodec
{
    public static byte[] EncodeUniqId(string uniqueId)
    {
        var payload = Encoding.ASCII.GetBytes(uniqueId);
        var frame = new byte[6 + payload.Length + 2];
        frame[0] = 0xB5;
        frame[1] = 0x62;
        frame[2] = 0x27;
        frame[3] = 0x03;
        frame[4] = (byte)payload.Length;
        frame[5] = 0;
        Array.Copy(payload, 0, frame, 6, payload.Length);
        byte ckA = 0, ckB = 0;
        for (int i = 2; i < 6 + payload.Length; i++)
        {
            ckA += frame[i];
            ckB += ckA;
        }
        frame[^2] = ckA;
        frame[^1] = ckB;
        return frame;
    }

    public static bool TryParseUniqId(byte[] bytes, out string uniqueId)
    {
        uniqueId = "";
        if (bytes.Length < 10 || bytes[0] != 0xB5 || bytes[1] != 0x62) return false;
        int len = bytes[4] | (bytes[5] << 8);
        if (bytes.Length < 8 + len) return false;
        byte ckA = 0, ckB = 0;
        for (int i = 2; i < 6 + len; i++)
        {
            ckA += bytes[i];
            ckB += ckA;
        }
        if (bytes[6 + len] != ckA || bytes[7 + len] != ckB) return false;
        uniqueId = Encoding.ASCII.GetString(bytes, 6, len);
        return uniqueId.Length > 0;
    }
}

public static class HydroLinkWire
{
    public static byte[] EncodePage(HydroLinkCapabilityPageV2 page)
    {
        var buf = new byte[HydroLinkCapabilityPageV2.MaxWireLength];
        int n = page.Encode(buf);
        return buf.AsSpan(0, n).ToArray();
    }
}
