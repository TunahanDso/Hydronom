namespace Hydronom.Core.Time;

/// <summary>
/// Unified Core time contract shared by Runtime, Simulation, sensors, fusion,
/// mission execution, AI, and deterministic replay.
///
/// UI and network/gateway layers must not control autonomy execution time.
/// </summary>
public interface ITimeSource
{
    /// <summary>
    /// Identifies whether this source emits real wall-clock UTC, deterministic simulation time,
    /// or deterministic replay time.
    /// </summary>
    TimeDomainKind Domain { get; }

    /// <summary>
    /// True only when <see cref="Domain"/> is <see cref="TimeDomainKind.RealUtc"/>.
    /// </summary>
    bool IsRealWallClock { get; }

    /// <summary>
    /// Fixed UTC origin of the clock timeline.
    /// </summary>
    DateTime EpochUtc { get; }

    /// <summary>
    /// Current logical UTC timestamp on the active domain's timeline (<see cref="DateTimeKind.Utc"/>).
    /// Callers reporting wall-clock UTC externally must inspect <see cref="Domain"/> or use
    /// <see cref="RealWallClockUtc"/> so simulation/replay time is never misreported as real UTC.
    /// </summary>
    DateTime UtcNow { get; }

    /// <summary>
    /// Real physical wall-clock UTC when <see cref="Domain"/> is <see cref="TimeDomainKind.RealUtc"/>;
    /// always <c>null</c> for <see cref="TimeDomainKind.Simulation"/> and <see cref="TimeDomainKind.Replay"/>.
    /// </summary>
    DateTime? RealWallClockUtc { get; }

    /// <summary>
    /// Non-negative monotonic elapsed time since <see cref="EpochUtc"/> (or clock reset).
    /// </summary>
    TimeSpan Elapsed { get; }

    /// <summary>
    /// Strictly non-decreasing monotonic tick counter in units of <see cref="MonotonicFrequency"/> ticks/second.
    /// </summary>
    long MonotonicTicks { get; }

    /// <summary>
    /// Tick frequency (ticks per second) of <see cref="MonotonicTicks"/>. Always strictly positive.
    /// </summary>
    long MonotonicFrequency { get; }

    /// <summary>
    /// True when the logical clock is paused (always false for <see cref="SystemTimeSource"/>).
    /// </summary>
    bool IsPaused { get; }

    /// <summary>
    /// Captures an atomic, consistent snapshot of domain, logical time, monotonic counter, and pause state.
    /// </summary>
    TimeStampSnapshot CaptureSnapshot();

    /// <summary>
    /// Measures non-negative monotonic duration elapsed since a previously captured
    /// <paramref name="startMonotonicTicks"/> value from this same time source.
    /// </summary>
    TimeSpan MeasureElapsed(long startMonotonicTicks);
}
