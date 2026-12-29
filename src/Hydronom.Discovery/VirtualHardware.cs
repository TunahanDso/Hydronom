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
    public List<DeclaredChannel> DeclaredChannels { get; } = new();
    public List<byte[]> MalformedUsbDescriptors { get; } = new();
    public List<byte[]> MalformedCanFrames { get; } = new();
    public List<byte[]> MalformedEthernetFrames { get; } = new();
}

public sealed record DeclaredChannel(TransportKind Transport, string Locator, string MountId);

public sealed class VirtualUsbDevice
{
    public required ushort VendorId { get; init; }
    public required ushort ProductId { get; init; }
    public string? Serial { get; init; }
    public string? HardwareRevision { get; init; }
    public string? FirmwareRevision { get; init; }
    public required string Port { get; init; }
    public byte[]? ForcedDescriptor { get; init; }

    public string Locator => Port;

    public byte[] GetDeviceDescriptor()
    {
        if (ForcedDescriptor is not null)
            return ForcedDescriptor;
        var d = new byte[18];
        d[0] = 18;
        d[1] = 1;
        d[8] = (byte)(VendorId & 0xFF);
        d[9] = (byte)(VendorId >> 8);
        d[10] = (byte)(ProductId & 0xFF);
        d[11] = (byte)(ProductId >> 8);
        d[14] = HardwareRevision is null ? (byte)0 : (byte)4;
        d[15] = FirmwareRevision is null ? (byte)0 : (byte)5;
        d[16] = Serial is null ? (byte)0 : (byte)3;
        return d;
    }

    public byte[] GetStringDescriptor(byte index)
    {
        string? text = index switch
        {
            3 => Serial,
            4 => HardwareRevision,
            5 => FirmwareRevision,
            _ => null
        };
        if (text is null)
            return Array.Empty<byte>();
        var chars = System.Text.Encoding.Unicode.GetBytes(text);
        var buf = new byte[2 + chars.Length];
        buf[0] = (byte)buf.Length;
        buf[1] = 3;
        Array.Copy(chars, 0, buf, 2, chars.Length);
        return buf;
    }
}

public static class UsbDescriptorParser
{
    public static bool TryParseDevice(byte[] desc, out ushort vid, out ushort pid, out byte iSerial, out byte iHw, out byte iFw)
    {
        vid = pid = 0;
        iSerial = iHw = iFw = 0;
        if (desc is null || desc.Length < 18 || desc[0] < 18 || desc[1] != 1)
            return false;
        vid = (ushort)(desc[8] | (desc[9] << 8));
        pid = (ushort)(desc[10] | (desc[11] << 8));
        iHw = desc[14];
        iFw = desc[15];
        iSerial = desc[16];
        return true;
    }

    public static string? TryParseString(byte[] desc)
    {
        if (desc is null || desc.Length < 2 || desc[1] != 3 || desc[0] != desc.Length || desc.Length % 2 != 0)
            return null;
        return System.Text.Encoding.Unicode.GetString(desc, 2, desc.Length - 2);
    }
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
    public I2cRegisterDevice(byte address, Dictionary<byte, byte> registers, string? unitUid = null)
    {
        Address = address;
        _registers = new Dictionary<byte, byte>(registers);
        if (!string.IsNullOrEmpty(unitUid))
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(unitUid);
            _registers[0x20] = (byte)bytes.Length;
            for (int i = 0; i < bytes.Length; i++)
                _registers[(byte)(0x21 + i)] = bytes[i];
        }
    }

    public bool TryRead(byte register, out byte value) => _registers.TryGetValue(register, out value);
}

public static class I2cUidReader
{
    public static string? TryReadUid(I2cSlave slave)
    {
        if (!slave.TryRead(0x20, out byte len) || len == 0 || len > 32)
            return null;
        var chars = new char[len];
        for (int i = 0; i < len; i++)
        {
            if (!slave.TryRead((byte)(0x21 + i), out byte b))
                return null;
            chars[i] = (char)b;
        }
        return new string(chars);
    }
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
    private readonly byte[] _uid;
    public string ChipSelect { get; }
    public SpiWhoAmIDevice(string chipSelect, byte whoAmI, string? unitUid = null)
    {
        ChipSelect = chipSelect;
        _whoAmI = whoAmI;
        _uid = string.IsNullOrEmpty(unitUid) ? Array.Empty<byte>() : System.Text.Encoding.ASCII.GetBytes(unitUid);
    }

