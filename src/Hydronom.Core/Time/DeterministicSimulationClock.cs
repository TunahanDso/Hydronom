namespace Hydronom.Core.Time;

/// <summary>
/// Deterministic, wall-clock-independent logical clock for Simulation and Replay execution.
///
/// Guarantees:
/// - Never reads <see cref="DateTime.UtcNow"/> or <see cref="System.Diagnostics.Stopwatch"/>.
/// - Identical initial epoch and step sequence always produces the bit-for-bit identical timeline.
/// - <see cref="RealWallClockUtc"/> is always <c>null</c>; simulated/replayed time is never
///   reported as real physical UTC.
/// - Rejects negative, zero, non-finite, overflow, and backward time steps explicitly.
/// - Supports deterministic <see cref="Pause"/> / <see cref="Resume"/> without wall-clock drift.
/// - Supports deterministic replay progression via <see cref="AdvanceTo(DateTime)"/> and
///   <see cref="AdvanceToElapsed(TimeSpan)"/>.
/// </summary>
public sealed class DeterministicSimulationClock : ITimeSource
{
    public static readonly DateTime DefaultEpochUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public static readonly TimeSpan DefaultFixedStep = TimeSpan.FromMilliseconds(10); // 100 Hz
    public static readonly TimeSpan MaxSingleStep = TimeSpan.FromDays(1);

    private readonly object _gate = new();
    private DateTime _epochUtc;
    private long _elapsedTicks;
    private long _stepIndex;
    private bool _isPaused;

    public DeterministicSimulationClock(
        DateTime? epochUtc = null,
        TimeSpan? fixedStep = null,
        TimeDomainKind domain = TimeDomainKind.Simulation,
        bool startPaused = false)
    {
        if (domain is not (TimeDomainKind.Simulation or TimeDomainKind.Replay))
        {
            throw new ArgumentOutOfRangeException(
                nameof(domain),
                $"DeterministicSimulationClock domain must be Simulation or Replay, got '{domain}'.");
        }

        var resolvedEpoch = epochUtc ?? DefaultEpochUtc;
        ValidateUtcEpoch(resolvedEpoch, nameof(epochUtc));

        var resolvedStep = fixedStep ?? DefaultFixedStep;
        ValidateStep(resolvedStep, nameof(fixedStep));

        Domain = domain;
        FixedStep = resolvedStep;
        _epochUtc = resolvedEpoch;
        _elapsedTicks = 0;
        _stepIndex = 0;
        _isPaused = startPaused;
    }

    public static DeterministicSimulationClock CreateReplay(
        DateTime epochUtc,
        TimeSpan? nominalStep = null,
        bool startPaused = false)
    {
        return new DeterministicSimulationClock(
            epochUtc: epochUtc,
            fixedStep: nominalStep ?? DefaultFixedStep,
            domain: TimeDomainKind.Replay,
            startPaused: startPaused);
    }

    public TimeDomainKind Domain { get; }

    public bool IsRealWallClock => false;

    public TimeSpan FixedStep { get; }

    public DateTime EpochUtc
    {
        get
        {
            lock (_gate)
            {
                return _epochUtc;
            }
        }
    }

    public DateTime UtcNow
    {
        get
        {
            lock (_gate)
            {
                return new DateTime(_epochUtc.Ticks + _elapsedTicks, DateTimeKind.Utc);
            }
        }
    }

    /// <summary>
    /// Always <c>null</c> because simulated/replayed time is distinct from physical wall-clock UTC.
    /// </summary>
    public DateTime? RealWallClockUtc => null;

    public TimeSpan Elapsed
    {
        get
        {
            lock (_gate)
            {
                return TimeSpan.FromTicks(_elapsedTicks);
            }
        }
    }

    public long MonotonicTicks
    {
        get
        {
            lock (_gate)
            {
                return _elapsedTicks;
            }
        }
    }

    public long MonotonicFrequency => TimeSpan.TicksPerSecond;

