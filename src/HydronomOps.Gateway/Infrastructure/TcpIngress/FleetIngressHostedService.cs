using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text.Json;
using Hydronom.Contracts;
using HydronomOps.Gateway.Configuration;
using HydronomOps.Gateway.Contracts.Common;
using HydronomOps.Gateway.Infrastructure.Broadcast;
using HydronomOps.Gateway.Services.State;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Infrastructure.TcpIngress;

/// <summary>Reads the state of a joint operation and passes it on to the clients. It only listens; no command goes back this way.</summary>
public sealed class FleetIngressHostedService(IOptions<FleetTcpOptions> options, GatewayFleetStore store, GatewayBroadcastService broadcast, ILogger<FleetIngressHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        if (!o.Enabled) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(o.Host, o.Port, stop);
                store.SetConnected(true);
                logger.LogInformation("Fleet source {Host}:{Port} connected", o.Host, o.Port);
                await ReadAsync(client.GetStream(), stop);
            }
            catch (Exception e) when (e is SocketException or IOException or InvalidDataException) { logger.LogDebug(e, "Fleet source not available"); }
            catch (OperationCanceledException) { break; }
            finally { store.SetConnected(false); }
            try { await Task.Delay(Math.Max(100, o.ReconnectDelayMs), stop); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReadAsync(Stream stream, CancellationToken stop)
    {
        var reader = PipeReader.Create(stream);
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(stop);
                var buffer = read.Buffer;
                while (buffer.PositionOf((byte)'\n') is { } end)
                {
                    await AcceptAsync(buffer.Slice(0, end), stop);
                    buffer = buffer.Slice(buffer.GetPosition(1, end));
                }
                if (buffer.Length > FleetStatusV1.MaxLineBytes) throw new InvalidDataException("A line of the fleet source is too long");
                reader.AdvanceTo(buffer.Start, buffer.End);
                if (read.IsCompleted) return;
            }
        }
        finally { await reader.CompleteAsync(); }
    }

    private async Task AcceptAsync(ReadOnlySequence<byte> line, CancellationToken stop)
    {
        FleetStatusV1? status;
        try { status = JsonSerializer.Deserialize<FleetStatusV1>(line.ToArray()); }
        catch (JsonException) { store.Reject(); return; }
        if (!store.TryAccept(status, DateTimeOffset.UtcNow)) return;
        await broadcast.BroadcastAsync(new GatewayEnvelope { Type = GatewayMessageType.FleetState, TimestampUtc = DateTime.UtcNow, VehicleId = "fleet", Payload = status }, stop);
    }
}
