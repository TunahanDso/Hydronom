using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Sensors.Hardware;

/// <summary>
/// Platform-independent asynchronous byte-stream transport shared identically across:
/// - L2 recorded file captures (<see cref="RecordedFileByteStreamTransport"/>)
/// - L3 virtual serial pipes (<see cref="InMemoryVirtualSerialTransport"/>)
/// - L4 physical OS serial ports (<see cref="OsSerialPortByteStreamTransport"/>)
///
/// The exact same GNSS and IMU driver code consumes this interface without knowing or
/// branching on whether bytes came from a capture file, virtual serial port, or physical UART.
/// </summary>
public interface IByteStreamTransport : IAsyncDisposable
{
    string Endpoint { get; }
    SensorConnectionType ConnectionType { get; }
    HardwareDataProvenance TransportProvenance { get; }
    HardwareVerificationLevel VerificationLevel { get; }
    int? BaudRate { get; }
    bool IsOpen { get; }
    long BytesRead { get; }
    long BytesWritten { get; }
    long ReconnectCount { get; }

    ValueTask OpenAsync(CancellationToken cancellationToken = default);
    ValueTask CloseAsync(CancellationToken cancellationToken = default);
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);
}

/// <summary>
/// L3 Virtual Serial Transport: deterministic in-memory byte queue supporting chunked reads,
/// disconnect/reconnect injection, and byte corruption tests with zero physical port access.
/// </summary>
public sealed class InMemoryVirtualSerialTransport : IByteStreamTransport
{
    private readonly ConcurrentQueue<byte[]> _rxChunks = new();
    private readonly ConcurrentQueue<byte[]> _txChunks = new();
    private readonly SemaphoreSlim _rxSignal = new(0);
    private byte[]? _currentChunk;
    private int _currentOffset;
    private bool _isOpen;
    private bool _hasOpenedOnce;
    private bool _eofReached;
    private bool _disconnectInjected;
    private long _bytesRead;
    private long _bytesWritten;
    private long _reconnectCount;

    public InMemoryVirtualSerialTransport(
        string endpoint = "virtual://ttyV0",
        int baudRate = 115200,
        SensorConnectionType connectionType = SensorConnectionType.UsbSerial,
        HardwareDataProvenance provenance = HardwareDataProvenance.Replay)
    {
        if (provenance == HardwareDataProvenance.Physical)
            throw new InvalidOperationException("PROVENANCE_VIOLATION: InMemoryVirtualSerialTransport cannot claim Physical hardware provenance.");

        Endpoint = string.IsNullOrWhiteSpace(endpoint) ? "virtual://ttyV0" : endpoint.Trim();
        BaudRate = baudRate > 0 ? baudRate : 115200;
        ConnectionType = connectionType;
        TransportProvenance = provenance;
    }

    public string Endpoint { get; }
    public SensorConnectionType ConnectionType { get; }
    public HardwareDataProvenance TransportProvenance { get; }
    public HardwareVerificationLevel VerificationLevel => HardwareVerificationLevel.L3_VirtualTransport;
    public int? BaudRate { get; }
    public bool IsOpen => _isOpen && !_disconnectInjected;
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public long BytesWritten => Interlocked.Read(ref _bytesWritten);
    public long ReconnectCount => Interlocked.Read(ref _reconnectCount);

    public void EnqueueIncoming(ReadOnlySpan<byte> bytes, int maxChunkSize = 0)
    {
        if (bytes.Length == 0)
            return;

        if (maxChunkSize <= 0 || maxChunkSize >= bytes.Length)
        {
            _rxChunks.Enqueue(bytes.ToArray());
            _rxSignal.Release();
            return;
        }

        int offset = 0;
        while (offset < bytes.Length)
        {
            int len = Math.Min(maxChunkSize, bytes.Length - offset);
            _rxChunks.Enqueue(bytes.Slice(offset, len).ToArray());
            _rxSignal.Release();
            offset += len;
        }
    }

    public void SignalEndOfStream()
    {
        _eofReached = true;
        _rxSignal.Release();
    }

