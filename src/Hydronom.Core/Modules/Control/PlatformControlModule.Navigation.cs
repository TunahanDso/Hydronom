using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    public sealed partial class PlatformControlModule
    {
        /*
         * Trajectory-aware navigation control.
         *
         * Paket-8H:
         * Obstacle-bypass / local-detour takip davranÄ±ÅŸÄ± tekne kinematiÄŸine gÃ¶re ÅŸekillendirildi.
         *
         * KÃ¶k problem:
         * Planner artÄ±k doÄŸru ÅŸekilde obstacle-bypass path seÃ§iyor fakat control katmanÄ±
         * lookahead/local-detour noktasÄ±nÄ± takip ederken speed-error yÃ¼zÃ¼nden negatif Fx Ã¼retiyordu.
         * Tekne bu yÃ¼zden bypass noktasÄ±na ileri yay Ã§izerek gitmek yerine, fren/geri/yan/yaw
         * karÄ±ÅŸÄ±mÄ±yla dubanÄ±n yanÄ±nda sÃ¼rÃ¼nÃ¼yordu.
         *
         * Yeni davranÄ±ÅŸ:
         * - obstacle-bypass / local-detour / detour reason gÃ¶rÃ¼lÃ¼rse bypass-follow mode aÃ§Ä±lÄ±r.
         * - bypass-follow modunda reverse surge yasaklanÄ±r.
         * - yÃ¼ksek heading error olsa bile kÃ¼Ã§Ã¼k pozitif forward-flow korunur.
         * - lateral Fy sÄ±nÄ±rlandÄ±rÄ±lÄ±r; tekne yanlamasÄ±na hedef kovalamaz.
         * - yaw moment saturasyona daha az gider; araÃ§ Ã¶nce akÄ±ÅŸla dÃ¶nerek bypass noktasÄ±na yaklaÅŸÄ±r.
         */
        private ControlOutput Navigate(
            ControlIntent intent,
            VehicleState state,
            double dt,
            bool avoidanceMode,
            VehicleCapabilityProfile capability)
        {
            capability = capability.Sanitized();

            var target = SanitizeVec(intent.TargetPosition);

            var dx = Safe(target.X - state.Position.X);
            var dy = Safe(target.Y - state.Position.Y);

            var distance = Math.Sqrt(dx * dx + dy * dy);

            var geometricHeadingDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;

            var targetHeadingDeg = double.IsFinite(intent.TargetHeadingDeg)
                ? NormalizeDeg(intent.TargetHeadingDeg)
                : NormalizeDeg(geometricHeadingDeg);

            bool sternFirst = intent.Backwards && capability.HasReverseAuthority;
            if (sternFirst) targetHeadingDeg = NormalizeDeg(targetHeadingDeg + 180.0);

            double brakingMps2 = BrakingMps2(capability);
            double groundSpeed = SpeedForCrab(intent.DesiredForwardSpeedMps, intent.DistanceToStopM, brakingMps2);
            bool beforePlace = HoldsAgainstTheWater(capability) && (intent.DistanceToStopM ?? double.PositiveInfinity) < BeforePlaceM;
            // An order with a negative speed names the heading of the bow and means the way of the stern, like an order that goes backwards. Reckoned as a way ahead, the water
            // and the speed change sides: a boat that backed out from beside a rock took the heading across the current for the right one and was carried onto it.
            bool backsOut = intent.AllowReverse && intent.DesiredForwardSpeedMps < 0.0 && capability.HasReverseAuthority;
            var crab = Crab(targetHeadingDeg, groundSpeed, (sternFirst || backsOut) && !OnWheels, beforePlace);
            targetHeadingDeg = crab.HeadingDeg;

            var headingErrorDeg = NormalizeDeg(targetHeadingDeg - state.Orientation.YawDeg);

            var velocityBody = state.Orientation.WorldToBody(state.LinearVelocity);
            var targetBody = state.Orientation.WorldToBody(new Vec3(dx, dy, 0.0));

            var forwardSpeed = Safe(velocityBody.X);
            var lateralSpeed = Safe(velocityBody.Y);
            var yawRateDeg = Safe(state.AngularVelocity.Z);

            var absHeadingError = Math.Abs(headingErrorDeg);
            var absYawRate = Math.Abs(yawRateDeg);

            var geometryEscapeRecoveryMode = IsGeometryEscapeRecoveryIntent(
                intent,
                avoidanceMode);

            var bypassFollowMode =
                !geometryEscapeRecoveryMode &&
                IsBypassFollowIntent(
                    intent,
                    avoidanceMode);

            var desiredSpeed = ResolveTrajectoryDesiredSpeed(
                intent,
                avoidanceMode,
                bypassFollowMode,
                CruiseCeilingMps);

            var speedLimit = ComputeOptimalSpeedLimit(
                intent,
                distance,
                absHeadingError,
                absYawRate,
                avoidanceMode,
                bypassFollowMode,
                CruiseCeilingMps);

            /*
             * Paket-8H:
             * Bypass takipte reverse surge yasaktÄ±r.
             *
             * Sebep:
             * local-detour ileri/yan tarafta iken speed error negatif kalabiliyor ve Fx tersine dÃ¶nÃ¼yor.
             * Tekne bu durumda bypass rotasÄ±nÄ± takip etmek yerine obstacle yanÄ±nda debeleniyor.
             */
            var allowReverseForNavigation =
                intent.AllowReverse &&
                !bypassFollowMode;

            if (intent.DistanceToStopM is { } stopDistance)
                speedLimit = Math.Min(speedLimit, SpeedToStopWithinMps(Math.Max(0.0, stopDistance), brakingMps2));

            var gatedDesiredSpeed = Math.Clamp(
                desiredSpeed,
                allowReverseForNavigation ? -speedLimit : 0.0,
                speedLimit);

            if (!allowReverseForNavigation && gatedDesiredSpeed < 0.0)
                gatedDesiredSpeed = 0.0;

            if (bypassFollowMode && distance > 0.75)
            {
                /*
                 * Bypass rotasÄ±nda tamamen sÄ±fÄ±r speed, aracÄ±n yaw saturasyonunda dÃ¶nÃ¼p kalmasÄ±na
                 * sebep oluyor. KÃ¼Ã§Ã¼k pozitif akÄ±ÅŸ ÅŸart.
                 */
                var minimumBypassSpeed = ResolveMinimumBypassSpeed(
                    absHeadingError,
                    absYawRate,
                    intent.RiskLevel);

                gatedDesiredSpeed = Math.Max(
                    gatedDesiredSpeed,
                    Math.Min(minimumBypassSpeed, speedLimit));
            }

            // Astern the pull is backwards from the first moment: a boat before a bank has no room for a turn.
            bool astern = sternFirst && !OnWheels;
            if (astern) gatedDesiredSpeed = absHeadingError < 85.0 ? -Math.Abs(gatedDesiredSpeed) : 0.0;

            // With the bow turned into the current only a part of the wanted speed lies ahead, and none or less when the way leads downstream.
            if (!astern && !avoidanceMode && !bypassFollowMode && beforePlace)
            {
                double open = (CrabLimitDeg(groundSpeed) - MaxCrabInWaterDeg) / (180.0 - MaxCrabInWaterDeg);
                gatedDesiredSpeed *= 1.0 - open * (1.0 - crab.AheadShare);
            }

            var gatedSpeedError = gatedDesiredSpeed - forwardSpeed;

            var dyn = DynamicsModel;
            var feedForwardFx = ComputeSpeedFeedForwardFx(gatedDesiredSpeed - crab.DriftAheadMps, dyn);
            var massGainScale = dyn.Enabled ? dyn.MassRatio : 1.0;

            var fx =
                feedForwardFx +
                gatedSpeedError * SpeedKp * MaxFxN * massGainScale;

            var turnAlign = absHeadingError >= 55.0 || absYawRate >= 95.0;

            if (bypassFollowMode)
            {
                /*
                 * Bypass takipte ileri akÄ±ÅŸ tamamen Ã¶ldÃ¼rÃ¼lmez.
                 * BÃ¼yÃ¼k heading hatasÄ±nda bile tekne kÃ¼Ã§Ã¼k bir yay Ã§izerek dÃ¶nmelidir.
                 */
                if (turnAlign && fx > 0.0)
                    fx *= 0.45;

                if (absHeadingError >= 100.0 && fx > 0.0)
                    fx *= 0.35;

                var minimumForwardFx = ResolveMinimumBypassForwardFx(
                    distance,
                    absHeadingError,
                    absYawRate,
                    intent.RiskLevel);

                if (distance > 0.75 && fx < minimumForwardFx)
                    fx = minimumForwardFx;

                /*
                 * Reverse surge bypass takipte kesin kapalÄ±.
                 */
                if (fx < 0.0)
                    fx = minimumForwardFx;
            }
            else
            {
                /*
                 * Eski stabil davranÄ±ÅŸ:
                 * Heading error Ã§ok bÃ¼yÃ¼kse ya da yaw rate Ã§ok yÃ¼ksekse ileri thrust azaltÄ±lÄ±r.
                 */
                if (turnAlign && fx > 0.0)
                    fx *= 0.18;

                if (absHeadingError >= 85.0 && fx > 0.0)
                    fx = 0.0;

                if (!intent.AllowReverse && !astern && fx < 0.0 && !(avoidanceMode && forwardSpeed > 0.05))
                    fx = 0.0;
            }

            // Slowing down is not driving backwards, so it needs no permission to reverse.
            double brakeForceN = BrakeInTimeN(forwardSpeed, intent.DistanceToStopM, brakingMps2, MaxBrakeForceN(capability));
            // Whoever is told to go astern while still running ahead has nothing ahead to run on for.
            if (astern && forwardSpeed > 0.1) brakeForceN = -MaxBrakeForceN(capability);
            bool braking = brakeForceN < 0.0 || (fx < 0.0 && forwardSpeed > 0.05 && capability.HasReverseAuthority);
            if (brakeForceN < 0.0) fx = Math.Min(fx, brakeForceN);

            /*
             * Yaw kontrol:
             * AÃ§Ä±k PD:
             * - headingError pozitifse pozitif yaw moment ister.
             * - yawRate pozitifse damping negatif yÃ¶nde Ã§alÄ±ÅŸÄ±r.
             */
            var yawP = headingErrorDeg * HeadingKp;
            var yawD = -yawRateDeg * HeadingKd * 1.45;

            var yawCommandNorm = yawP + yawD;
            if (dyn.Enabled)
            {
                // Physics-based inertia scaling + angular drag feedforward compensation
                double wzRad = yawRateDeg * (Math.PI / 180.0);
                double angDragNm = dyn.AngularLinearDragZ * wzRad + dyn.AngularQuadraticDragZ * wzRad * Math.Abs(wzRad);
                double yawScale = dyn.InertiaZRatio / dyn.RudderYawEffectivenessScale;
                yawCommandNorm = yawCommandNorm * yawScale + (angDragNm * 0.35 / MaxTzNm);
            }

            if (absHeadingError >= 20.0 && Math.Abs(yawCommandNorm) < 0.18)
                yawCommandNorm = headingErrorDeg >= 0.0 ? 0.18 : -0.18;

            if (absHeadingError >= 65.0 && Math.Abs(yawCommandNorm) < 0.35)
                yawCommandNorm = headingErrorDeg >= 0.0 ? 0.35 : -0.35;

            yawCommandNorm = Math.Clamp(yawCommandNorm, -1.0, 1.0);

            if (bypassFollowMode)
            {
                /*
                 * Rudder/yaw saturasyonu bypass sÄ±rasÄ±nda tekneyi olduÄŸu yerde dÃ¶ndÃ¼rÃ¼yor.
                 * Biraz yaw otoritesi kalacak ama ileri akÄ±ÅŸla beraber ark Ã§izilecek.
                 */
                var yawLimit = ResolveBypassYawLimit(
                    absHeadingError,
                    absYawRate,
                    intent.RiskLevel);

                yawCommandNorm = Math.Clamp(
                    yawCommandNorm,
                    -yawLimit,
                    yawLimit);
            }

            var tz = StopTurnInTimeNm(TurnMomentNm(headingErrorDeg, yawRateDeg, capability) ?? yawCommandNorm * MaxTzNm, headingErrorDeg, yawRateDeg, capability);

            // Slowing down does not tighten a turn that comes from the push itself; it only starts the turn later.
            if (intent.TurnKeepsClear == true && !astern && (intent.DistanceToStopM is not { } way || forwardSpeed <= SpeedToStopWithinMps(Math.Max(0.0, way), brakingMps2)))
                fx = Math.Max(fx, Math.Min(Math.Abs(tz) * capability.SurgeNPerYawNm, MaxFxN));

            // Without reverse thrust there is no turn without a push. Refusing the push would leave the vehicle where it is.
            // The push is the one of a slow turn: more of it does not make the turn tighter, only faster.
            if (turnAlign && !braking && !astern && forwardSpeed < TurningSpeedMps && intent.TurnKeepsClear != false)
                fx = Math.Max(fx, Math.Min(Math.Abs(tz) * capability.SurgeNPerYawNm, ComputeSpeedFeedForwardFx(TurningSpeedMps, dyn)));

            if (intent.TurnKeepsClear == false && capability.SurgeNPerYawNm > 0.0) (fx, tz) = (Math.Min(fx, 0.0), 0.0);

            /*
             * Lateral path correction:
             * Lookahead noktasÄ± gÃ¶vde ekseninde saÄŸ/sol tarafta kalÄ±yorsa sÄ±nÄ±rlÄ± sway Ã¼retir.
             *
             * Paket-8H:
             * Bypass takipte lateral kuvvet daha da sÄ±nÄ±rlandÄ±rÄ±lÄ±r.
             * Aksi halde araÃ§ local-detour noktasÄ±nÄ± yanlayarak kovalamaya Ã§alÄ±ÅŸÄ±yor.
             */
            var lateralErrorBody = Safe(targetBody.Y);

            var fyLimitRatio = bypassFollowMode
                ? 0.20
                : 0.35;

            var fyPath = Math.Clamp(
                lateralErrorBody * 1.35 - lateralSpeed * 2.25,
                -MaxFyN * fyLimitRatio,
                MaxFyN * fyLimitRatio);

            var secondary = StabilizeSecondaryAxes(intent, state, dt);

            var rawCommand = new DecisionCommand(
                fx: fx,
                fy: secondary.Fy + fyPath,
                fz: secondary.Fz,
                tx: secondary.Tx,
                ty: secondary.Ty,
                tz: tz
            );

            var command = ApplyCapabilityLimits(
                rawCommand,
                capability,
                avoidanceMode,
                intent.AllowReverse || braking || astern);
            if (brakeForceN < -MaxFxN)
                command = command with { Fx = Math.Max(brakeForceN, -MaxBrakeForceN(capability)) };
            else if (astern && fx < -MaxFxN)
                command = command with { Fx = Math.Max(fx, -MaxBrakeForceN(capability)) }; // A heavy hull needs more than the general bound, as ahead.
            command = MoveInAir(command, state, headingErrorDeg, gatedDesiredSpeed, intent.DistanceToStopM, intent.AllowReverse, capability, crab.AheadShare, crab.DriftAheadMps);
            command = MoveOnWheels(command, state, headingErrorDeg, sternFirst ? -gatedDesiredSpeed : gatedDesiredSpeed, dt, capability, holds: false);

            var mode = geometryEscapeRecoveryMode
                ? "GEOMETRY_ESCAPE_RECOVERY_CONTROL"
                : bypassFollowMode
                    ? "BYPASS_TRAJECTORY_CONTROL"
                    : avoidanceMode
                        ? "AVOID_TRAJECTORY_CONTROL"
                        : "TRAJECTORY_CONTROL";

            var reason = !Explains ? string.Empty :
                $"{mode} intent={intent.Kind} " +
                $"dist={distance:F2}m " +
                $"targetHead={targetHeadingDeg:F1}deg " +
                $"geoHead={geometricHeadingDeg:F1}deg " +
                $"headErr={headingErrorDeg:F1}deg " +
                $"yawRate={yawRateDeg:F1}degps " +
                $"v={forwardSpeed:F2}->{desiredSpeed:F2}/{gatedDesiredSpeed:F2}mps " +
                $"vLimit={speedLimit:F2} " +
                $"turnAlign={turnAlign} " +
                $"bypassFollow={bypassFollowMode} " +
                $"reverseNav={allowReverseForNavigation} " +
                $"targetBody=({targetBody.X:F2},{targetBody.Y:F2}) " +
                $"risk={intent.RiskLevel:F2} " +
                $"cap={capability.Summary} " +
                $"src={intent.Reason}";

            return new ControlOutput(
                command,
                mode,
                reason);
        }

        private ControlOutput HoldPosition(
            ControlIntent intent,
            VehicleState state,
            double dt,
            VehicleCapabilityProfile capability)
        {
            capability = capability.Sanitized();

            var target = SanitizeVec(intent.TargetPosition);

            var dx = Safe(target.X - state.Position.X);
            var dy = Safe(target.Y - state.Position.Y);

            var velocityBody = state.Orientation.WorldToBody(state.LinearVelocity);

            var targetWorld = new Vec3(dx, dy, 0.0);
            var targetBody = state.Orientation.WorldToBody(targetWorld);

            var headingDeg = intent.TargetHeadingDeg;
            double away = Math.Sqrt(dx * dx + dy * dy);
            // A vehicle that can only push ahead holds its place by facing what carries it away.
            bool intoTheWater = HoldsAgainstTheWater(capability);
            var crab = InAir ? Crab(Math.Atan2(dy, dx) * 180.0 / Math.PI, SpeedForCrab(away, away, 0.0))
                : intoTheWater ? Crab(Math.Atan2(dy, dx) * 180.0 / Math.PI, Math.Min(0.3, 0.2 * away)) : Crab(headingDeg, 0.0);
            if (InAir && CompensatesDrift && DriftWorldMps.Length > 0.3 || intoTheWater) headingDeg = crab.HeadingDeg;
            double driftAhead = !CompensatesDrift ? 0.0 : DriftWorldMps.X * Math.Cos(state.Orientation.YawDeg * Math.PI / 180.0) + DriftWorldMps.Y * Math.Sin(state.Orientation.YawDeg * Math.PI / 180.0);

            var fx = targetBody.X * HoldNPerM() + ComputeSpeedFeedForwardFx(-driftAhead, DynamicsModel) - velocityBody.X * HoldDampingNsPerM(DynamicsModel.SurgeDragLinear);
            // Damping alone still passes the point when the vehicle comes in fast.
            double brakeForceN = BrakeInTimeN(velocityBody.X, Math.Max(0.0, targetBody.X), BrakingMps2(capability), MaxBrakeForceN(capability));
            if (brakeForceN < 0.0) fx = Math.Min(fx, brakeForceN);
            var fy = targetBody.Y * HoldNPerM() - velocityBody.Y * HoldDampingNsPerM(DynamicsModel.SurgeDragLinear);

            var headingErrorDeg = NormalizeDeg(headingDeg - state.Orientation.YawDeg);
            var yawRateDeg = Safe(state.AngularVelocity.Z);

            var yawCommandNorm =
                headingErrorDeg * HeadingKp -
                yawRateDeg * HeadingKd * 1.45;

            yawCommandNorm = Math.Clamp(yawCommandNorm, -1.0, 1.0);

            var tz = StopTurnInTimeNm(TurnMomentNm(headingErrorDeg, yawRateDeg, capability) ?? yawCommandNorm * MaxTzNm, headingErrorDeg, yawRateDeg, capability);

            var secondary = StabilizeSecondaryAxes(intent, state, dt);

            var rawCommand = new DecisionCommand(
                fx: fx,
                fy: fy,
                fz: secondary.Fz,
                tx: secondary.Tx,
                ty: secondary.Ty,
                tz: tz
            );

            var command = ApplyCapabilityLimits(
                rawCommand,
                capability,
                avoidanceMode: false,
                allowReverse: intent.AllowReverse || brakeForceN < 0.0);
            if (brakeForceN < 0.0)
                command = command with { Fx = Math.Max(fx, -MaxBrakeForceN(capability)) };
            command = MoveInAir(command, state, headingErrorDeg, Math.Max(0.0, targetBody.X), Math.Max(0.0, targetBody.X), intent.AllowReverse, capability,
                1.0, driftAhead);
            // Only a vehicle on its wheels can roll back to its place as easily as ahead.
            if (OnWheels)
                command = MoveOnWheels(command, state, headingErrorDeg, Math.Abs(targetBody.X) < 0.1 ? 0.0 : Math.Clamp(0.6 * targetBody.X, capability.HasReverseAuthority ? -0.4 : 0.0, 0.4), dt, capability, holds: true);

            return new ControlOutput(
                command,
                "HOLD_CONTROL",
                !Explains ? string.Empty : $"HOLD posErr=({dx:F2},{dy:F2}) " +
                $"headErr={headingErrorDeg:F1} " +
                $"cap={capability.Summary} " +
                $"src={intent.Reason}");
        }

        // Pull toward the held point: 8 N/m as before, and as much acceleration for a vehicle that is heavier than 40 kg.
        private double HoldNPerM() => Math.Max(8.0, 0.2 * DynamicsModel.SurgeMassKg);

        /// <summary>
        /// Damping with which the vehicle comes to the held point without passing it. A fixed one of 4 Ns/m relied on the water: a wheeled vehicle
        /// of 40 kg rolled past its target and had to turn around.
        /// </summary>
        private double HoldDampingNsPerM(double dragLinear) =>
            Math.Max(4.0, 2.0 * Math.Sqrt(HoldNPerM() * Math.Max(0.0, DynamicsModel.SurgeMassKg)) - Math.Max(0.0, dragLinear));

        // Speed of a vehicle that can only turn while it moves.
        private const double TurningSpeedMps = 0.4;

        // Share of the reverse thrust that the speed plan relies on. The rest covers the lag of the drives and estimation errors.
        private const double BrakingShare = 0.5;

        // The force range of the controller is made for light boats. A heavy vehicle may brake with what its own drives give, up to a firm stop.
        private const double FirmBrakeMps2 = 1.5;

        private double MaxBrakeForceN(VehicleCapabilityProfile capability) =>
            Math.Min(capability.NegativeSurgeAuthority, Math.Max(MaxFxN, DynamicsModel.SurgeMassKg * FirmBrakeMps2));

        /// <summary>Deceleration that the vehicle can count on. 0 without reverse thrust or without a known mass.</summary>
        private double BrakingMps2(VehicleCapabilityProfile capability) =>
            DynamicsModel.SurgeMassKg > 0.0 && capability.HasReverseAuthority && capability.ReverseConfidence > 0.05
                ? BrakingShare * Math.Min(Math.Max(MaxFxN, DynamicsModel.SurgeDragLinear > 0.0 ? 0.35 * FirmBrakeMps2 * DynamicsModel.SurgeMassKg : 0.0), capability.NegativeSurgeAuthority) / DynamicsModel.SurgeMassKg : 0.0;

        /// <summary>Highest speed from which the vehicle still stops within the way: with reverse thrust, or else by its drag alone.</summary>
        private double SpeedToStopWithinMps(double wayM, double brakingMps2)
        {
            if (brakingMps2 > 0.0) return Math.Sqrt(2.0 * brakingMps2 * wayM);
            return Hydronom.Core.Planning.Planners.ObstacleStopRule.CoastingSpeedMps(wayM, DynamicsModel.SurgeMassKg, DynamicsModel.SurgeDragLinear, DynamicsModel.SurgeDragQuadratic);
        }

        /// <summary>
        /// Force that stops the vehicle at the end of the way, once waiting longer would make that impossible. The speed gains alone brake too
        /// weakly for a heavy vehicle with little drag.
        /// </summary>
        private double BrakeInTimeN(double forwardSpeedMps, double? distanceToStopM, double brakingMps2, double maxForceN)
        {
            if (brakingMps2 <= 0.0 || distanceToStopM is not { } distance || forwardSpeedMps <= 0.2) return 0.0;
            double needed = forwardSpeedMps * forwardSpeedMps / (2.0 * Math.Max(distance, 0.1));
            return needed < brakingMps2 ? 0.0 : -Math.Min(DynamicsModel.SurgeMassKg * needed, maxForceN);
        }

        /// <summary>
        /// Moment of a damped turn from the inertia of the vehicle. Null when its inertia or its moment is unknown, such as for a rudder.
        /// The fixed gains were scaled by moment divided by thrust, Nm by N, and left a boat with 0.7 Nm of the 4 Nm that it has.
        /// </summary>
        private double? TurnMomentNm(double headingErrorDeg, double yawRateDeg, VehicleCapabilityProfile capability)
        {
            double authority = Math.Min(MaxTurnNm, Math.Min(capability.PositiveYawAuthority, capability.NegativeYawAuthority));
            if (DynamicsModel.YawInertiaKgM2 <= 0.0 || authority <= 0.0) return null;
            return TurnModel.MomentNm(headingErrorDeg * Math.PI / 180.0, yawRateDeg * Math.PI / 180.0, DynamicsModel.YawInertiaKgM2, authority,
                DynamicsModel.YawDragLinear, DynamicsModel.YawDragQuadratic);
        }

        /// <summary>
        /// Replaces the yaw moment by a braking one, once waiting longer would let the vehicle turn past its heading. The gains alone rely on
        /// the water to stop a turn, which a wheeled or heavy vehicle does not have.
        /// </summary>
        private double StopTurnInTimeNm(double momentNm, double headingErrorDeg, double yawRateDeg, VehicleCapabilityProfile capability)
        {
            double inertia = DynamicsModel.YawInertiaKgM2;
            double authority = Math.Min(MaxTurnNm, Math.Min(capability.PositiveYawAuthority, capability.NegativeYawAuthority));
            double error = headingErrorDeg * Math.PI / 180.0, rate = yawRateDeg * Math.PI / 180.0;
            if (inertia <= 0.0 || authority <= 0.0 || error * rate <= 0.0 || Math.Abs(rate) < 0.1) return momentNm;
            double needed = rate * rate / (2.0 * Math.Max(Math.Abs(error), 0.02)), available = authority / inertia;
            if (needed < BrakingShare * available) return momentNm;
            double brake = Math.Sign(rate) * inertia * Math.Min(needed, available);
            return rate > 0.0 ? Math.Min(momentNm, -brake) : Math.Max(momentNm, -brake);
        }

        private static bool IsGeometryEscapeRecoveryIntent(
            ControlIntent intent,
            bool avoidanceMode)
        {
            if (!avoidanceMode)
                return false;

            var reason = intent.Reason ?? string.Empty;

            return ContainsIgnoreCase(reason, "GEOM_ESCAPE_RECOVERY");
        }

        private static bool IsBypassFollowIntent(
            ControlIntent intent,
            bool avoidanceMode)
        {
            if (!avoidanceMode)
                return false;

            var reason = intent.Reason ?? string.Empty;
            var kind = intent.Kind.ToString();

            return
                ContainsIgnoreCase(reason, "obstacle-bypass") ||
                ContainsIgnoreCase(reason, "local-detour") ||
                ContainsIgnoreCase(reason, "BYPASS") ||
                ContainsIgnoreCase(reason, "detour") ||
                ContainsIgnoreCase(kind, "Avoid");
        }

        private static double ResolveMinimumBypassSpeed(
            double absHeadingErrorDeg,
            double absYawRateDeg,
            double riskLevel)
        {
            var risk = Math.Clamp(Safe(riskLevel), 0.0, 1.0);

            var speed = 0.28;

            if (absHeadingErrorDeg >= 85.0)
                speed = 0.18;
            else if (absHeadingErrorDeg >= 65.0)
                speed = 0.22;

            if (absYawRateDeg >= 120.0)
                speed = Math.Min(speed, 0.16);
            else if (absYawRateDeg >= 85.0)
                speed = Math.Min(speed, 0.20);

            if (risk >= 0.85)
                speed = Math.Min(speed, 0.18);
            else if (risk >= 0.70)
                speed = Math.Min(speed, 0.22);

            return Math.Clamp(speed, 0.12, 0.35);
        }

        private static double ResolveMinimumBypassForwardFx(
            double distanceMeters,
            double absHeadingErrorDeg,
            double absYawRateDeg,
            double riskLevel)
        {
            if (!double.IsFinite(distanceMeters) || distanceMeters <= 0.75)
                return 0.0;

            var risk = Math.Clamp(Safe(riskLevel), 0.0, 1.0);

            var ratio = 0.105;

            if (absHeadingErrorDeg >= 90.0)
                ratio = 0.055;
            else if (absHeadingErrorDeg >= 70.0)
                ratio = 0.075;

            if (absYawRateDeg >= 120.0)
                ratio *= 0.55;
            else if (absYawRateDeg >= 85.0)
                ratio *= 0.72;

            if (risk >= 0.85)
                ratio *= 0.55;
            else if (risk >= 0.70)
                ratio *= 0.75;

            return Math.Clamp(
                MaxFxN * ratio,
                0.18,
                MaxFxN * 0.14);
        }

        private static double ResolveBypassYawLimit(
            double absHeadingErrorDeg,
            double absYawRateDeg,
            double riskLevel)
        {
            var risk = Math.Clamp(Safe(riskLevel), 0.0, 1.0);

            var limit = 0.68;

            if (absHeadingErrorDeg >= 90.0)
                limit = 0.48;
            else if (absHeadingErrorDeg >= 70.0)
                limit = 0.56;

            if (absYawRateDeg >= 120.0)
                limit = Math.Min(limit, 0.42);
            else if (absYawRateDeg >= 85.0)
                limit = Math.Min(limit, 0.52);

            if (risk >= 0.85)
                limit = Math.Min(limit, 0.46);
            else if (risk >= 0.70)
                limit = Math.Min(limit, 0.56);

            return Math.Clamp(limit, 0.35, 0.72);
        }

        private static double ComputeSpeedFeedForwardFx(
            double desiredSpeedMps,
            ControlDynamicsAdaptation? dynamics = null)
        {
            desiredSpeedMps = Safe(desiredSpeedMps);

            if (Math.Abs(desiredSpeedMps) <= 1e-6)
                return 0.0;

            if (dynamics is { Enabled: true } d && (d.LinearDragX > 1e-6 || d.QuadraticDragX > 1e-6))
            {
                return
                    d.LinearDragX * desiredSpeedMps +
                    d.QuadraticDragX * desiredSpeedMps * Math.Abs(desiredSpeedMps);
            }

            // The drag of the vehicle itself holds in every twin mode. The constants below fit one hull only and are left for an unknown drag.
            if (dynamics is { SurgeDragLinear: > 1e-6 } or { SurgeDragQuadratic: > 1e-6 })
                return dynamics.SurgeDragLinear * desiredSpeedMps + dynamics.SurgeDragQuadratic * desiredSpeedMps * Math.Abs(desiredSpeedMps);

            return
                SpeedLinearFeedForwardNPerMps * desiredSpeedMps +
                SpeedQuadraticFeedForwardNPerMps2 * desiredSpeedMps * Math.Abs(desiredSpeedMps);
        }

        /// <summary>The fixed value fits small boats. A vehicle whose limits are known to reach further brings its own.</summary>
        private double CruiseCeilingMps => DynamicsModel.CruiseCeilingMps > 0.0 ? DynamicsModel.CruiseCeilingMps : 2.25;

        private static double ResolveTrajectoryDesiredSpeed(
            ControlIntent intent,
            bool avoidanceMode,
            bool bypassFollowMode,
            double ceilingMps)
        {
            var maxSpeed = bypassFollowMode
                ? 0.85
                : avoidanceMode
                    ? 1.10
                    : ceilingMps;

            return Math.Clamp(
                Safe(intent.DesiredForwardSpeedMps),
                intent.AllowReverse && !bypassFollowMode ? -maxSpeed : 0.0,
                maxSpeed);
        }

        private static double ComputeOptimalSpeedLimit(
            ControlIntent intent,
            double distanceMeters,
            double absHeadingErrorDeg,
            double absYawRateDeg,
            bool avoidanceMode,
            bool bypassFollowMode,
            double ceilingMps)
        {
            var limit = bypassFollowMode
                ? 0.85
                : avoidanceMode
                    ? 1.10
                    : ceilingMps;

            if (!double.IsFinite(distanceMeters) || distanceMeters <= 0.15)
                return 0.0;

            if (distanceMeters <= 0.45)
                limit = Math.Min(limit, 0.22);
            else if (distanceMeters <= 0.80)
                limit = Math.Min(limit, 0.38);
            else if (distanceMeters <= 1.25)
                limit = Math.Min(limit, 0.58);

            if (bypassFollowMode)
            {
                /*
                 * Bypass sÄ±rasÄ±nda heading error speed'i Ã¶ldÃ¼rmez; sadece limitler.
                 * Tam sÄ±fÄ±r hÄ±z, local-detour takipte kÃ¶tÃ¼ davranÄ±yor.
                 */
                if (absHeadingErrorDeg >= 115.0)
                    limit = Math.Min(limit, 0.18);
                else if (absHeadingErrorDeg >= 95.0)
                    limit = Math.Min(limit, 0.25);
                else if (absHeadingErrorDeg >= 75.0)
                    limit = Math.Min(limit, 0.38);
                else if (absHeadingErrorDeg >= 55.0)
                    limit = Math.Min(limit, 0.55);
            }
            else
            {
                if (absHeadingErrorDeg >= 105.0)
                    limit = 0.0;
                else if (absHeadingErrorDeg >= 85.0)
                    limit = Math.Min(limit, 0.25);
                else if (absHeadingErrorDeg >= 70.0)
                    limit = Math.Min(limit, 0.45);
                else if (absHeadingErrorDeg >= 55.0)
                    limit = Math.Min(limit, 0.70);
                else if (absHeadingErrorDeg >= 40.0)
                    limit = Math.Min(limit, 1.00);
            }

            if (absYawRateDeg >= 150.0)
                limit = Math.Min(limit, bypassFollowMode ? 0.20 : 0.25);
            else if (absYawRateDeg >= 110.0)
                limit = Math.Min(limit, bypassFollowMode ? 0.28 : 0.45);
            else if (absYawRateDeg >= 80.0)
                limit = Math.Min(limit, bypassFollowMode ? 0.42 : 0.75);
            else if (absYawRateDeg >= 55.0)
                limit = Math.Min(limit, bypassFollowMode ? 0.60 : 1.10);

            var risk = Math.Clamp(Safe(intent.RiskLevel), 0.0, 1.0);

            if (risk >= 0.95)
                limit = Math.Min(limit, bypassFollowMode ? 0.20 : 0.25);
            else if (risk >= 0.85)
                limit = Math.Min(limit, bypassFollowMode ? 0.28 : 0.45);
            else if (risk >= 0.70)
                limit = Math.Min(limit, bypassFollowMode ? 0.45 : 0.75);
            else if (risk >= 0.55)
                limit = Math.Min(limit, bypassFollowMode ? 0.65 : 1.05);

            return Math.Clamp(
                limit,
                0.0,
                bypassFollowMode ? 0.85 : avoidanceMode ? 1.10 : ceilingMps);
        }

        private static bool ContainsIgnoreCase(
            string value,
            string needle)
        {
            return value.Contains(
                needle,
                StringComparison.OrdinalIgnoreCase);
        }

        private static Vec3 SanitizeVec(Vec3 value)
        {
            return new Vec3(
                Safe(value.X),
                Safe(value.Y),
                Safe(value.Z)
            );
        }
    }
}