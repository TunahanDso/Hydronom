using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Hydronom.Core.Sensors.Hardware.Bus;

/// <summary>
/// Platform-independent I2C register/command bus HAL.
/// Keeps OS/kernel I2C syscalls (Linux /dev/i2c-*, HydRust MCU HAL) strictly isolated from protocol codecs
/// so MS5837, BMP280, and INA226 run identically over virtual transports (L3) and hardware adapters (L4).
/// </summary>
public interface II2cRegisterBus : IAsyncDisposable
{
    string BusEndpoint { get; }
    HardwareEvidenceSource EvidenceSource { get; }
    bool IsOpen { get; }

    ValueTask OpenAsync(CancellationToken ct = default);
    ValueTask CloseAsync(CancellationToken ct = default);
    ValueTask WriteBytesAsync(byte deviceAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    ValueTask ReadBytesAsync(byte deviceAddress, Memory<byte> buffer, CancellationToken ct = default);
    ValueTask WriteReadAsync(byte deviceAddress, ReadOnlyMemory<byte> writeData, Memory<byte> readBuffer, CancellationToken ct = default);
}

/// <summary>
/// Deterministic in-memory virtual I2C bus (L3 VirtualTransport) for protocol codec &amp; driver verification.
/// Never claims physical hardware provenance.
/// </summary>
public sealed class InMemoryVirtualI2cBus : II2cRegisterBus
{
    private readonly Dictionary<(byte Addr, byte Reg), byte[]> _registers = new();
    private readonly ConcurrentDictionary<(byte Addr, byte Cmd), Queue<byte[]>> _commandResponses = new();
    private byte _lastWrittenCommand;
    private byte _lastDeviceAddress;
    private bool _isOpen;

    public InMemoryVirtualI2cBus(string busEndpoint = "virtual://i2c-1")
    {
        BusEndpoint = string.IsNullOrWhiteSpace(busEndpoint) ? "virtual://i2c-1" : busEndpoint.Trim();
    }

    public string BusEndpoint { get; }
    public HardwareEvidenceSource EvidenceSource => HardwareEvidenceSource.VirtualTransport;
    public bool IsOpen => _isOpen;

    public void SetRegister(byte deviceAddress, byte registerAddress, params byte[] data)
    {
        _registers[(deviceAddress, registerAddress)] = data.ToArray();
    }

    public void EnqueueCommandResponse(byte deviceAddress, byte commandByte, params byte[] response)
    {
        var q = _commandResponses.GetOrAdd((deviceAddress, commandByte), _ => new Queue<byte[]>());
        lock (q)
            q.Enqueue(response.ToArray());
    }

    public ValueTask OpenAsync(CancellationToken ct = default)
    {
        _isOpen = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken ct = default)
    {
        _isOpen = false;
        return ValueTask.CompletedTask;
    }

    public ValueTask WriteBytesAsync(byte deviceAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (!_isOpen) throw new InvalidOperationException("Virtual I2C bus is not open.");
        var span = data.Span;
        _lastDeviceAddress = deviceAddress;
        if (span.Length >= 1)
            _lastWrittenCommand = span[0];
        if (span.Length >= 2)
            _registers[(deviceAddress, span[0])] = span.Slice(1).ToArray();
        return ValueTask.CompletedTask;
    }

    public ValueTask ReadBytesAsync(byte deviceAddress, Memory<byte> buffer, CancellationToken ct = default)
    {
        if (!_isOpen) throw new InvalidOperationException("Virtual I2C bus is not open.");
        byte cmd = deviceAddress == _lastDeviceAddress ? _lastWrittenCommand : (byte)0;

        if (_commandResponses.TryGetValue((deviceAddress, cmd), out var q))
        {
            byte[]? next = null;
            lock (q)
            {
                if (q.Count > 0)
                    next = q.Count == 1 ? q.Peek() : q.Dequeue();
            }
            if (next is not null)
            {
                next.AsSpan(0, Math.Min(next.Length, buffer.Length)).CopyTo(buffer.Span);
                return ValueTask.CompletedTask;
            }
        }

        if (_registers.TryGetValue((deviceAddress, cmd), out var regBytes))
        {
            regBytes.AsSpan(0, Math.Min(regBytes.Length, buffer.Length)).CopyTo(buffer.Span);
            return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException($"VIRTUAL_I2C_NACK: No mock response/register for addr=0x{deviceAddress:X2}, cmd=0x{cmd:X2}.");
    }

    public async ValueTask WriteReadAsync(byte deviceAddress, ReadOnlyMemory<byte> writeData, Memory<byte> readBuffer, CancellationToken ct = default)
    {
        await WriteBytesAsync(deviceAddress, writeData, ct).ConfigureAwait(false);
        await ReadBytesAsync(deviceAddress, readBuffer, ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _isOpen = false;
        return ValueTask.CompletedTask;
    }
}
