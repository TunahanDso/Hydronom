using System.Diagnostics;

namespace Hydronom.Core.Time;

/// <summary>
/// Real wall-clock UTC and high-resolution monotonic time source backed by
/// <see cref="DateTime.UtcNow"/> and <see cref="Stopwatch"/>.
///
/// Guarantees:
/// - <see cref="Domain"/> is <see cref="TimeDomainKind.RealUtc"/> and <see cref="IsRealWallClock"/> is true.
/// - <see cref="UtcNow"/> is monotonic non-decreasing (guards against backward NTP/system jumps).
/// - <see cref="Elapsed"/> and <see cref="MonotonicTicks"/> are driven by <see cref="Stopwatch"/>,
///   independent of wall-clock adjustments.
/// - <see cref="NextStrictMonotonicUtc"/> guarantees strictly increasing UTC instants even on
///   coarse OS timer ticks (e.g., Windows 15.6 ms timer granularity).
/// </summary>
public sealed class SystemTimeSource : ITimeSource
{
    public static SystemTimeSource Shared { get; } = new();

    private readonly long _startStopwatchTicks;
    private long _lastUtcTicks;

    public SystemTimeSource()
    {
        _startStopwatchTicks = Stopwatch.GetTimestamp();
        EpochUtc = DateTime.UtcNow;
        _lastUtcTicks = EpochUtc.Ticks;
    }

    public TimeDomainKind Domain => TimeDomainKind.RealUtc;

    public bool IsRealWallClock => true;

    public DateTime EpochUtc { get; }

    public DateTime UtcNow => ReadMonotonicUtc(strictIncrement: false);

    public DateTime? RealWallClockUtc => UtcNow;

    public TimeSpan Elapsed => TicksToTimeSpan(MonotonicTicks, MonotonicFrequency);

    public long MonotonicTicks
    {
        get
        {
            var delta = Stopwatch.GetTimestamp() - _startStopwatchTicks;
            return delta < 0 ? 0 : delta;
        }
    }

    public long MonotonicFrequency => Stopwatch.Frequency;

    public bool IsPaused => false;

    /// <summary>
    /// Returns a real UTC timestamp guaranteed to be strictly greater than any
    /// previously returned timestamp from this instance (at least +1 tick / 100 ns).
    /// </summary>
    public DateTime NextStrictMonotonicUtc() => ReadMonotonicUtc(strictIncrement: true);

    public TimeStampSnapshot CaptureSnapshot()
    {
        var mono = MonotonicTicks;
        var utc = ReadMonotonicUtc(strictIncrement: false);
        return new TimeStampSnapshot(
            Domain: TimeDomainKind.RealUtc,
            TimestampUtc: utc,
            RealWallClockUtc: utc,
            Elapsed: TicksToTimeSpan(mono, MonotonicFrequency),
            MonotonicTicks: mono,
            MonotonicFrequency: MonotonicFrequency,
            StepIndex: 0,
            IsPaused: false);
    }

    public TimeSpan MeasureElapsed(long startMonotonicTicks)
    {
        var current = MonotonicTicks;
        if (startMonotonicTicks < 0 || startMonotonicTicks > current)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startMonotonicTicks),
                $"Start monotonic ticks ({startMonotonicTicks}) must be within [0, {current}].");
        }

        return TicksToTimeSpan(current - startMonotonicTicks, MonotonicFrequency);
    }

    private DateTime ReadMonotonicUtc(bool strictIncrement)
    {
        while (true)
        {
            var observed = DateTime.UtcNow.Ticks;
            var previous = Volatile.Read(ref _lastUtcTicks);
            var minNext = strictIncrement ? checked(previous + 1) : previous;
            var next = observed >= minNext ? observed : minNext;

            if (Interlocked.CompareExchange(ref _lastUtcTicks, next, previous) == previous)
            {
                return new DateTime(next, DateTimeKind.Utc);
            }
        }
    }

    private static TimeSpan TicksToTimeSpan(long ticks, long frequency)
    {
        if (ticks <= 0)
        {
            return TimeSpan.Zero;
        }

        if (frequency == TimeSpan.TicksPerSecond)
        {
            return TimeSpan.FromTicks(ticks);
        }

        double seconds = (double)ticks / frequency;
        return TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
    }
}
