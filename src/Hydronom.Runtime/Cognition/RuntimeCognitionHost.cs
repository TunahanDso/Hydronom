using System.Threading.Channels;
using Hydronom.AI.Cognition.Motion;
using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Cognition.Motion;
using Hydronom.Core.State.Authority;
using Hydronom.Runtime.StateRuntime;

namespace Hydronom.Runtime.Cognition;

/// <summary>Historical shadow diagnostics, not a live state estimate or command.</summary>
public readonly record struct CognitionDiagnostics(
    Guid SessionId, bool Stopped, bool Failed, long Offered, long CadenceSkipped, long Dropped,
    long Rejected, long Processed, long EpochChanges, long MissingReferences, long Evaluated,
    long PairedEvaluations, int WindowCount, CognitiveContextStamp? LastProcessed,
    MotionForecastPair? LastForecast, MotionEvaluationPair? LastEvaluation, string? Failure);

/// <summary>
/// Simulation-only, read-only cognition injection. One consumer and one queued observation;
/// never await inference from the control loop. Only the bounded managed motion comparison
/// is allowed here. Future untrusted/native model engines require isolation and separate acceptance.
/// </summary>
public sealed class RuntimeCognitionHost : IAsyncDisposable
{
    public static readonly TimeSpan ForecastHorizon = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan CaptureInterval = TimeSpan.FromMilliseconds(50);

    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly string _vehicleId;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<MotionObservation> _mailbox =
        Channel.CreateBounded<MotionObservation>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

    private readonly MotionComparisonEngine _engine = new(ForecastHorizon);
    private readonly Task _worker;
    private Task? _shutdown;
    private CognitiveContextStamp? _lastOffered;
    private CognitionDiagnostics _diagnostics;

    public RuntimeCognitionHost(string vehicleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vehicleId);
        _vehicleId = vehicleId;
        _diagnostics = new CognitionDiagnostics(_sessionId, false, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            null, null, null, null);
        _worker = Task.Run(ConsumeAsync);
    }

    public CognitionDiagnostics Snapshot()
    {
        lock (_gate) return _diagnostics;
    }

    /// <summary>Copy committed state; reject external poses and missing/future/stale state.</summary>
    public bool TryOffer(SimulationControlSnapshot committed, string? profileId,
        long taskRevision, long worldRevision, DateTime contextCapturedUtc)
    {
        lock (_gate)
        {
            if (_diagnostics.Stopped || _diagnostics.Failed) return false;
            if (committed.Source != VehicleStateSourceKind.PhysicsTruth || committed.VehicleId != _vehicleId ||
                committed.SampleUtc is not { } sampleUtc || !committed.State.IsFinite)
            {
                _diagnostics = _diagnostics with { Rejected = _diagnostics.Rejected + 1 };
                return false;
            }

            var stamp = new CognitiveContextStamp(_sessionId, committed.VehicleId, profileId, SimulationControlSnapshot.FrameId,
                CognitiveObservationDomain.SimulationTruth, committed.Revision, taskRevision, worldRevision,
                sampleUtc, contextCapturedUtc);
            var observation = new MotionObservation(stamp, committed.State.Position, committed.State.LinearVelocity);

            if (!observation.IsValid || !stamp.IsFreshAt(DateTime.UtcNow, ForecastHorizon) ||
                (_lastOffered is { } old && !stamp.IsAfter(old)))
            {
                _diagnostics = _diagnostics with { Rejected = _diagnostics.Rejected + 1 };
                return false;
            }

            // Do not decimate epoch changes: a new mission/world invalidates the prior experiment.
            if (_lastOffered is { } previous && stamp.SameEpoch(previous) &&
                stamp.StateSampleUtc - previous.StateSampleUtc < CaptureInterval)
            {
                _diagnostics = _diagnostics with { CadenceSkipped = _diagnostics.CadenceSkipped + 1 };
                return false;
            }

            if (!_mailbox.Writer.TryWrite(observation))
            {
                _diagnostics = _diagnostics with { Dropped = _diagnostics.Dropped + 1 };
                return false;
            }

            _lastOffered = stamp;
            _diagnostics = _diagnostics with { Offered = _diagnostics.Offered + 1 };
            return true;
        }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var observation in _mailbox.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                _stop.Token.ThrowIfCancellationRequested();
                var step = _engine.Advance(observation, DateTime.UtcNow);
                lock (_gate)
                {
                    if (!step.Accepted)
                    {
                        _diagnostics = _diagnostics with { Rejected = _diagnostics.Rejected + 1 };
                        continue;
                    }

                    _diagnostics = _diagnostics with
                    {
                        Processed = _diagnostics.Processed + 1,
                        EpochChanges = _diagnostics.EpochChanges + (step.EpochChanged ? 1 : 0),
                        MissingReferences = _diagnostics.MissingReferences + (step.ReferenceUnavailable ? 1 : 0),
                        Evaluated = _diagnostics.Evaluated + (step.Evaluation.HasValue ? 1 : 0),
                        PairedEvaluations = _diagnostics.PairedEvaluations + (step.Evaluation?.Adaptive is not null ? 1 : 0),
                        WindowCount = step.WindowCount,
                        LastProcessed = observation.Context,
                        LastForecast = step.NewForecast ?? (step.EpochChanged ? null : _diagnostics.LastForecast),
                        LastEvaluation = step.Evaluation ?? _diagnostics.LastEvaluation
                    };
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (_gate)
                _diagnostics = _diagnostics with { Failed = true, Failure = ex.GetType().Name };
            _mailbox.Writer.TryComplete();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_shutdown is null)
            {
                _diagnostics = _diagnostics with { Stopped = true };
                _mailbox.Writer.TryComplete();
                _stop.Cancel();
                _shutdown = CompleteAsync();
            }
            return new ValueTask(_shutdown);
        }
    }

    private async Task CompleteAsync()
    {
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }
}