    public long StepIndex
    {
        get
        {
            lock (_gate)
            {
                return _stepIndex;
            }
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _isPaused;
            }
        }
    }

    public TimeStampSnapshot CaptureSnapshot()
    {
        lock (_gate)
        {
            return BuildSnapshotLocked();
        }
    }

    public TimeSpan MeasureElapsed(long startMonotonicTicks)
    {
        lock (_gate)
        {
            if (startMonotonicTicks < 0 || startMonotonicTicks > _elapsedTicks)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(startMonotonicTicks),
                    $"Start monotonic ticks ({startMonotonicTicks}) must be within [0, {_elapsedTicks}].");
            }

            return TimeSpan.FromTicks(_elapsedTicks - startMonotonicTicks);
        }
    }

    /// <summary>
    /// Advances the clock by exactly one <see cref="FixedStep"/>.
    /// </summary>
    public TimeStampSnapshot Step() => Step(FixedStep);

    /// <summary>
    /// Advances the clock deterministically by <paramref name="delta"/>.
    /// Rejects non-positive steps, steps exceeding <see cref="MaxSingleStep"/>, and paused state.
    /// </summary>
    public TimeStampSnapshot Step(TimeSpan delta)
    {
        ValidateStep(delta, nameof(delta));

        lock (_gate)
        {
            EnsureNotPausedLocked();
            AdvanceTicksLocked(delta.Ticks, stepsToAdd: 1);
            return BuildSnapshotLocked();
        }
    }

    /// <summary>
    /// Advances the clock deterministically by <paramref name="deltaSeconds"/> seconds.
    /// Rejects NaN, Infinity, zero, negative, or out-of-range durations.
    /// </summary>
    public TimeStampSnapshot StepSeconds(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds),
                $"Time step seconds must be finite and strictly positive, got '{deltaSeconds}'.");
        }

        double rawTicks = deltaSeconds * TimeSpan.TicksPerSecond;
        if (!double.IsFinite(rawTicks) || rawTicks < 1.0 || rawTicks > MaxSingleStep.Ticks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds),
                $"Time step '{deltaSeconds}s' is outside the supported deterministic range.");
        }

        long ticks = (long)Math.Round(rawTicks, MidpointRounding.AwayFromZero);
        if (ticks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds),
                $"Time step '{deltaSeconds}s' rounds to zero ticks.");
        }

        return Step(TimeSpan.FromTicks(ticks));
    }

    /// <summary>
    /// Advances the clock by <paramref name="stepCount"/> consecutive <see cref="FixedStep"/> increments.
    /// </summary>
    public TimeStampSnapshot AdvanceSteps(int stepCount)
    {
        if (stepCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stepCount),
                $"Step count must be strictly positive, got '{stepCount}'.");
        }

        lock (_gate)
        {
            EnsureNotPausedLocked();
            long deltaTicks = checked(FixedStep.Ticks * stepCount);
            AdvanceTicksLocked(deltaTicks, stepsToAdd: stepCount);
            return BuildSnapshotLocked();
        }
    }

    /// <summary>
    /// Advances the clock deterministically to a recorded or target UTC timestamp (primarily for Replay).
    /// Rejects non-UTC timestamps, backward jumps, overflow, and paused state.
    /// Advancing to the exact current timestamp is a no-op returning the current snapshot.
    /// </summary>
    public TimeStampSnapshot AdvanceTo(DateTime targetUtc)
    {
        ValidateUtcEpoch(targetUtc, nameof(targetUtc));

        lock (_gate)
        {
            EnsureNotPausedLocked();

            long currentTicks = checked(_epochUtc.Ticks + _elapsedTicks);
            if (targetUtc.Ticks < currentTicks)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetUtc),
                    $"Cannot move deterministic clock backwards from {new DateTime(currentTicks, DateTimeKind.Utc):O} to {targetUtc:O}.");
            }

            long deltaTicks = targetUtc.Ticks - currentTicks;
            if (deltaTicks > 0)
            {
                AdvanceTicksLocked(deltaTicks, stepsToAdd: 1);
            }

            return BuildSnapshotLocked();
        }
    }

    /// <summary>
    /// Advances the clock deterministically to a non-decreasing target elapsed duration since <see cref="EpochUtc"/>.
    /// </summary>
    public TimeStampSnapshot AdvanceToElapsed(TimeSpan targetElapsed)
    {
        if (targetElapsed < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetElapsed),
                $"Target elapsed time cannot be negative, got '{targetElapsed}'.");
        }

        lock (_gate)
        {
            EnsureNotPausedLocked();

            if (targetElapsed.Ticks < _elapsedTicks)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetElapsed),
                    $"Cannot move deterministic clock backwards from elapsed {TimeSpan.FromTicks(_elapsedTicks)} to {targetElapsed}.");
            }

            long deltaTicks = targetElapsed.Ticks - _elapsedTicks;
            if (deltaTicks > 0)
            {
                AdvanceTicksLocked(deltaTicks, stepsToAdd: 1);
            }

            return BuildSnapshotLocked();
        }
    }

    public TimeStampSnapshot Pause()
    {
        lock (_gate)
        {
            _isPaused = true;
            return BuildSnapshotLocked();
        }
    }

    public TimeStampSnapshot Resume()
    {
        lock (_gate)
        {
            _isPaused = false;
            return BuildSnapshotLocked();
        }
    }

    /// <summary>
    /// Resets elapsed time and step index to zero so identical initial conditions reproduce
    /// the exact same timeline.
    /// </summary>
    public TimeStampSnapshot Reset(DateTime? newEpochUtc = null, bool startPaused = false)
    {
        if (newEpochUtc is { } validatedEpoch)
        {
            ValidateUtcEpoch(validatedEpoch, nameof(newEpochUtc));
        }

        lock (_gate)
        {
            if (newEpochUtc.HasValue)
            {
                _epochUtc = newEpochUtc.Value;
            }

            _elapsedTicks = 0;
            _stepIndex = 0;
            _isPaused = startPaused;
            return BuildSnapshotLocked();
        }
    }

    private void EnsureNotPausedLocked()
    {
        if (_isPaused)
        {
            throw new InvalidOperationException(
                $"Cannot advance {Domain} clock while paused. Call Resume() first.");
        }
    }

    private void AdvanceTicksLocked(long deltaTicks, long stepsToAdd)
    {
        long nextElapsed = checked(_elapsedTicks + deltaTicks);
        long nextUtcTicks = checked(_epochUtc.Ticks + nextElapsed);
        if (nextUtcTicks > DateTime.MaxValue.Ticks)
        {
            throw new OverflowException("Deterministic clock exceeded DateTime.MaxValue.");
        }

        _elapsedTicks = nextElapsed;
        _stepIndex = checked(_stepIndex + stepsToAdd);
    }

    private TimeStampSnapshot BuildSnapshotLocked() => new(
        Domain: Domain,
        TimestampUtc: new DateTime(_epochUtc.Ticks + _elapsedTicks, DateTimeKind.Utc),
        RealWallClockUtc: null,
        Elapsed: TimeSpan.FromTicks(_elapsedTicks),
        MonotonicTicks: _elapsedTicks,
        MonotonicFrequency: TimeSpan.TicksPerSecond,
        StepIndex: _stepIndex,
        IsPaused: _isPaused);

    private static void ValidateUtcEpoch(DateTime value, string paramName)
    {
        if (value == default || value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                $"Timestamp must be a non-default UTC DateTime (Kind == DateTimeKind.Utc), got Kind={value.Kind}, Value={value:O}.",
                paramName);
        }
    }

    private static void ValidateStep(TimeSpan step, string paramName)
    {
        if (step <= TimeSpan.Zero || step > MaxSingleStep)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                $"Deterministic time step must be within (0, {MaxSingleStep}], got '{step}'.");
        }
    }
}
