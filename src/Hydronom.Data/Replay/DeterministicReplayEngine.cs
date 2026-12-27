using System;
using System.Collections.Generic;
using Hydronom.Contracts;
using Hydronom.Core.Time;
using Hydronom.Data.Archive;

namespace Hydronom.Data.Replay;

public sealed record ReplayFrameStep(
    long FrameIndex,
    DateTime ReplayClockUtc,
    double ReplayElapsedSeconds,
    TelemetryEnvelopeV1 ReplayedEnvelope,
    long LiveCommandsEmitted);

public sealed record DecisionRecalculationEntry(
    long StepIndex,
    string RecordedDecision,
    string RecalculatedDecision,
    bool Matches);

public sealed record DecisionRecalculationReport(
    int TotalCompared,
    bool AllMatched,
    long? FirstDivergenceStepIndex,
    string? ExpectedAtDivergence,
    string? ActualAtDivergence,
    long LiveCommandsEmitted,
    IReadOnlyList<DecisionRecalculationEntry> Entries);

/// <summary>
/// HYD-F13-02: Offline, file-backed deterministic replay engine over a SHA-256 verified
/// <see cref="HydronomRunArchiveReader"/>. Drives a <see cref="DeterministicSimulationClock"/>
/// (never real wall-clock sleep), tags every replayed envelope as <see cref="DataSourceDomainV1.Replay"/>
/// + <see cref="ClockDomainV1.Replay"/>, and guarantees zero live command emissions.
/// </summary>
public sealed class DeterministicReplayEngine : IDisposable
{
    private readonly HydronomRunArchiveReader _reader;
    private readonly DeterministicSimulationClock _replayClock;
    private long _cursorIndex;
    private bool _disposed;

    private DeterministicReplayEngine(HydronomRunArchiveReader reader, DeterministicSimulationClock replayClock)
    {
        _reader = reader;
        _replayClock = replayClock;
        _cursorIndex = 0;
    }

    public RunArchiveManifestV1 Manifest => _reader.Manifest;
    public long FrameCount => _reader.FrameCount;
    public long CurrentCursorIndex => _cursorIndex;
    public long LiveCommandsEmitted => 0;

    public static DeterministicReplayEngine Open(string archiveDirectory, TimeSpan fixedStep)
    {
        var reader = HydronomRunArchiveReader.Open(archiveDirectory);
        DateTime epochUtc = reader.FrameCount > 0
            ? reader.ReadTelemetryAt(0).DomainTimestampUtc.UtcDateTime
            : reader.Manifest.CreatedUtc;

        var clock = new DeterministicSimulationClock(epochUtc, fixedStep);
        return new DeterministicReplayEngine(reader, clock);
    }

    public ReplayFrameStep? StepNext()
    {
        EnsureOpen();
        if (_cursorIndex >= _reader.FrameCount)
            return null;

        long idx = _cursorIndex;
        var raw = _reader.ReadTelemetryAt(idx);
        var replayed = TagAsReplay(raw, _replayClock.Elapsed.TotalSeconds);

        var step = new ReplayFrameStep(
            FrameIndex: idx,
            ReplayClockUtc: _replayClock.UtcNow,
            ReplayElapsedSeconds: _replayClock.Elapsed.TotalSeconds,
            ReplayedEnvelope: replayed,
            LiveCommandsEmitted: 0);

        _cursorIndex++;
        _replayClock.Step();
        return step;
    }

    public IReadOnlyList<ReplayFrameStep> ReplayAll()
    {
        EnsureOpen();
        var steps = new List<ReplayFrameStep>((int)Math.Min(_reader.FrameCount, int.MaxValue));
        while (StepNext() is { } step)
            steps.Add(step);
        return steps;
    }

    public bool SeekTo(DateTime timestampUtc)
    {
        EnsureOpen();
        var hit = _reader.Seek(timestampUtc);
        if (hit is null)
            return false;

        _cursorIndex = hit.FrameIndex;
        return true;
    }

    /// <summary>
    /// Offline recalculates decisions from the verified archive and compares them against the recorded
    /// <c>decisions.ndjson</c> stream, pinpointing the exact first divergence step without emitting any live command.
    /// </summary>
    public DecisionRecalculationReport RecalculateAndCompareDecisions(
        Func<TelemetryEnvelopeV1, long, string> offlineDecisionEvaluator)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(offlineDecisionEvaluator);

        var recordedDecisions = _reader.ReadAllDecisions();
        int count = (int)Math.Min(_reader.FrameCount, recordedDecisions.Count);
        var entries = new List<DecisionRecalculationEntry>(count);
        long? firstDiv = null;
        string? expDiv = null;
        string? actDiv = null;

        for (int i = 0; i < count; i++)
        {
            var env = TagAsReplay(_reader.ReadTelemetryAt(i), i * _replayClock.FixedStep.TotalSeconds);
            string recalculated = offlineDecisionEvaluator(env, i);
            string recorded = recordedDecisions[i].Summary;
            bool matches = string.Equals(recorded, recalculated, StringComparison.Ordinal);

            if (!matches && firstDiv is null)
            {
                firstDiv = i;
                expDiv = recorded;
                actDiv = recalculated;
            }

            entries.Add(new DecisionRecalculationEntry(i, recorded, recalculated, matches));
        }

        return new DecisionRecalculationReport(
            TotalCompared: count,
            AllMatched: firstDiv is null,
            FirstDivergenceStepIndex: firstDiv,
            ExpectedAtDivergence: expDiv,
            ActualAtDivergence: actDiv,
            LiveCommandsEmitted: 0,
            Entries: entries);
    }

    private static TelemetryEnvelopeV1 TagAsReplay(TelemetryEnvelopeV1 source, double elapsedSec)
    {
        var replayProv = source.Provenance with
        {
            SourceDomain = DataSourceDomainV1.Replay,
            ClockDomain = ClockDomainV1.Replay,
            IsSimulated = true,
            IsReplay = true,
            ReplayRunId = string.IsNullOrWhiteSpace(source.Provenance.ReplayRunId)
                ? source.MessageId
                : source.Provenance.ReplayRunId
        };

        return source with
        {
            Provenance = replayProv,
            SimulationElapsedSeconds = source.SimulationElapsedSeconds ?? elapsedSec
        };
    }

    private void EnsureOpen()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(DeterministicReplayEngine));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reader.Dispose();
    }
}