    public byte[] Transfer(ReadOnlySpan<byte> tx)
    {
        var rx = new byte[tx.Length];
        if (tx.Length >= 2 && (tx[0] & 0x7F) == 0x0F)
            rx[1] = _whoAmI;
        if (tx.Length >= 2 && tx[0] == 0x9A)
        {
            rx[1] = (byte)_uid.Length;
            for (int i = 0; i < _uid.Length && i + 2 < rx.Length; i++)
                rx[i + 2] = _uid[i];
        }
        return rx;
    }
}

public static class SpiUidReader
{
    public static string? TryReadUid(VirtualSpiBus bus, string chipSelect)
    {
        var header = bus.Transfer(chipSelect, new byte[] { 0x9A, 0x00 });
        if (header.Length < 2 || header[1] == 0 || header[1] > 16)
            return null;
        var tx = new byte[2 + header[1]];
        tx[0] = 0x9A;
        var rx = bus.Transfer(chipSelect, tx);
        if (rx.Length < 2 + header[1])
            return null;
        return System.Text.Encoding.ASCII.GetString(rx, 2, header[1]);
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

    public byte[]? ForcedFrame { get; init; }

    public byte[] GetNodeInfoResponse()
    {
        if (ForcedFrame is not null)
            return ForcedFrame;
        var uid = Encoding.ASCII.GetBytes(PersistentUid.PadRight(16)[..16]);
        var name = Encoding.ASCII.GetBytes(Name);
        var hw = Encoding.ASCII.GetBytes(HardwareRevision ?? "");
        var fw = Encoding.ASCII.GetBytes(FirmwareRevision ?? "");
        var buf = new byte[1 + 16 + 1 + name.Length + 1 + hw.Length + 1 + fw.Length];
        int o = 0;
        buf[o++] = DynamicNodeId;
        Array.Copy(uid, 0, buf, o, 16); o += 16;
        buf[o++] = (byte)name.Length;
        Array.Copy(name, 0, buf, o, name.Length); o += name.Length;
        buf[o++] = (byte)hw.Length;
        Array.Copy(hw, 0, buf, o, hw.Length); o += hw.Length;
        buf[o++] = (byte)fw.Length;
        Array.Copy(fw, 0, buf, o, fw.Length);
        return buf;
    }
}

public sealed record CanNodeInfo(byte DynamicNodeId, string Uid, string Name, string? HardwareRevision, string? FirmwareRevision);

public static class CanFrameParser
{
    public static bool TryParseNodeInfo(byte[] frame, out CanNodeInfo? info)
    {
        info = null;
        if (frame is null || frame.Length < 19)
            return false;
        int nameLen = frame[17];
        if (frame.Length < 18 + nameLen + 1)
            return false;
        string uid = Encoding.ASCII.GetString(frame, 1, 16).Trim();
        string name = Encoding.ASCII.GetString(frame, 18, nameLen);
        int o = 18 + nameLen;
        int hwLen = frame[o++];
        if (frame.Length < o + hwLen + 1)
            return false;
        string hw = hwLen == 0 ? "" : Encoding.ASCII.GetString(frame, o, hwLen);
        o += hwLen;
        int fwLen = frame[o++];
        if (frame.Length < o + fwLen)
            return false;
        string fw = fwLen == 0 ? "" : Encoding.ASCII.GetString(frame, o, fwLen);
        info = new CanNodeInfo(frame[0], uid, name, string.IsNullOrEmpty(hw) ? null : hw, string.IsNullOrEmpty(fw) ? null : fw);
        return true;
    }
}

public sealed class VirtualCanBus
{
    private readonly List<VirtualCanNode> _nodes = new();
    public IReadOnlyList<VirtualCanNode> Nodes => _nodes;
    public void Attach(VirtualCanNode node) => _nodes.Add(node);

    public byte[]? RequestNodeInfo(byte nodeId)
    {
        var node = _nodes.FirstOrDefault(n => n.DynamicNodeId == nodeId);
        return node?.GetNodeInfoResponse();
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

    public static bool TryDecode(byte[] bytes, out VirtualEthernetAnnouncement? announcement)
    {
        announcement = null;
        if (bytes is null || bytes.Length == 0)
            return false;
        var parts = Encoding.UTF8.GetString(bytes).Split('|');
        if (parts.Length < 3 || parts[0] != "HYD-ANN" || string.IsNullOrWhiteSpace(parts[1]))
            return false;
        announcement = new VirtualEthernetAnnouncement
        {
            Mac = parts[1],
            Service = parts[2],
            ProductHint = parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null
        };
        return true;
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
