using Hydronom.Contracts;

namespace Hydronom.Studio.Client;

public enum ObservationFreshness { Unknown, Fresh, Stale }

public static class RuntimeObservation
{
    public static readonly TimeSpan FreshnessLimit = TimeSpan.FromSeconds(5);

    public static ObservationFreshness Freshness(DateTimeOffset observedUtc, DateTimeOffset? timestamp)
    {
        if (timestamp is not { } time || time > observedUtc)
            return ObservationFreshness.Unknown;
        return observedUtc - time <= FreshnessLimit
            ? ObservationFreshness.Fresh : ObservationFreshness.Stale;
    }

    public static string LinkLabel(RuntimeStatusV1 status) => !status.RuntimeConnected
        ? "Disconnected"
        : Freshness(status.ObservedUtc, status.LastIngressUtc) switch
        {
            ObservationFreshness.Fresh => "Connected · receiving",
            ObservationFreshness.Stale => "Connected · stale input",
            _ => "Connected · awaiting input"
        };
}
