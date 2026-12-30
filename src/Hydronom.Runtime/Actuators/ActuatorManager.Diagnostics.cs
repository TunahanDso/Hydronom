using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;

namespace Hydronom.Runtime.Actuators
{
    /// <summary>
    /// ActuatorManager diagnostics / health / watchdog / logging bÃ¶lÃ¼mÃ¼.
    ///
    /// Bu partial dosya ÅŸunlardan sorumludur:
    /// - Thruster feedback health deÄŸerlendirmesi
    /// - Watchdog failsafe
    /// - TÃ¼m thruster Ã§Ä±kÄ±ÅŸlarÄ±nÄ± nÃ¶trleme
    /// - Actuator ve allocation summary loglarÄ±
    /// - Log worker dÃ¶ngÃ¼sÃ¼
    /// - Dispose sÄ±rasÄ±nda gÃ¼venli kapanÄ±ÅŸ yardÄ±mcÄ±larÄ±
    /// </summary>
    public sealed partial class ActuatorManager
    {
        /// <summary>
        /// Thruster telemetry health gÃ¼ncellemesi.
        /// true dÃ¶nerse solver/authority yeniden hesaplanmalÄ±dÄ±r.
        /// </summary>
        private bool EvaluateFeedbackHealth_NoLock(DateTime now)
        {
            bool changed = false;

            foreach (var t in _thrusters)
            {
                bool previousHealth = t.IsHealthy;

                if (t.LastFeedbackUtc != default &&
                    (now - t.LastFeedbackUtc).TotalMilliseconds > FeedbackStaleTimeoutMs)
                {
                    t.HealthFlags |= ThrusterHealthFlags.TelemetryStale;
                    t.IsHealthy = false;
                }
                else if (t.LastFeedbackUtc != default &&
                         (now - t.LastFeedbackUtc).TotalMilliseconds <= FeedbackStaleTimeoutMs)
                {
                    t.HealthFlags &= ~ThrusterHealthFlags.TelemetryStale;
                    t.IsHealthy = t.HealthFlags == ThrusterHealthFlags.None;
                }

                if (previousHealth != t.IsHealthy)
                    changed = true;
            }

            return changed;
        }

        /// <summary>
        /// The clock that moves the vehicle also ages its command. A simulated vehicle stands still while the computer stalls, so a stall must not
        /// cut its thrust: that would make the result of a simulation depend on the load of the computer.
        /// </summary>
        private void WatchdogTick(object? _)
        {
            if (_disposed)
                return;

            lock (_stateLock)
            {
                long last = Interlocked.Read(ref _lastApplyTicks);
                double elapsedMs = (_timeSource.MonotonicTicks - last) * 1000.0 / _timeSource.MonotonicFrequency;
                if (elapsedMs <= WatchdogTimeoutMs || _watchdogNeutralized != 0)
                    return;

                _watchdogNeutralized = 1;
                NeutralizeOutputs("WATCHDOG");
            }
        }

        // Host simulation only: immediate neutral is distinct from a normal zero request.
        public void Neutralize(string reason)
        {
            ThrowIfDisposed();
            lock (_stateLock)
            {
                _watchdogNeutralized = 1;
                if (LastAllocationReport.Reason != reason || _thrusters.Any(t => t.Current != 0.0))
                    NeutralizeOutputs(reason);
            }
        }

        public (VehicleState State, ActuatorAllocationReport Report) ReadHostOutput()
        {
            lock (_stateLock)
                return (VehicleState, LastAllocationReport);
        }

        /// <summary>
        /// Explicitly updates a thruster's health state and rebuilds solver/authority tables.
        /// Marking a thruster unhealthy immediately zeroes its current output so stale force never persists.
        /// </summary>
        private double[]? _thrusterShares;

        /// <summary>Share of its order that each thruster gives, as the vehicle estimates it. Null as long as nothing has been found.</summary>
        public double[]? ThrusterShares => Volatile.Read(ref _thrusterShares);

        public void SetThrusterShares(IReadOnlyList<double> shares)
        {
            if (shares.Count != _thrusters.Count || shares.Any(s => !(s is >= 0 and <= 1))) throw new ArgumentOutOfRangeException(nameof(shares), "One share of 0..1 for each thruster.");
            Volatile.Write(ref _thrusterShares, [.. shares]);
        }

        public bool SetThrusterHealth(int channel, bool isHealthy, ThrusterHealthFlags flags = ThrusterHealthFlags.None)
        {
            ThrowIfDisposed();

            bool changed;
            lock (_stateLock)
            {
                var thruster = _thrusters.FirstOrDefault(t => t.Channel == channel);
                if (thruster is null)
                    return false;

                var resolvedFlags = isHealthy
                    ? ThrusterHealthFlags.None
                    : (flags == ThrusterHealthFlags.None ? ThrusterHealthFlags.ControllerWarning : flags);

                changed = thruster.IsHealthy != isHealthy || thruster.HealthFlags != resolvedFlags;
                thruster.IsHealthy = isHealthy;
                thruster.HealthFlags = resolvedFlags;

                if (!isHealthy)
                    thruster.Current = 0.0;
            }

            if (changed)
            {
                RebuildSolverCache_NoLockRequired();
                RecomputeAuthorityProfile_NoLockRequired();
            }

            return true;
        }

