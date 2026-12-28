using System.Collections;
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
    private sealed class ResultBox
    {
        public readonly StateUpdateResult Value;
        public ResultBox(in StateUpdateResult value) => Value = value;
    }

    /// <summary>
    /// Immutable small-object-heap list view backed by reference nodes (32 refs = 256 B) instead of a
    /// 32-element inline struct array (~117 KB LOH) that previously triggered Gen2 GC every ~4 ticks.
    /// </summary>
    private sealed class ImmutableResultList : IReadOnlyList<StateUpdateResult>
    {
        public static readonly ImmutableResultList Empty = new(Array.Empty<ResultBox>());
        private readonly ResultBox[] _items;
        public ImmutableResultList(ResultBox[] items) => _items = items;
        public int Count => _items.Length;
        public StateUpdateResult this[int index] => _items[index].Value;
        public IEnumerator<StateUpdateResult> GetEnumerator()
        {
            for (int i = 0; i < _items.Length; i++)
                yield return _items[i].Value;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private readonly object _gate = new();
    private readonly int _maxHistoryCount;
    private readonly ITimeSource _timeSource;

    private VehicleOperationalState _currentState;
    private bool _hasState;
    private int _acceptedUpdateCount;
    private int _rejectedUpdateCount;
    private StateUpdateResult? _lastResult;
    private readonly Queue<ResultBox> _recentResults = new();
    private IReadOnlyList<StateUpdateResult> _cachedRecentSnapshot = ImmutableResultList.Empty;
    private string? _cachedSummary;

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
            _recentResults.Enqueue(new ResultBox(in result));

            while (_recentResults.Count > _maxHistoryCount)
            {
                _recentResults.Dequeue();
            }

            _cachedRecentSnapshot = new ImmutableResultList(_recentResults.ToArray());
            _cachedSummary = null;

            return result;
        }
    }

    public VehicleStateStoreSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            _cachedSummary ??= BuildSummary();

            return new VehicleStateStoreSnapshot(
                VehicleId: _currentState.VehicleId,
                TimestampUtc: _timeSource.UtcNow,
                CurrentState: _currentState,
                HasState: _hasState,
                AcceptedUpdateCount: _acceptedUpdateCount,
                RejectedUpdateCount: _rejectedUpdateCount,
                LastResult: _lastResult,
                RecentResults: _cachedRecentSnapshot,
                Summary: _cachedSummary
            );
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