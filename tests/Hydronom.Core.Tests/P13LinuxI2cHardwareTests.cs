using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Bus;
using Hydronom.Core.Sensors.Hardware.Depth;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13 Section 14: Verifies LinuxI2cRegisterBus operator approval guard, path validation,
/// honest provenance (VirtualTransport when emulated, NEVER PhysicalSensor), and real MS5837 PROM/ADC reads
/// over an emulated Linux /dev/i2c-1 stream (cross-platform on Windows x64 and Linux x64/ARM64).
/// </summary>
public sealed class P13LinuxI2cHardwareTests
{
    [Fact]
    public async Task LinuxI2cRegisterBus_RejectsWithoutOperatorApproval_AndRejectsUnsafePaths()
    {
        // 1. Default ExplicitOperatorDeviceApproval=false MUST refuse to open!
        await using var unapproved = new LinuxI2cRegisterBus(new LinuxI2cBusOptions
        {
            DevicePath = "/dev/i2c-1",
            ExplicitOperatorDeviceApproval = false
        }, new EmulatedMs5837I2cEndpoint());

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => unapproved.OpenAsync().AsTask());
        Assert.Contains("OPERATOR_DEVICE_APPROVAL_REQUIRED", ex.Message);
        Assert.False(unapproved.IsOpen);

        // 2. Path traversal / non-i2c device path MUST be rejected even with approval!
        await using var badPath = new LinuxI2cRegisterBus(new LinuxI2cBusOptions
        {
            DevicePath = "/etc/passwd",
            ExplicitOperatorDeviceApproval = true
        }, new EmulatedMs5837I2cEndpoint());

        await Assert.ThrowsAsync<ArgumentException>(() => badPath.OpenAsync().AsTask());
    }

    [Fact]
    public async Task LinuxI2cRegisterBus_WithEmulatedEndpoint_PreservesVirtualProvenance_AndReadsMs5837()
    {
        var emulated = new EmulatedMs5837I2cEndpoint();
        await using var bus = new LinuxI2cRegisterBus(new LinuxI2cBusOptions
        {
            DevicePath = "/dev/i2c-1",
            ExplicitOperatorDeviceApproval = true
        }, emulated);

        // CRITICAL PROVENANCE CHECK: Emulated endpoint MUST report VirtualTransport, NEVER PhysicalSensor!
        Assert.Equal(HardwareEvidenceSource.VirtualTransport, bus.EvidenceSource);
        Assert.False(HardwareEvidenceSourceGuards.CountsAsPhysicalDeviceEvidence(bus.EvidenceSource));

        await bus.OpenAsync();
        Assert.True(bus.IsOpen);

        // Read all 7 MS5837 PROM words via standard II2cRegisterBus WriteReadAsync and verify CRC-4!
        ushort[] promWords = new ushort[7];
        var rx = new byte[2];
        for (int i = 0; i < 7; i++)
        {
            byte cmd = (byte)(Ms5837ProtocolCodec.CmdPromReadBase + (i * 2));
            await bus.WriteReadAsync(Ms5837ProtocolCodec.DefaultI2cAddress, new[] { cmd }, rx);
            promWords[i] = (ushort)((rx[0] << 8) | rx[1]);
        }

        byte expectedCrc = (byte)((promWords[0] >> 12) & 0x0F);
        byte computedCrc = Ms5837ProtocolCodec.ComputePromCrc4(promWords);
        Assert.Equal(expectedCrc, computedCrc);

        // Clean close & safe disposal
        await bus.CloseAsync();
        Assert.False(bus.IsOpen);

        // Physical bus without emulator correctly declares PhysicalSensor provenance (without opening on Windows)
        await using var physicalDescriptorOnly = new LinuxI2cRegisterBus(new LinuxI2cBusOptions
        {
            DevicePath = "/dev/i2c-1",
            ExplicitOperatorDeviceApproval = false
        });
        Assert.Equal(HardwareEvidenceSource.PhysicalSensor, physicalDescriptorOnly.EvidenceSource);
    }

    private sealed class EmulatedMs5837I2cEndpoint : ILinuxI2cEmulatedEndpoint
    {
        private readonly Dictionary<byte, byte[]> _promResponses = new();
        private byte _lastCmd;

        public EmulatedMs5837I2cEndpoint()
        {
            // Valid MS5837-30BA calibration PROM with computed datasheet CRC-4
            ushort[] words = { 0x0000, 34982, 36352, 20328, 22354, 26646, 26146 };
            byte crc = Ms5837ProtocolCodec.ComputePromCrc4(words);
            words[0] = (ushort)(crc << 12);
            for (int i = 0; i < 7; i++)
            {
                byte cmd = (byte)(Ms5837ProtocolCodec.CmdPromReadBase + (i * 2));
                _promResponses[cmd] = new[] { (byte)(words[i] >> 8), (byte)(words[i] & 0xFF) };
            }
        }

        public ValueTask OpenAsync(string devicePath, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask CloseAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public ValueTask WriteAsync(byte deviceAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            if (data.Length > 0) _lastCmd = data.Span[0];
            return ValueTask.CompletedTask;
        }

        public ValueTask ReadAsync(byte deviceAddress, Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_promResponses.TryGetValue(_lastCmd, out var bytes))
            {
                bytes.AsSpan(0, Math.Min(bytes.Length, buffer.Length)).CopyTo(buffer.Span);
                return ValueTask.CompletedTask;
            }
            throw new InvalidOperationException($"Emulated I2C NACK for cmd 0x{_lastCmd:X2}");
        }
    }
}
