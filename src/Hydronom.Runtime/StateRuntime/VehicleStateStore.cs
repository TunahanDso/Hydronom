using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.State.Store;
using Hydronom.Core.Time;

namespace Hydronom.Runtime.StateRuntime;

/// <summary>
/// Authoritative VehicleOperationalState deposu.
/// Kabul edilen update'lerde current state güncellenir.
/// Reddedilen update'lerde current state korunur, fakat karar history'ye yazılır.
/// </summary>
public sealed class VehicleStateStore
{
    private readonly object _gate = new();
    private readonly int _maxHistoryCount;
    private readonly ITimeSource _timeSource;

    private VehicleOperationalState _currentState;
    private bool _hasState;
    private int _acceptedUpdateCount;
    private int _rejectedUpdateCount;
    private StateUpdateResult? _lastResult;
    private readonly Queue<StateUpdateResult> _recentResults = new();

    public VehicleStateStore(
        string vehicleId,
        StateAuthorityMode authorityMode = StateAuthorityMode.CSharpPrimary,
        int maxHistoryCount = 32,
        ITimeSource? timeSource = null)
    {
        _timeSource = timeSource ?? SystemTimeSource.Shared;
        _currentState = (VehicleOperationalState.CreateInitial(vehicleId, authorityMode) with
        {
            TimestampUtc = _timeSource.UtcNow
        }).Sanitized();
        _hasState = true;
        _maxHistoryCount = maxHistoryCount <= 0 ? 32 : maxHistoryCount;
    }

    public VehicleOperationalState Current
    {
        get
        {
            lock (_gate)
            {
                return _currentState.Sanitized();
            }
        }
    }

    public bool HasState
    {
        get
        {
            lock (_gate)
            {
                return _hasState;
            }
        }
    }

    public int AcceptedUpdateCount
    {
        get
        {
            lock (_gate)
            {
                return _acceptedUpdateCount;
            }
        }
    }

    public int RejectedUpdateCount
    {
        get
        {
            lock (_gate)
            {
                return _rejectedUpdateCount;
            }
        }
    }

    public StateUpdateResult? LastResult
    {
        get
        {
            lock (_gate)
            {
                return _lastResult;
            }
        }
    }

    internal StateUpdateResult EvaluateAndApply(
        StateAuthorityManager authority, StateUpdateCandidate candidate, DateTime? utcNow)
    {
        lock (_gate)
        {
            // All pipelines sharing this store must evaluate against the last committed state.
            var result = authority.Evaluate(_currentState, candidate, utcNow);
            if (result.Accepted)
            {
                _currentState = result.StateAfter.Sanitized();
                _hasState = true;
                _acceptedUpdateCount++;
            }
            else
            {
                _rejectedUpdateCount++;
            }

            _lastResult = result;
            _recentResults.Enqueue(result);

            while (_recentResults.Count > _maxHistoryCount)
            {
                _recentResults.Dequeue();
            }

            return result;
        }
    }

    public VehicleStateStoreSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            var recent = _recentResults.ToArray();

            return new VehicleStateStoreSnapshot(
                VehicleId: _currentState.VehicleId,
                TimestampUtc: _timeSource.UtcNow,
                CurrentState: _currentState,
                HasState: _hasState,
                AcceptedUpdateCount: _acceptedUpdateCount,
                RejectedUpdateCount: _rejectedUpdateCount,
                LastResult: _lastResult,
                RecentResults: recent,
                Summary: BuildSummary()
            ).Sanitized();
        }
    }

    private string BuildSummary()
    {
        var last = _lastResult is null
            ? "none"
            : $"{_lastResult.Value.Decision} accepted={_lastResult.Value.Accepted}";

        return $"Vehicle={_currentState.VehicleId}, accepted={_acceptedUpdateCount}, rejected={_rejectedUpdateCount}, last={last}";
    }
}