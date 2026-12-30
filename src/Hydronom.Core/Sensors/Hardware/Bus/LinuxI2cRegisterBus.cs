using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Hydronom.Core.Sensors.Hardware.Bus;

public sealed record LinuxI2cBusOptions
{
    public string DevicePath { get; init; } = "/dev/i2c-1";

    /// <summary>
    /// Safety boundary (P13 Section 14): MUST be explicitly set true by an operator before opening
    /// any Linux /dev/i2c-* bus device. Automated tests without approval are strictly rejected.
    /// </summary>
    public bool ExplicitOperatorDeviceApproval { get; init; } = false;

    public int MaxTransferBytes { get; init; } = 64;
}

/// <summary>
/// Injectable virtual/emulated I2C backend allowing cross-platform CI verification of
/// <see cref="LinuxI2cRegisterBus"/> on Windows x64 and Linux x64 without opening kernel I2C devices.
/// </summary>
public interface ILinuxI2cEmulatedEndpoint : IAsyncDisposable
{
    ValueTask OpenAsync(string devicePath, CancellationToken ct = default);
    ValueTask CloseAsync(CancellationToken ct = default);
    ValueTask WriteAsync(byte deviceAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    ValueTask ReadAsync(byte deviceAddress, Memory<byte> buffer, CancellationToken ct = default);
}

/// <summary>
/// P13 Section 14: Production Linux I2C (/dev/i2c-*) bus adapter implementing <see cref="II2cRegisterBus"/>
/// for Raspberry Pi 5, NVIDIA Jetson Orin Nano, Linux ARM64, and Intel N200 targets while compiling
/// cleanly on Windows x64 and Linux x64.
///
/// Safety &amp; Provenance guarantees:
/// - Refuses to open without ExplicitOperatorDeviceApproval = true.
/// - Strictly validates device path matches ^/dev/i2c-[0-9]+$.
/// - Uses Linux ioctl(I2C_SLAVE = 0x0703) + read/write when running against a real kernel device
///   (EvidenceSource = PhysicalSensor).
/// - When verified via an injected emulated endpoint, strictly reports EvidenceSource = VirtualTransport
///   and NEVER claims physical sensor provenance.
/// </summary>
public sealed class LinuxI2cRegisterBus : II2cRegisterBus
{
    private const ulong LinuxI2cSlaveIoctl = 0x0703;
    private static readonly Regex ValidLinuxI2cPath = new("^/dev/i2c-[0-9]{1,3}$", RegexOptions.Compiled);

    private readonly LinuxI2cBusOptions _options;
    private readonly ILinuxI2cEmulatedEndpoint? _emulated;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private FileStream? _deviceStream;
    private byte? _activeSlaveAddress;
    private bool _isOpen;

    public LinuxI2cRegisterBus(
        LinuxI2cBusOptions options,
        ILinuxI2cEmulatedEndpoint? emulatedEndpoint = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _emulated = emulatedEndpoint;
    }

    public string BusEndpoint => _options.DevicePath;

    public HardwareEvidenceSource EvidenceSource =>
        _emulated is not null
            ? HardwareEvidenceSource.VirtualTransport
            : HardwareEvidenceSource.PhysicalSensor;

    public bool IsOpen => _isOpen;