        private void NeutralizeOutputs(string reason)
        {
            try
            {
                lock (_stateLock)
                {
                    foreach (var t in _thrusters)
                        t.Current = 0.0;

                    VehicleState = VehicleState with
                    {
                        LinearForce = Vec3.Zero,
                        AngularTorque = Vec3.Zero
                    };

                    LastAllocationReport = new ActuatorAllocationReport(
                        Success: true,
                        Reason: reason,
                        RequestedForceBody: Vec3.Zero,
                        RequestedTorqueBody: Vec3.Zero,
                        AchievedForceBody: Vec3.Zero,
                        AchievedTorqueBody: Vec3.Zero,
                        ForceErrorBody: Vec3.Zero,
                        TorqueErrorBody: Vec3.Zero,
                        NormalizedError: 0.0,
                        SaturationRatio: 0.0,
                        ActiveThrusterCount: 0,
                        HealthyThrusterCount: _thrusters.Count(t => t.IsHealthy),
                        HadSaturation: false,
                        HadUnhealthyThruster: _thrusters.Any(t => !t.IsHealthy),
                        AuthorityLimited: false,
                        ReverseClampCount: 0
                    );
                }

                WrenchComputed?.Invoke(Vec3.Zero, Vec3.Zero);
                EnqueueLog($"[FAILSAFE] {reason} -> all thrusters neutralized");

                bool hasThrusters;
                lock (_stateLock)
                    hasThrusters = _thrusters.Count > 0;

                if (hasThrusters && _motorController != null)
                {
                    var neutral = DecisionCommand.Zero;
                    _ = _motorController.ApplyAsync(neutral, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                EnqueueLog("[FAILSAFE] Neutralize failed: " + ex.Message);
            }
        }

        private void PublishActuatorSummary(Vec3 totalFBody, Vec3 totalTBody)
        {
            string summary;

            lock (_stateLock)
            {
                var ordered = _thrusters
                    .OrderBy(mtr => mtr.Channel)
                    .Select(mtr =>
                    {
                        string health = mtr.IsHealthy
                            ? "OK"
                            : $"FAULT:{mtr.HealthFlags}";

                        string reverseMode = mtr.CanReverse
                            ? "BiDir"
                            : "OneWay";

                        return
                            $"{mtr.Id}={mtr.Current:F2}" +
                            $"[{health}|{reverseMode}|I={mtr.CurrentSenseMilliAmp}mA|RPM={mtr.RpmFeedback}]";
                    });

                summary = $"[Actuator] {string.Join(" ", ordered)} | F_body={Fmt(totalFBody)} T_body={Fmt(totalTBody)}";
            }

            EnqueueLog(summary);
        }

        private void PublishAllocationSummary(ActuatorAllocationReport report)
        {
            string summary =
                $"[Allocation] {report.Reason} " +
                $"reqF={Fmt(report.RequestedForceBody)} reqT={Fmt(report.RequestedTorqueBody)} " +
                $"gotF={Fmt(report.AchievedForceBody)} gotT={Fmt(report.AchievedTorqueBody)} " +
                $"err={report.NormalizedError:F3} " +
                $"sat={report.SaturationRatio:F2} " +
                $"active={report.ActiveThrusterCount} " +
                $"healthy={report.HealthyThrusterCount} " +
                $"limited={report.AuthorityLimited} " +
                $"revClamp={report.ReverseClampCount}";

            EnqueueLog(summary);
        }

        private void LogWorkerLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    _logSignal.WaitOne(100);

                    while (!_cts.IsCancellationRequested && _logQueue.TryDequeue(out var msg))
                    {
                        try
                        {
                            Console.WriteLine(msg);
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private void EnqueueLog(string message)
        {
            if (_disposed)
                return;

            _logQueue.Enqueue(message);
            _logSignal.Set();
        }

        private static string Fmt(Vec3 v)
            => $"({v.X:F2},{v.Y:F2},{v.Z:F2})";

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ActuatorManager));
        }

        /// <summary>
        /// Stops the host-model watchdog and logger; physical output remains HydRust-owned.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            Exception? watchdogFailure = null;
            try
            {
                _watchdogTimer.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            }
            catch (Exception ex) { watchdogFailure = ex; }

            // Neutralize the host allocation immediately, bypassing normal slew-rate limits.
            NeutralizeOutputs("SHUTDOWN");
            _cts.Cancel();
            _logSignal.Set();
            if (!_logThread.Join(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Actuator log worker did not stop; its synchronization resources remain intact.");
            _logSignal.Dispose();
            _cts.Dispose();
            if (watchdogFailure is not null)
                throw new InvalidOperationException("Actuator watchdog did not stop cleanly.", watchdogFailure);

            GC.SuppressFinalize(this);
        }
    }
}