    public void InjectDisconnect()
    {
        _disconnectInjected = true;
        _isOpen = false;
        _rxSignal.Release();
    }

    public void RestoreLinkForReconnect()
    {
        _disconnectInjected = false;
    }

    public bool TryDequeueWritten(out byte[] data) => _txChunks.TryDequeue(out data!);

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disconnectInjected)
            throw new IOException($"Virtual serial endpoint '{Endpoint}' is disconnected.");

        if (_hasOpenedOnce && !_isOpen)
            Interlocked.Increment(ref _reconnectCount);

        _hasOpenedOnce = true;
        _isOpen = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        _isOpen = false;
        return ValueTask.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_isOpen || _disconnectInjected)
            throw new IOException($"Virtual serial endpoint '{Endpoint}' is closed or disconnected.");
        if (buffer.Length == 0)
            return 0;

        while (true)
        {
            if (_currentChunk is not null && _currentOffset < _currentChunk.Length)
            {
                int avail = _currentChunk.Length - _currentOffset;
                int copy = Math.Min(avail, buffer.Length);
                _currentChunk.AsSpan(_currentOffset, copy).CopyTo(buffer.Span);
                _currentOffset += copy;
                if (_currentOffset >= _currentChunk.Length)
                {
                    _currentChunk = null;
                    _currentOffset = 0;
                }
                Interlocked.Add(ref _bytesRead, copy);
                return copy;
            }

            if (_rxChunks.TryDequeue(out var next))
            {
                _currentChunk = next;
                _currentOffset = 0;
                continue;
            }

            if (_disconnectInjected)
                throw new IOException($"Virtual serial endpoint '{Endpoint}' disconnected mid-stream.");

            if (_eofReached)
                return 0;

            await _rxSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_isOpen || _disconnectInjected)
            throw new IOException($"Virtual serial endpoint '{Endpoint}' is not open.");

        _txChunks.Enqueue(data.ToArray());
        Interlocked.Add(ref _bytesWritten, data.Length);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _isOpen = false;
        _rxSignal.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// L2 Recorded Capture File Transport: streams raw captured sensor bytes (NMEA 0183 logs,
/// binary IMU captures, etc.) through the exact same hardware drivers with Replay provenance.
/// </summary>
public sealed class RecordedFileByteStreamTransport : IByteStreamTransport
{
    private readonly string _filePath;
    private readonly int _chunkSize;
    private FileStream? _stream;
    private long _bytesRead;
    private long _reconnectCount;
    private bool _hasOpenedOnce;

    public RecordedFileByteStreamTransport(string filePath, int chunkSize = 256, int? nominalBaudRate = 115200)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Capture file path is required.", nameof(filePath));
        _filePath = Path.GetFullPath(filePath);
        _chunkSize = Math.Clamp(chunkSize, 16, 65536);
        BaudRate = nominalBaudRate;
    }

    public string Endpoint => _filePath;
    public SensorConnectionType ConnectionType => SensorConnectionType.FileReplay;
    public HardwareDataProvenance TransportProvenance => HardwareDataProvenance.Replay;
    public HardwareVerificationLevel VerificationLevel => HardwareVerificationLevel.L2_RecordedData;
    public int? BaudRate { get; }
    public bool IsOpen => _stream is not null;
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public long BytesWritten => 0;
    public long ReconnectCount => Interlocked.Read(ref _reconnectCount);

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_filePath))
            throw new FileNotFoundException($"Sensor capture file not found: '{_filePath}'.", _filePath);

        if (_hasOpenedOnce && _stream is null)
            Interlocked.Increment(ref _reconnectCount);

        _stream?.Dispose();
        _stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: _chunkSize, useAsync: true);
        _hasOpenedOnce = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        _stream?.Dispose();
        _stream = null;
        return ValueTask.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_stream is null)
            throw new IOException($"Capture stream '{_filePath}' is not open.");

        int limit = Math.Min(buffer.Length, _chunkSize);
        int read = await _stream.ReadAsync(buffer.Slice(0, limit), cancellationToken).ConfigureAwait(false);
        if (read > 0)
            Interlocked.Add(ref _bytesRead, read);
        return read;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("RecordedFileByteStreamTransport is strictly read-only.");

    public ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _stream = null;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// L4 Physical OS Serial Port Transport (in Hydronom.Core, keeping Hydronom.Runtime free of System.IO.Ports).