    public async ValueTask OpenAsync(CancellationToken ct = default)
    {
        if (!_options.ExplicitOperatorDeviceApproval)
        {
            throw new UnauthorizedAccessException(
                $"OPERATOR_DEVICE_APPROVAL_REQUIRED: Refusing to open '{_options.DevicePath}' without explicit operator approval.");
        }

        if (string.IsNullOrWhiteSpace(_options.DevicePath) || !ValidLinuxI2cPath.IsMatch(_options.DevicePath.Trim()))
        {
            throw new ArgumentException(
                $"INVALID_LINUX_I2C_PATH: DevicePath '{_options.DevicePath}' must match '/dev/i2c-<N>'.");
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_isOpen) return;

            if (_emulated is not null)
            {
                await _emulated.OpenAsync(_options.DevicePath.Trim(), ct).ConfigureAwait(false);
                _isOpen = true;
                return;
            }

            if (!OperatingSystem.IsLinux())
            {
                throw new PlatformNotSupportedException(
                    $"LINUX_I2C_HOST_REQUIRED: Direct kernel access to '{_options.DevicePath}' requires Linux (Raspberry Pi 5 / Jetson Orin / Linux x64/ARM64).");
            }

            _deviceStream = new FileStream(
                _options.DevicePath.Trim(),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite,
                bufferSize: 1,
                useAsync: false);
            _activeSlaveAddress = null;
            _isOpen = true;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async ValueTask CloseAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_isOpen) return;
            if (_emulated is not null)
                await _emulated.CloseAsync(ct).ConfigureAwait(false);
            if (_deviceStream is not null)
            {
                await _deviceStream.DisposeAsync().ConfigureAwait(false);
                _deviceStream = null;
            }
            _activeSlaveAddress = null;
            _isOpen = false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async ValueTask WriteBytesAsync(byte deviceAddress, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ValidateTransfer(deviceAddress, data.Length);
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureOpen();
            if (_emulated is not null)
            {
                await _emulated.WriteAsync(deviceAddress, data, ct).ConfigureAwait(false);
                return;
            }

            SelectLinuxSlaveAddressLocked(deviceAddress);
            await _deviceStream!.WriteAsync(data, ct).ConfigureAwait(false);
            await _deviceStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async ValueTask ReadBytesAsync(byte deviceAddress, Memory<byte> buffer, CancellationToken ct = default)
    {
        ValidateTransfer(deviceAddress, buffer.Length);
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureOpen();
            if (_emulated is not null)
            {
                await _emulated.ReadAsync(deviceAddress, buffer, ct).ConfigureAwait(false);
                return;
            }

            SelectLinuxSlaveAddressLocked(deviceAddress);
            int total = 0;
            while (total < buffer.Length)
            {
                int n = await _deviceStream!.ReadAsync(buffer.Slice(total), ct).ConfigureAwait(false);
                if (n <= 0)
                    throw new IOException($"LINUX_I2C_SHORT_READ: Expected {buffer.Length} bytes from 0x{deviceAddress:X2}, read {total}.");
                total += n;
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async ValueTask WriteReadAsync(byte deviceAddress, ReadOnlyMemory<byte> writeData, Memory<byte> readBuffer, CancellationToken ct = default)
    {
        await WriteBytesAsync(deviceAddress, writeData, ct).ConfigureAwait(false);
        await ReadBytesAsync(deviceAddress, readBuffer, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        if (_emulated is not null)
            await _emulated.DisposeAsync().ConfigureAwait(false);
        _ioLock.Dispose();
    }

    private void EnsureOpen()
    {
        if (!_isOpen)
            throw new InvalidOperationException($"Linux I2C bus '{_options.DevicePath}' is not open.");
    }

    private void ValidateTransfer(byte deviceAddress, int length)
    {
        if (deviceAddress < 0x03 || deviceAddress > 0x77)
            throw new ArgumentOutOfRangeException(nameof(deviceAddress), $"Invalid 7-bit I2C address: 0x{deviceAddress:X2}.");
        if (length <= 0 || length > _options.MaxTransferBytes)
            throw new ArgumentOutOfRangeException(nameof(length), $"Transfer length {length} exceeds [1..{_options.MaxTransferBytes}].");
    }

    private void SelectLinuxSlaveAddressLocked(byte deviceAddress)
    {
        if (_activeSlaveAddress == deviceAddress) return;
        int fd = (int)_deviceStream!.SafeFileHandle.DangerousGetHandle();
        int rc = NativeLinuxIoctl(fd, LinuxI2cSlaveIoctl, (IntPtr)deviceAddress);
        if (rc < 0)
        {
            int errno = Marshal.GetLastWin32Error();
            throw new IOException($"LINUX_I2C_IOCTL_FAILED: I2C_SLAVE 0x{deviceAddress:X2} failed with errno={errno}.");
        }
        _activeSlaveAddress = deviceAddress;
    }

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int NativeLinuxIoctl(int fd, ulong request, IntPtr arg);
}
