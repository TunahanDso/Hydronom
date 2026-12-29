using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HydronomOps.Gateway.Configuration;

namespace HydronomOps.Gateway.Infrastructure.TcpIngress;

/// <summary>
/// P07-03 / P07-11: Connects to a Runtime TCP telemetry endpoint and reads bounded NDJSON lines.
/// Supports both primary single-Runtime config and per-vehicle multi-Runtime endpoints,
/// configurable MaxFrameBytes, TLS-outside-loopback enforcement, structured error logging,
/// and explicit transport error counters (zero silent catch swallowing).
/// </summary>
public sealed class RuntimeTcpClientService : IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly int _connectTimeoutMs;
    private readonly int _maxFrameBytes;
    private readonly bool _useTls;
    private readonly string? _tlsTargetHost;
    private readonly bool _requireTlsOutsideLoopback;
    private readonly ILogger<RuntimeTcpClientService> _logger;

    private TcpClient? _client;
    private Stream? _stream;

    private readonly byte[] _readBuffer;
    private readonly List<byte> _lineBuffer = new(16384);
    private long _transportErrorCount;
    private long _droppedOversizedFrameCount;

    public long TransportErrorCount => Interlocked.Read(ref _transportErrorCount);
    public long DroppedOversizedFrameCount => Interlocked.Read(ref _droppedOversizedFrameCount);
    public string EndpointLabel => $"{_host}:{_port}";

    public RuntimeTcpClientService(
        IOptions<RuntimeTcpOptions> options,
        ILogger<RuntimeTcpClientService> logger)
        : this(
            options?.Value ?? throw new ArgumentNullException(nameof(options)),
            logger)
    {
    }

    public RuntimeTcpClientService(
        RuntimeTcpOptions options,
        ILogger<RuntimeTcpClientService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _host = options.Host;
        _port = options.Port;
        _connectTimeoutMs = options.ConnectTimeoutMs;
        _maxFrameBytes = Math.Clamp(options.MaxFrameBytes, 1024, 16 * 1024 * 1024);
        _useTls = options.UseTls;
        _tlsTargetHost = options.TlsTargetHost;
        _requireTlsOutsideLoopback = options.RequireTlsOutsideLoopback;
        _readBuffer = new byte[Math.Clamp(options.BufferSize, 1024, 65536)];
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public RuntimeTcpClientService(
        RuntimeTcpEndpointOptions endpoint,
        int connectTimeoutMs,
        int bufferSize,
        ILogger<RuntimeTcpClientService> logger)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _host = endpoint.Host;
        _port = endpoint.Port;
        _connectTimeoutMs = connectTimeoutMs;
        _maxFrameBytes = Math.Clamp(endpoint.MaxFrameBytes, 1024, 16 * 1024 * 1024);
        _useTls = endpoint.UseTls;
        _tlsTargetHost = endpoint.TlsTargetHost;
        _requireTlsOutsideLoopback = endpoint.RequireTlsOutsideLoopback;
        _readBuffer = new byte[Math.Clamp(bufferSize, 1024, 65536)];
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsConnected => _client?.Connected == true && _stream is not null;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected)
            return;

        ValidateSecurity();
        await DisconnectAsync(cancellationToken).ConfigureAwait(false);

        var client = new TcpClient { NoDelay = true };

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (_connectTimeoutMs > 0)
                timeoutCts.CancelAfter(_connectTimeoutMs);

            _logger.LogInformation("Opening Runtime TCP connection. Host={Host}, Port={Port}", _host, _port);

            await client.ConnectAsync(_host, _port, timeoutCts.Token).ConfigureAwait(false);

            Stream activeStream = client.GetStream();
            activeStream.ReadTimeout = Timeout.Infinite;
            activeStream.WriteTimeout = Timeout.Infinite;

            if (_useTls)
            {
                var ssl = new SslStream(activeStream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions
                    {
                        TargetHost = string.IsNullOrWhiteSpace(_tlsTargetHost) ? _host : _tlsTargetHost
                    },
                    timeoutCts.Token).ConfigureAwait(false);
                activeStream = ssl;
            }

            _client = client;
            _stream = activeStream;
            _lineBuffer.Clear();

            _logger.LogInformation("Runtime TCP connection established. Host={Host}, Port={Port}", _host, _port);
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
                Interlocked.Increment(ref _transportErrorCount);

            try
            {
                client.Dispose();
            }
            catch (Exception disposeEx)
            {
                Interlocked.Increment(ref _transportErrorCount);
                _logger.LogWarning(disposeEx, "Error disposing failed TcpClient for {Endpoint}", EndpointLabel);
            }

            throw;
        }
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        if (_stream is null)
            throw new InvalidOperationException("TCP stream is not connected. Call ConnectAsync first.");

        while (true)
        {
            if (TryExtractLineFromBuffer(out var bufferedLine))
                return bufferedLine;

            int bytesRead;
            try
            {
                bytesRead = await _stream.ReadAsync(_readBuffer.AsMemory(0, _readBuffer.Length), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (IOException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                Interlocked.Increment(ref _transportErrorCount);
                _logger.LogWarning(ex, "Runtime TCP read failed on {Endpoint}", EndpointLabel);
                throw;
            }

            if (bytesRead == 0)
            {
                if (_lineBuffer.Count > 0)
                {
                    int droppedLen = _lineBuffer.Count;
                    _lineBuffer.Clear();
                    _logger.LogWarning(
                        "Discarded incomplete NDJSON frame on disconnect. Endpoint={Endpoint}, Bytes={Bytes}",
                        EndpointLabel,
                        droppedLen);
                }

                return null;
            }

            AppendBytes(_readBuffer, bytesRead);
        }
    }

    public async Task SendLineAsync(string line, CancellationToken cancellationToken = default)
    {
        if (_stream is null)
            throw new InvalidOperationException("TCP stream is not connected. Call ConnectAsync first.");

        var normalized = NormalizeNdjsonLine(line);
        var bytes = Encoding.UTF8.GetBytes(normalized);

        await _stream.WriteAsync(bytes.AsMemory(0, bytes.Length), cancellationToken).ConfigureAwait(false);
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        _lineBuffer.Clear();

        if (_stream is not null)
        {
            try
            {
                _stream.Dispose();
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                _logger.LogWarning(ex, "Error disposing Runtime TCP stream for {Endpoint}", EndpointLabel);
            }
        }

        if (_client is not null)
        {
            try
            {
                _client.Close();
                _client.Dispose();
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                _logger.LogWarning(ex, "Error closing Runtime TcpClient for {Endpoint}", EndpointLabel);
            }
        }

        _stream = null;
        _client = null;

        return Task.CompletedTask;
    }

    private void ValidateSecurity()
    {
        if (_requireTlsOutsideLoopback && !RuntimeTcpOptions.IsLoopbackHost(_host) && !_useTls)
        {
            throw new InvalidOperationException(
                $"TLS_REQUIRED_OUTSIDE_LOOPBACK: RuntimeTcp host '{_host}' requires UseTls=true when RequireTlsOutsideLoopback is enabled.");
        }
    }

    private void AppendBytes(byte[] buffer, int count)
    {
        if (count <= 0)
            return;

        if (_lineBuffer.Count + count > _maxFrameBytes)
        {
            _lineBuffer.Clear();
            Interlocked.Increment(ref _droppedOversizedFrameCount);
            throw new InvalidDataException(
                $"NDJSON frame exceeded MaxFrameBytes ({_maxFrameBytes} bytes) on {EndpointLabel}.");
        }

        for (var i = 0; i < count; i++)
            _lineBuffer.Add(buffer[i]);
    }

    private bool TryExtractLineFromBuffer(out string? line)
    {
        for (var i = 0; i < _lineBuffer.Count; i++)
        {
            if (_lineBuffer[i] != (byte)'\n')
                continue;

            var length = i;
            if (length > 0 && _lineBuffer[length - 1] == (byte)'\r')
                length--;

            var lineBytes = _lineBuffer.GetRange(0, length).ToArray();
            _lineBuffer.RemoveRange(0, i + 1);

            var decoded = Encoding.UTF8.GetString(lineBytes).Trim();
            if (string.IsNullOrWhiteSpace(decoded))
                return TryExtractLineFromBuffer(out line);

            line = decoded;
            return true;
        }

        line = null;
        return false;
    }

    private static string NormalizeNdjsonLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return "\n";

        line = line.Replace("\r", string.Empty);
        line = line.Replace("\n", "\\n");
        if (!line.EndsWith("\n", StringComparison.Ordinal))
            line += "\n";

        return line;
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
