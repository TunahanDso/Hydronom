using System.IO.Compression;
using System.Text.Json;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>A point of a predicted way, with the simulation second at which the vehicle expects to be there.</summary>
public readonly record struct TrackPoint(double AtSeconds, double X, double Y, double Z);

/// <summary>
/// What a vehicle tells the others about itself: its own estimate, never the truth of the simulation. The peers use it to keep clear.
/// </summary>
/// <param name="PositionStdM">Uncertainty that the vehicle gives its own position.</param>
/// <param name="Rank">Who keeps clear: the lower rank gives way. It comes from the freedom of motion, not from a name.</param>
/// <param name="Way">Expected way of the next seconds. Empty when the vehicle cannot say.</param>
public sealed record VehicleTrack(string VehicleId, double AtSeconds, Vec3 Position, Vec3 Velocity, double RadiusM, double HalfHeightM, double PositionStdM,
    int Rank, string Medium, string Activity, TrackPoint[] Way)
{
    public SensorBulletin? SensorReport { get; init; }
    public AssistanceOffer? Offer { get; init; }
    /// <summary>It has not heard the station itself for a while. Whoever hears both may pass words on.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SeeksGround { get; init; }

    /// <summary>Where the vehicle is expected at a time: on its way while that is known, otherwise straight on.</summary>
    public Vec3 At(double seconds)
    {
        if (Way.Length > 0 && seconds >= Way[0].AtSeconds)
        {
            for (int i = 1; i < Way.Length; i++)
                if (seconds <= Way[i].AtSeconds)
                {
                    var (a, b) = (Way[i - 1], Way[i]);
                    double span = b.AtSeconds - a.AtSeconds, t = span <= 0 ? 1 : (seconds - a.AtSeconds) / span;
                    return new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
                }
            var last = Way[^1];
            return new(last.X, last.Y, last.Z);
        }
        double dt = Math.Clamp(seconds - AtSeconds, 0, 60);
        return Position + Velocity * dt;
    }
}

/// <summary>A position of the receiver that another vehicle measured, for example with an acoustic transponder. Valid for its capture time.</summary>
public sealed record NavigationFix(string FixId, string SubjectVehicleId, string MeasuredBy, double CaptureSeconds, double X, double Y, double StdM);

// SIL peer assistance. A reply carries the responder's own estimate, never a command.
public sealed record TrackQuery(long Sequence, double SentS);
public sealed record TrackAnswer(long Sequence, VehicleTrack Track);

/// <summary>An obstacle that is on no chart, told to the others by the vehicle that found it. Its height is not known.</summary>
public sealed record HazardNotice(string HazardId, string SeenBy, double AtSeconds, double X, double Y, double RadiusM, double StdM);

/// <summary>A vehicle that no longer trusts its position asks a peer on the surface to come near and measure it.</summary>
public sealed record AidRequest(long Sequence, double AtSeconds, double X, double Y, double StdM);
/// <param name="Reason">Empty when the peer comes, otherwise why it cannot.</param>
public sealed record AidAnswer(long Sequence, string Reason, double ArrivesInS);

/// <summary>Ongoing work of a vehicle on one task.</summary>
/// <param name="Outcome">Only set when the task ended: Completed, Failed or Cancelled.</param>
public sealed record FleetTaskReport(string TaskId, long Revision, string VehicleId, double AtSeconds, string State, double Progress01, string Reason,
    string? Outcome = null, IReadOnlyDictionary<string, string>? Result = null);

/// <summary>The station has the end of this task. The vehicle need not repeat it any more.</summary>
public sealed record TaskReceipt(string TaskId, long Revision);

/// <summary>
/// Turns the typed fleet messages into bytes and back. The size is the measured size of the compressed text, so the link model works with real amounts of data.
/// </summary>
public static class FleetWire
{
    private static readonly Dictionary<string, Type> Types = new(StringComparer.Ordinal)
    {
        ["FleetHeartbeat"] = typeof(FleetHeartbeat), ["FleetCommand"] = typeof(FleetCommand), ["FleetCommandResult"] = typeof(FleetCommandResult),
        [nameof(SharedObservation)] = typeof(SharedObservation), [nameof(VehicleTrack)] = typeof(VehicleTrack),
        [nameof(HazardNotice)] = typeof(HazardNotice), [nameof(AidRequest)] = typeof(AidRequest), [nameof(AidAnswer)] = typeof(AidAnswer),
        [nameof(TrackQuery)] = typeof(TrackQuery), [nameof(TrackAnswer)] = typeof(TrackAnswer),
        [nameof(NavigationFix)] = typeof(NavigationFix), [nameof(TaskReceipt)] = typeof(TaskReceipt), [nameof(FleetTaskReport)] = typeof(FleetTaskReport),
        [nameof(SupportCall)] = typeof(SupportCall), [nameof(SupportOffer)] = typeof(SupportOffer), [nameof(SupportAward)] = typeof(SupportAward), [nameof(SupportAnswer)] = typeof(SupportAnswer),
        [nameof(SupportUpdate)] = typeof(SupportUpdate), [nameof(SupportCancel)] = typeof(SupportCancel), [nameof(SupportReceipt)] = typeof(SupportReceipt),
        [nameof(PersonReport)] = typeof(PersonReport), [nameof(WayNotice)] = typeof(WayNotice), [nameof(BasinBulletin)] = typeof(BasinBulletin), [nameof(DeckBeacon)] = typeof(DeckBeacon), [nameof(DeckRequest)] = typeof(DeckRequest)
    };

    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string Encode(HydronomEnvelope envelope) => JsonSerializer.Serialize(envelope, Options);

    /// <summary>Null for a message that this version does not know. A malformed message throws.</summary>
    public static HydronomEnvelope? Decode(string text)
    {
        var envelope = JsonSerializer.Deserialize<HydronomEnvelope>(text, Options) ?? throw new JsonException("Empty envelope");
        if (!Types.TryGetValue(envelope.MessageType, out var type) || envelope.Payload is not JsonElement body) return null;
        return envelope with { Payload = body.Deserialize(type, Options) };
    }

    public static int WireBytes(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
        return BrotliEncoder.TryCompress(bytes, buffer, out int written, 4, 18) ? Math.Min(written, bytes.Length) : bytes.Length;
    }

    public static HydronomEnvelope Envelope(string from, string to, object payload, DateTime utc, MessagePriority priority = MessagePriority.Normal, string? id = null) => new()
    {
        MessageId = id ?? $"{from}:{payload.GetType().Name}:{utc.Ticks}:{to}", SourceNodeId = from, TargetNodeId = to, MessageType = payload.GetType().Name,
        Priority = priority, TimestampUtc = new DateTimeOffset(utc, TimeSpan.Zero), Payload = payload
    };
}
