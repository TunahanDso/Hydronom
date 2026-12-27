namespace Hydronom.Core.Time;

/// <summary>
/// Atomic, immutable time sample captured from an <see cref="ITimeSource"/>.
///
/// Separates domain-scoped timeline time (<see cref="TimestampUtc"/>) from
/// real wall-clock UTC (<see cref="RealWallClockUtc"/>). For <see cref="TimeDomainKind.Simulation"/>
/// and <see cref="TimeDomainKind.Replay"/>, <see cref="RealWallClockUtc"/> is always <c>null</c>
/// so simulated/replayed time is never falsely reported as physical wall-clock UTC.
/// </summary>
public readonly record struct TimeStampSnapshot(
    TimeDomainKind Domain,
    DateTime TimestampUtc,
    DateTime? RealWallClockUtc,
    TimeSpan Elapsed,
    long MonotonicTicks,
    long MonotonicFrequency,
    long StepIndex,
    bool IsPaused)
{
    public bool IsRealWallClock => Domain == TimeDomainKind.RealUtc;

    public bool IsSimulated => Domain == TimeDomainKind.Simulation;

    public bool IsReplay => Domain == TimeDomainKind.Replay;

    public bool IsValid =>
        Enum.IsDefined(Domain) &&
        TimestampUtc != default &&
        TimestampUtc.Kind == DateTimeKind.Utc &&
        Elapsed >= TimeSpan.Zero &&
        MonotonicTicks >= 0 &&
        MonotonicFrequency > 0 &&
        StepIndex >= 0 &&
        (Domain == TimeDomainKind.RealUtc
            ? RealWallClockUtc is { } wall && wall.Kind == DateTimeKind.Utc && wall == TimestampUtc
            : RealWallClockUtc is null);
}
