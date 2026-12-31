using System;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.State.Authority
{
    /// <summary>
    /// Hydronom'un authoritative state güvenlik kapısı.
    ///
    /// Her VehicleOperationalState güncellemesi bu yöneticiden geçmelidir.
    /// Böylece External pose, replay, sim truth veya hatalı fusion çıktısı
    /// ana araç state'ini izinsiz ezemez.
    /// </summary>
    public sealed class StateAuthorityManager
    {
        private StateAuthorityPolicy _policy;

        public StateAuthorityManager(StateAuthorityPolicy? policy = null)
        {
            _policy = (policy ?? StateAuthorityPolicy.CSharpPrimary).Sanitized();
        }

        public StateAuthorityPolicy Policy => _policy;

        public void UpdatePolicy(StateAuthorityPolicy policy)
        {
            _policy = policy.Sanitized();
        }

        public StateUpdateResult Evaluate(
            VehicleOperationalState currentState,
            StateUpdateCandidate candidate,
            DateTime? utcNow = null
        )
        {
            var now = utcNow ?? DateTime.UtcNow;

            StateUpdateResult RejectWithClock(
                VehicleOperationalState curr,
                StateUpdateCandidate cand,
                StateUpdateDecision dec,
                string reason,
                double ageMs,
                double posDelta,
                double speedMps,
                double yawDelta,
                double yawRateDegSec) =>
                StateUpdateResult.Reject(
                    curr,
                    cand,
                    dec,
                    reason,
                    ageMs,
                    posDelta,
                    speedMps,
                    yawDelta,
                    yawRateDegSec,
                    now);
            var policy = _policy.Sanitized();
            var current = currentState.Sanitized();
            var safeCandidate = KeepUnmeasured(current, candidate.Sanitized());

            double candidateAgeMs = Math.Max(0.0, (now - safeCandidate.TimestampUtc).TotalMilliseconds);
            // Distance3DTo maps overflow to zero, which would hide an invalid displacement.
            double dx = current.Pose.X - safeCandidate.Pose.X;
            double dy = current.Pose.Y - safeCandidate.Pose.Y;
            double dz = current.Pose.Z - safeCandidate.Pose.Z;
            double squaredDistance = dx * dx + dy * dy + dz * dz;
            double positionDeltaMeters = double.IsFinite(squaredDistance) ? Math.Sqrt(squaredDistance) : 0.0;

            double dtSeconds = Math.Max(1e-6, (safeCandidate.TimestampUtc - current.TimestampUtc).TotalSeconds);
            // While nobody measured the place, the vehicle moved on. Its first new place is compared with the time since the last known one.
            double horizontalDtSeconds = current.HorizontalObservedUtc is { } seen && seen < current.TimestampUtc
                ? Math.Max(dtSeconds, (safeCandidate.TimestampUtc - seen).TotalSeconds) : dtSeconds;
            double impliedSpeedMps = !double.IsFinite(squaredDistance) ? 0.0
                : Math.Sqrt((dx * dx + dy * dy) / (horizontalDtSeconds * horizontalDtSeconds) + dz * dz / (dtSeconds * dtSeconds));

            // A vehicle whose only other sensor is a compass has no acceptable estimate at all without satellites, so nothing was committed that could count the time.
            // Where no estimate came through for longer than one stays valid, that time was without a measured place as well. A place that is measured and refused
            // does not get here: its height and attitude are committed without it, see StateUpdatePipeline.
            double blindSeconds = current.HorizontalBlindS +
                (safeCandidate.TemporalEvidence is not null && dtSeconds * 1000 > policy.MaxStateAgeMs ? dtSeconds : 0);

            double yawDeltaDeg = NormalizeDeg(safeCandidate.Pose.YawDeg - current.Pose.YawDeg);
            double impliedYawRateDegSec = Math.Abs(yawDeltaDeg) / dtSeconds;

            // Validate the original fields. Sanitization may replace NaN, missing time or frame.
            if (!double.IsFinite(squaredDistance) || !candidate.IsFinite || candidate.Confidence is < 0 or > 1 ||
                candidate.TimestampUtc == default || candidate.TimestampUtc.Kind != DateTimeKind.Utc ||
                now.Kind != DateTimeKind.Utc || candidate.TimestampUtc > now ||
                (candidate.TemporalEvidence is { } evidence &&
                 (!evidence.IsValidFor(candidate.TimestampUtc) || evidence.EvaluatedUtc > now)) ||
                string.IsNullOrWhiteSpace(candidate.VehicleId) ||
                string.Equals(safeCandidate.VehicleId, "UNKNOWN", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(candidate.FrameId) || string.IsNullOrWhiteSpace(candidate.Pose.FrameId) ||
                !string.Equals(safeCandidate.FrameId, safeCandidate.Pose.FrameId, StringComparison.OrdinalIgnoreCase))
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedInvalidData,
                    "Aday durumun sayısal verisi, zamanı, araç kimliği veya referans çerçevesi geçersiz.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            if (!string.Equals(current.VehicleId, safeCandidate.VehicleId, StringComparison.OrdinalIgnoreCase))
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedVehicleMismatch,
                    "Aday state farklı bir araç kimliğine ait.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            if (!IsSourceAllowed(policy, safeCandidate.SourceKind))
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedSourceNotAuthorized,
                    "Aday state kaynağı mevcut authority policy tarafından yetkili değil.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            if (candidateAgeMs > policy.MaxStateAgeMs ||
                (candidate.TemporalEvidence is { } temporal && temporal.AgeMsAt(now) > policy.MaxStateAgeMs) ||
                (!IsInitialAuthoritativeAcquisition(current, safeCandidate) &&
                 safeCandidate.TimestampUtc <= current.TimestampUtc))
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedStaleTimestamp,
                    "Aday durum eski veya son kabul edilen zamandan daha yeni değil.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            if (policy.RequireFrameMatch &&
                !string.Equals(current.FrameId, safeCandidate.FrameId, StringComparison.OrdinalIgnoreCase))
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedFrameMismatch,
                    "Aday state frame bilgisi mevcut authoritative frame ile uyumsuz.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            if (safeCandidate.Confidence < policy.MinConfidence)
            {
                return RejectWithClock(
                    current,
                    safeCandidate,
                    StateUpdateDecision.RejectedLowConfidence,
                    "Aday state güven skoru minimum eşik altında.",
                    candidateAgeMs,
                    positionDeltaMeters,
                    impliedSpeedMps,
                    yawDeltaDeg,
                    impliedYawRateDegSec
                );
            }

            /*
             * İlk authoritative acquisition özel kuralı:
             *
             * Sistem ilk açıldığında current state INITIAL/Unknown olabilir.
             * Bu durumda current pose gerçek bir fiziksel ölçüm değildir; sadece güvenli başlangıç placeholder'ıdır.
             *
             * Bu yüzden ilk güvenilir CSharpFusion/CSharpEstimator candidate geldiğinde
             * teleport ve implied speed kontrollerini uygulamak yanlış sonuç üretir.
             *
             * Önemli:
             * - Bu sadece INITIAL/Unknown/current confidence=0 durumunda geçerlidir.
             * - Source, frame, stale, confidence, finite ve vehicle checks yine yukarıda uygulanır.
             * - İlk kabulden sonra current SourceKind artık CSharpFusion/CSharpEstimator olur.
             * - Sonraki update'lerde teleport/speed/yaw-rate kontrolleri normal şekilde çalışır.
             */
            var isInitialAcquisition = IsInitialAuthoritativeAcquisition(current, safeCandidate);

            if (!isInitialAcquisition)
            {
                // After a time without any measurement a new place far from the last known one is no jump, as long as the vehicle can have drifted there.
                if (positionDeltaMeters > policy.MaxTeleportDistanceMeters + policy.MaxUnobservedDriftMps * blindSeconds || Math.Abs(dz) > policy.MaxTeleportDistanceMeters)
                {
                    return RejectWithClock(
                        current,
                        safeCandidate,
                        StateUpdateDecision.RejectedTeleportDetected,
                        "Aday state ani konum sıçraması oluşturuyor.",
                        candidateAgeMs,
                        positionDeltaMeters,
                        impliedSpeedMps,
                        yawDeltaDeg,
                        impliedYawRateDegSec
                    );
                }

                if (impliedSpeedMps > policy.MaxPlausibleSpeedMps)
                {
                    return RejectWithClock(
                        current,
                        safeCandidate,
                        StateUpdateDecision.RejectedPhysicallyImpossible,
                        "Aday state fiziksel olarak aşırı yüksek hız gerektiriyor.",
                        candidateAgeMs,
                        positionDeltaMeters,
                        impliedSpeedMps,
                        yawDeltaDeg,
                        impliedYawRateDegSec
                    );
                }

                if (impliedYawRateDegSec > policy.MaxPlausibleYawRateDegSec)
                {
                    return RejectWithClock(
                        current,
                        safeCandidate,
                        StateUpdateDecision.RejectedPhysicallyImpossible,
                        "Aday state fiziksel olarak aşırı yüksek yaw rate gerektiriyor.",
                        candidateAgeMs,
                        positionDeltaMeters,
                        impliedSpeedMps,
                        yawDeltaDeg,
                        impliedYawRateDegSec
                    );
                }
            }

            var next = new VehicleOperationalState(
                VehicleId: current.VehicleId,
                TimestampUtc: safeCandidate.TimestampUtc,
                Pose: safeCandidate.Pose,
                Twist: safeCandidate.Twist,
                Attitude: safeCandidate.Attitude,
                SourceKind: safeCandidate.SourceKind,
                AuthorityMode: policy.Mode,
                Confidence: safeCandidate.Confidence,
                FrameId: safeCandidate.FrameId,
                QualitySummary: isInitialAcquisition
                    ? $"INITIAL_ACQUISITION: {safeCandidate.Reason}"
                    : safeCandidate.Reason,
                TraceId: safeCandidate.TraceId
            )
            {
                TemporalEvidence = safeCandidate.TemporalEvidence,
                HorizontalObservedUtc = safeCandidate.TemporalEvidence is not { } parts ? null
                    : parts.HorizontalPosition.Observation?.CaptureUtc ?? current.HorizontalObservedUtc,
                HorizontalBlindS = safeCandidate.TemporalEvidence is not { } seenParts || seenParts.HorizontalPosition.Mode != FusionComponentMode.Unavailable ? 0
                    : current.HorizontalBlindS + (safeCandidate.HorizontalRefused || isInitialAcquisition ? 0 : dtSeconds)
            }.Sanitized();

            return StateUpdateResult.Accept(
                before: current,
                after: next,
                candidate: safeCandidate,
                reason: isInitialAcquisition
                    ? "İlk güvenilir authoritative state acquisition kabul edildi."
                    : "Aday state authority policy tarafından kabul edildi.",
                candidateAgeMs: candidateAgeMs,
                positionDeltaMeters: positionDeltaMeters,
                impliedSpeedMps: impliedSpeedMps,
                yawDeltaDeg: yawDeltaDeg,
                impliedYawRateDegSec: impliedYawRateDegSec,
                evaluatedUtc: now
            );
        }

        /// <summary>
        /// A component without any evidence says nothing about the vehicle, so the last known value stays. Its evidence stays Unavailable, and nobody
        /// may take it for a measurement. Taken as a value, its zero would be a jump to the origin: the whole estimate would be refused, and with it
        /// the height and the attitude that are still measured.
        /// </summary>
        private static StateUpdateCandidate KeepUnmeasured(VehicleOperationalState current, StateUpdateCandidate candidate)
        {
            if (candidate.TemporalEvidence is not { } e || IsInitialAuthoritativeAcquisition(current, candidate)) return candidate;
            static bool Nothing(FusionComponentEvidence c) => c.Mode == FusionComponentMode.Unavailable;
            var pose = candidate.Pose;
            var attitude = candidate.Attitude;
            if (Nothing(e.HorizontalPosition)) pose = pose with { X = current.Pose.X, Y = current.Pose.Y };
            if (Nothing(e.VerticalPosition)) pose = pose with { Z = current.Pose.Z };
            if (Nothing(e.Yaw)) (pose, attitude) = (pose with { YawDeg = current.Pose.YawDeg }, attitude with { YawDeg = current.Attitude.YawDeg });
            if (Nothing(e.Roll)) attitude = attitude with { RollDeg = current.Attitude.RollDeg };
            if (Nothing(e.Pitch)) attitude = attitude with { PitchDeg = current.Attitude.PitchDeg };
            return candidate with { Pose = pose, Attitude = attitude };
        }

        private static bool IsInitialAuthoritativeAcquisition(
            VehicleOperationalState current,
            StateUpdateCandidate candidate)
        {
            var currentLooksInitial =
                current.SourceKind == VehicleStateSourceKind.Unknown &&
                current.Confidence <= 0.0 &&
                string.Equals(current.QualitySummary, "INITIAL", StringComparison.OrdinalIgnoreCase);

            if (!currentLooksInitial)
                return false;

            return candidate.SourceKind == VehicleStateSourceKind.CSharpFusion ||
                   candidate.SourceKind == VehicleStateSourceKind.CSharpEstimator ||
                   candidate.SourceKind == VehicleStateSourceKind.PhysicsTruth ||
                   candidate.SourceKind == VehicleStateSourceKind.ReplayEstimate;
        }

        private static bool IsSourceAllowed(StateAuthorityPolicy policy, VehicleStateSourceKind source)
        {
            // Undefined values include retired source IDs and must never be explicitly authorized.
            if (!Enum.IsDefined(source) || source == VehicleStateSourceKind.Unknown ||
                !Enum.IsDefined(policy.Mode) || policy.Mode == StateAuthorityMode.Disabled ||
                policy.Mode == StateAuthorityMode.CompareOnly)
                return false;

            if (source == VehicleStateSourceKind.PhysicsTruth)
                return policy.Mode == StateAuthorityMode.Simulation &&
                       policy.AllowPhysicsTruthAsAuthorityInSimulation &&
                       policy.ExplicitAllowedSources.Contains(source);

            if (source == VehicleStateSourceKind.ReplayEstimate && policy.Mode != StateAuthorityMode.Replay)
                return false;

            return policy.ExplicitAllowedSources.Contains(source);
        }

        private static double NormalizeDeg(double deg)
        {
            if (!double.IsFinite(deg))
                return 0.0;

            deg %= 360.0;

            if (deg > 180.0)
                deg -= 360.0;

            if (deg < -180.0)
                deg += 360.0;

            return deg;
        }
    }
}