///
/// SAFETY INVARIANT (P10 Section 10):
/// Never auto-scans or opens arbitrary physical ports. Opening requires explicit
/// <see cref="ExplicitOperatorPortApproval"/> = true and a user-specified port name.
/// </summary>
public sealed class OsSerialPortByteStreamTransport : IByteStreamTransport
{
    private readonly string _portName;
    private readonly int _baudRate;
    private readonly Parity _parity;
    private readonly int _dataBits;
    private readonly StopBits _stopBits;
    private readonly int _readTimeoutMs;
    private readonly bool _explicitOperatorPortApproval;
    private SerialPort? _port;
    private long _bytesRead;
    private long _bytesWritten;
    private long _reconnectCount;
    private bool _hasOpenedOnce;

    public OsSerialPortByteStreamTransport(
        string portName,
        int baudRate,
        bool explicitOperatorPortApproval,
        Parity parity = Parity.None,
        int dataBits = 8,
        StopBits stopBits = StopBits.One,
        int readTimeoutMs = 500,
        SensorConnectionType connectionType = SensorConnectionType.UsbSerial)
    {
        if (string.IsNullOrWhiteSpace(portName))
            throw new ArgumentException("Serial port name is required.", nameof(portName));
        if (baudRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(baudRate), "Baud rate must be positive.");

        _portName = portName.Trim();
        _baudRate = baudRate;
        _explicitOperatorPortApproval = explicitOperatorPortApproval;
        _parity = parity;
        _dataBits = dataBits;
        _stopBits = stopBits;
        _readTimeoutMs = Math.Clamp(readTimeoutMs, 50, 10_000);
        ConnectionType = connectionType;
    }

    public string Endpoint => _portName;
    public SensorConnectionType ConnectionType { get; }
    public HardwareDataProvenance TransportProvenance => HardwareDataProvenance.Physical;
    public HardwareVerificationLevel VerificationLevel => HardwareVerificationLevel.L4_PhysicalSensorBench;
    public int? BaudRate => _baudRate;
    public bool IsOpen => _port?.IsOpen == true;
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public long BytesWritten => Interlocked.Read(ref _bytesWritten);
    public long ReconnectCount => Interlocked.Read(ref _reconnectCount);

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_explicitOperatorPortApproval)
        {
            throw new InvalidOperationException(
                $"PHYSICAL_PORT_APPROVAL_REQUIRED: Refusing to open physical serial port '{_portName}' without explicit operator approval.");
        }

        if (_port?.IsOpen == true)
            return ValueTask.CompletedTask;

        if (_hasOpenedOnce)
            Interlocked.Increment(ref _reconnectCount);

        _port?.Dispose();
        _port = new SerialPort(_portName, _baudRate, _parity, _dataBits, _stopBits)
        {
            ReadTimeout = _readTimeoutMs,
            WriteTimeout = _readTimeoutMs
        };
        _port.Open();
        _hasOpenedOnce = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_port is not null)
        {
            try
            {
                if (_port.IsOpen) _port.Close();
            }
            finally
            {
                _port.Dispose();
                _port = null;
            }
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_port is null || !_port.IsOpen)
            throw new IOException($"Physical serial port '{_portName}' is not open.");

        int read = await _port.BaseStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read > 0)
            Interlocked.Add(ref _bytesRead, read);
        return read;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (_port is null || !_port.IsOpen)
            throw new IOException($"Physical serial port '{_portName}' is not open.");

        await _port.BaseStream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _bytesWritten, data.Length);
    }

    public ValueTask DisposeAsync() => CloseAsync();
}
