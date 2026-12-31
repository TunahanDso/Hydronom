using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Hydronom.Contracts;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Security;

public sealed record RateLimitDecision(
    bool Allowed,
    bool EmergencyBypassApplied,
    string ReasonCode,
    int? RetryAfterSeconds = null);

public interface IGatewayCommandRateLimiter
{
    RateLimitDecision CheckAndConsume(
        string clientKey,
        string operatorId,
        string vehicleId,
        OperatorCommandKindV1 commandKind,
        DateTime nowUtc);
}

/// <summary>
/// P07-08: Per-client, per-operator, and per-vehicle sliding-window command rate limiter.
///
/// SAFETY INVARIANT:
/// <see cref="OperatorCommandKindV1.EmergencyStop"/> ALWAYS bypasses rate limits and queues
/// unconditionally so an operator can never be locked out of stopping a vehicle.
/// </summary>
public sealed class GatewayCommandRateLimiter : IGatewayCommandRateLimiter
{
    private readonly IOptionsMonitor<GatewayAuthOptions> _options;
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _clientBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _operatorBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _vehicleBuckets = new(StringComparer.Ordinal);

    public GatewayCommandRateLimiter(IOptionsMonitor<GatewayAuthOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public RateLimitDecision CheckAndConsume(
        string clientKey,
        string operatorId,
        string vehicleId,
        OperatorCommandKindV1 commandKind,
        DateTime nowUtc)
    {
        // NON-NEGOTIABLE SAFETY RULE: EmergencyStop is NEVER blocked by rate limiting or queues.
        if (commandKind == OperatorCommandKindV1.EmergencyStop)
        {
            return new RateLimitDecision(
                Allowed: true,
                EmergencyBypassApplied: true,
                ReasonCode: "EMERGENCY_STOP_RATE_LIMIT_EXEMPT");
        }

        var opts = _options.CurrentValue;
        var window = TimeSpan.FromSeconds(Math.Max(1, opts.RateLimitWindowSeconds));
        int clientLimit = Math.Max(1, opts.MaxCommandsPerClientPerWindow);
        int operatorLimit = Math.Max(1, opts.MaxCommandsPerOperatorPerWindow);
        int vehicleLimit = Math.Max(1, opts.MaxCommandsPerVehiclePerWindow);

        var cBucket = _clientBuckets.GetOrAdd(string.IsNullOrWhiteSpace(clientKey) ? "unknown" : clientKey, _ => new Queue<DateTime>());
        var oBucket = _operatorBuckets.GetOrAdd(string.IsNullOrWhiteSpace(operatorId) ? "unknown" : operatorId, _ => new Queue<DateTime>());
        var vBucket = _vehicleBuckets.GetOrAdd(string.IsNullOrWhiteSpace(vehicleId) ? "unknown" : vehicleId, _ => new Queue<DateTime>());

        // Lock in deterministic key order to avoid any deadlock risk
        lock (cBucket)
        {
            Prune(cBucket, nowUtc, window);
            if (cBucket.Count >= clientLimit)
            {
                return new RateLimitDecision(
                    Allowed: false,
                    EmergencyBypassApplied: false,
                    ReasonCode: "RATE_LIMIT_EXCEEDED_CLIENT",
                    RetryAfterSeconds: ComputeRetryAfterSeconds(cBucket, nowUtc, window));
            }
        }

        lock (oBucket)
        {
            Prune(oBucket, nowUtc, window);
            if (oBucket.Count >= operatorLimit)
            {
                return new RateLimitDecision(
                    Allowed: false,
                    EmergencyBypassApplied: false,
                    ReasonCode: "RATE_LIMIT_EXCEEDED_OPERATOR",
                    RetryAfterSeconds: ComputeRetryAfterSeconds(oBucket, nowUtc, window));
            }
        }

        lock (vBucket)
        {
            Prune(vBucket, nowUtc, window);
            if (vBucket.Count >= vehicleLimit)
            {
                return new RateLimitDecision(
                    Allowed: false,
                    EmergencyBypassApplied: false,
                    ReasonCode: "RATE_LIMIT_EXCEEDED_VEHICLE",
                    RetryAfterSeconds: ComputeRetryAfterSeconds(vBucket, nowUtc, window));
            }
        }

        // Record consumption across all three dimensions
        lock (cBucket) { Prune(cBucket, nowUtc, window); cBucket.Enqueue(nowUtc); }
        lock (oBucket) { Prune(oBucket, nowUtc, window); oBucket.Enqueue(nowUtc); }
        lock (vBucket) { Prune(vBucket, nowUtc, window); vBucket.Enqueue(nowUtc); }

        return new RateLimitDecision(Allowed: true, EmergencyBypassApplied: false, ReasonCode: "RATE_LIMIT_OK");
    }

    private static void Prune(Queue<DateTime> q, DateTime nowUtc, TimeSpan window)
    {
        while (q.Count > 0 && (nowUtc - q.Peek()) >= window)
            q.Dequeue();
    }

    private static int ComputeRetryAfterSeconds(Queue<DateTime> q, DateTime nowUtc, TimeSpan window)
    {
        if (q.Count == 0)
            return 1;
        var remaining = window - (nowUtc - q.Peek());
        return Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
    }
}
