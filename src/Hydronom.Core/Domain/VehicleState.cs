using System;

namespace Hydronom.Core.Domain
{
    /// <summary>
    /// 6-DoF platform baÄŸÄ±msÄ±z araÃ§ durum modeli.
    ///
    /// Bu model mevcut runtime ve fizik entegrasyonu iÃ§in korunur.
    /// Yeni authoritative operasyonel state modeli ayrÄ±ca Hydronom.Core.State.Models
    /// altÄ±nda tanÄ±mlanÄ±r.
    ///
    /// Frame sÃ¶zleÅŸmesi:
    /// - Position: dÃ¼nya frame
    /// - Orientation: body frame'in dÃ¼nya frame'e gÃ¶re yÃ¶nelimi
    /// - LinearVelocity: dÃ¼nya frame [m/s]
    /// - AngularVelocity: body frame [deg/s]
    /// - LinearForce: dÃ¼nya frame [N]
    /// - AngularTorque: body frame [NÂ·m]
    ///
    /// AÃ§Ä±sal hÄ±z dÄ±ÅŸ arayÃ¼zde deg/s kalÄ±r. Fizik hesabÄ± iÃ§eride rad/s ile yapÄ±lÄ±r.
    /// </summary>
    public readonly record struct VehicleState(
        Vec3 Position,
        Orientation Orientation,
        Vec3 LinearVelocity,
        Vec3 AngularVelocity,
        Vec3 LinearForce,
        Vec3 AngularTorque
    )
    {
        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;

        private const double DefaultMassKg = 1.0;
        private const double MinPositive = 1e-12;

        /// <summary>BaÅŸlangÄ±Ã§ta tÃ¼m bileÅŸenleri sÄ±fÄ±r olan varsayÄ±lan durum.</summary>
        public static VehicleState Zero => new(
            Vec3.Zero,
            Orientation.Zero,
            Vec3.Zero,
            Vec3.Zero,
            Vec3.Zero,
            Vec3.Zero
        );

        /// <summary>Geriye dÃ¶nÃ¼k uyumluluk iÃ§in X konum alias'Ä±.</summary>
        public double X => Position.X;

        /// <summary>Geriye dÃ¶nÃ¼k uyumluluk iÃ§in Y konum alias'Ä±.</summary>
        public double Y => Position.Y;

        /// <summary>Geriye dÃ¶nÃ¼k uyumluluk iÃ§in Z konum alias'Ä±.</summary>
        public double Z => Position.Z;

        /// <summary>Planar modÃ¼ller iÃ§in X-Y dÃ¼zlemi konum yardÄ±mcÄ±sÄ±.</summary>
        public Vec2 Position2D => new(Position.X, Position.Y);

        /// <summary>Geriye dÃ¶nÃ¼k uyumluluk iÃ§in Velocity alias'Ä±.</summary>
        public Vec3 Velocity => LinearVelocity;

        /// <summary>Geriye dÃ¶nÃ¼k uyumluluk iÃ§in AngularRate alias'Ä±.</summary>
        public Vec3 AngularRate => AngularVelocity;

        /// <summary>
        /// Durumun temel sayÄ±sal saÄŸlÄ±ÄŸÄ±nÄ± kontrol eder.
        /// NaN veya Infinity iÃ§eren state fizik Ã§ekirdeÄŸine girmemelidir.
        /// </summary>
        public bool IsFinite =>
            IsFiniteVec(Position) &&
            Orientation.IsFinite &&
            IsFiniteVec(LinearVelocity) &&
            IsFiniteVec(AngularVelocity) &&
            IsFiniteVec(LinearForce) &&
            IsFiniteVec(AngularTorque);

        /// <summary>
        /// Kuvvet ve moment bileÅŸenlerini sÄ±fÄ±rlar.
        /// Konum, yÃ¶nelim ve hÄ±zlar korunur.
        /// </summary>
        public VehicleState ClearForces() =>
            this with
            {
                LinearForce = Vec3.Zero,
                AngularTorque = Vec3.Zero
            };

        /// <summary>
        /// NaN / Infinity gibi sayÄ±sal bozulmalarÄ± temizler.
        /// </summary>
        public VehicleState Sanitized()
        {
            return new VehicleState(
                SanitizeVec(Position),
                Orientation.Sanitized(),
                SanitizeVec(LinearVelocity),
                SanitizeVec(AngularVelocity),
                SanitizeVec(LinearForce),
                SanitizeVec(AngularTorque)
            );
        }

        /// <summary>
        /// DÄ±ÅŸ pose kaynaÄŸÄ±ndan durum gÃ¼ncellemesi iÃ§in yardÄ±mcÄ± metot.
        ///
        /// Bu metot geriye dÃ¶nÃ¼k uyumluluk iÃ§in korunur.
        /// Yeni authoritative pipeline'da dÄ±ÅŸ kaynaklar doÄŸrudan bu metodu Ã§aÄŸÄ±rmak yerine
        /// StateUpdateCandidate Ã¼retip StateAuthorityManager Ã¼zerinden geÃ§melidir.
        /// </summary>
        public VehicleState WithExternalPose(
            double x,
            double y,
            double? z,
            double yawDeg,
            double? rollDeg = null,
            double? pitchDeg = null,
            Vec3? linearVelocity = null,
            Vec3? angularVelocity = null
        )
        {
            var next = this with
            {
                Position = new Vec3(
                    SanitizeScalar(x),
                    SanitizeScalar(y),
                    z.HasValue ? SanitizeScalar(z.Value) : Position.Z
                ),
                Orientation = new Orientation(
                    rollDeg.HasValue ? SanitizeScalar(rollDeg.Value) : Orientation.RollDeg,
                    pitchDeg.HasValue ? SanitizeScalar(pitchDeg.Value) : Orientation.PitchDeg,
                    NormalizeDeg(SanitizeScalar(yawDeg))
                ),
                LinearVelocity = linearVelocity.HasValue ? SanitizeVec(linearVelocity.Value) : LinearVelocity,
                AngularVelocity = angularVelocity.HasValue ? SanitizeVec(angularVelocity.Value) : AngularVelocity
            };

            return next.Sanitized();
        }

        /// <summary>
        /// Eski runtime akÄ±ÅŸÄ±nÄ± bozmayan temel entegrasyon metodu.
        ///
        /// Yeni kullanÄ±mda IntegrateAdvanced / IntegrateWithReport tercih edilmelidir.
        /// </summary>
        public VehicleState Integrate(double dt, double mass, Vec3 inertia)
        {
            var body = new RigidBodyProperties(
                MassKg: mass,
                InertiaBody: inertia,
                MaxLinearSpeed: 100.0,
                MaxAngularSpeedDeg: 720.0
            );

            var loads = new PhysicsLoads(
                ForceWorld: LinearForce,
                TorqueBody: AngularTorque
            );

            var options = PhysicsIntegrationOptions.Default;

            return IntegrateAdvanced(dt, body, loads, options, out _);
        }

        /// <summary>
        /// Rapor Ã¼reten genel amaÃ§lÄ± 6-DoF entegrasyon metodu.
        /// </summary>
        public VehicleState IntegrateWithReport(
            double dt,
            RigidBodyProperties body,
            PhysicsLoads loads,
            out PhysicsStepReport report
        )
        {
            return IntegrateAdvanced(dt, body, loads, PhysicsIntegrationOptions.Default, out report);
        }

        /// <summary>
        /// Platform baÄŸÄ±msÄ±z geliÅŸmiÅŸ 6-DoF entegrasyon metodu.
        /// </summary>
        public VehicleState IntegrateAdvanced(
            double dt,
            RigidBodyProperties body,
            PhysicsLoads loads,
            PhysicsIntegrationOptions options,
            out PhysicsStepReport report
        )
        {
            var safeOptions = options.Sanitized();
            var safeBody = body.Sanitized();
            var safeLoads = loads.Sanitized();

            if (dt <= 0.0 || !double.IsFinite(dt))
            {
                report = PhysicsStepReport.NoStep(this, dt, "INVALID_DT");
                return this;
            }

            // A long step is taken in pieces. Cutting it short would lose simulated time.
            int pieces = Math.Max(1, (int)Math.Ceiling(dt / safeOptions.MaxTimeStep - 1e-9));
            if (pieces > 1)
            {
                var state = this;
                PhysicsStepReport last = default!;
                for (int i = 0; i < pieces; i++) state = state.IntegrateAdvanced(dt / pieces, safeBody, safeLoads, safeOptions, out last);
                report = last with { DtRequested = dt, DtUsed = dt, StateBefore = Sanitized() };
                return state;
            }

            double safeDt = dt;
            var current = Sanitized();

            double invMass = 1.0 / safeBody.MassKg;

            var forceWorld = ClampMagnitude(safeLoads.ForceWorld, safeOptions.MaxForceMagnitude);
            var linearAccWorld = forceWorld * invMass;

            var oldVelWorld = current.LinearVelocity;
            var oldPosWorld = current.Position;

            Vec3 newVelWorld;
            Vec3 newPosWorld;

            if (safeOptions.IntegrationMode == PhysicsIntegrationMode.ExplicitEuler)
            {
                newPosWorld = oldPosWorld + oldVelWorld * safeDt;
                newVelWorld = oldVelWorld + linearAccWorld * safeDt;
            }
            else
            {
                newVelWorld = oldVelWorld + linearAccWorld * safeDt;
                newPosWorld = oldPosWorld + newVelWorld * safeDt;
            }

            newVelWorld = ClampMagnitude(newVelWorld, safeBody.MaxLinearSpeed);

            var inertia = safeBody.InertiaBody;
            var oldOmegaRad = current.AngularVelocity * DegToRad;

            var torqueBody = ClampMagnitude(safeLoads.TorqueBody, safeOptions.MaxTorqueMagnitude);
            var effectiveTorqueBody = torqueBody;

            if (safeOptions.EnableGyroscopicTerm)
            {
                var iOmega = ComponentMultiply(inertia, oldOmegaRad);
                var gyro = Cross(oldOmegaRad, iOmega);
                effectiveTorqueBody = torqueBody - gyro;
            }

            var angularAccRad = ComponentDivide(effectiveTorqueBody, inertia);

            Vec3 integrationOmegaRad;
            Vec3 newOmegaRad;

            if (safeOptions.IntegrationMode == PhysicsIntegrationMode.ExplicitEuler)
            {
                integrationOmegaRad = oldOmegaRad;
                newOmegaRad = oldOmegaRad + angularAccRad * safeDt;
            }
            else
            {
                // Euler's equations in fourth order. A first-order step feeds energy into a body that turns freely.
                Vec3 Acceleration(Vec3 w) => ComponentDivide(safeOptions.EnableGyroscopicTerm ? torqueBody - Cross(w, ComponentMultiply(inertia, w)) : torqueBody, inertia);
                var a2 = Acceleration(oldOmegaRad + angularAccRad * (0.5 * safeDt));
                var a3 = Acceleration(oldOmegaRad + a2 * (0.5 * safeDt));
                var a4 = Acceleration(oldOmegaRad + a3 * safeDt);
                newOmegaRad = oldOmegaRad + (angularAccRad + a2 * 2.0 + a3 * 2.0 + a4) * (safeDt / 6.0);
                integrationOmegaRad = (oldOmegaRad + newOmegaRad) * 0.5;
            }

            double maxAngularSpeedRad = safeBody.MaxAngularSpeedDeg * DegToRad;
            newOmegaRad = ClampComponents(newOmegaRad, -maxAngularSpeedRad, maxAngularSpeedRad);
            integrationOmegaRad = ClampComponents(integrationOmegaRad, -maxAngularSpeedRad, maxAngularSpeedRad);

            var newOrientation = current.Orientation.IntegrateBodyAngularVelocityRad(integrationOmegaRad, safeDt);

            var next = current with
            {
                Position = newPosWorld,
                Orientation = newOrientation,
                LinearVelocity = newVelWorld,
                AngularVelocity = newOmegaRad * RadToDeg,
                LinearForce = current.LinearForce,
                AngularTorque = current.AngularTorque
            };

            next = next.Sanitized();

            report = new PhysicsStepReport(
                WasIntegrated: true,
                Reason: "OK",
                DtRequested: dt,
                DtUsed: safeDt,
                StateBefore: current,
                StateAfter: next,
                ForceWorld: forceWorld,
                TorqueBody: torqueBody,
                EffectiveTorqueBody: effectiveTorqueBody,
                LinearAccelerationWorld: linearAccWorld,
                AngularAccelerationBodyRad: angularAccRad,
                LinearSpeed: Magnitude(newVelWorld),
                AngularSpeedDeg: Magnitude(newOmegaRad) * RadToDeg,
                LinearSpeedLimited: Magnitude(newVelWorld) >= safeBody.MaxLinearSpeed - 1e-9,
                AngularSpeedLimited: Magnitude(newOmegaRad) >= maxAngularSpeedRad - 1e-9,
                UsedGyroscopicTerm: safeOptions.EnableGyroscopicTerm,
                IntegrationMode: safeOptions.IntegrationMode
            );

            return next;
        }

        /// <summary>
        /// Immutable single-source-of-truth diagnostics emitted by <see cref="IntegrateMarine"/> describing
        /// the exact sub-stepped forces, torques, and mechanical work/dissipation applied during integration.
        /// </summary>
        public readonly record struct MarineIntegrationDiagnostics(
            string IntegratorMethod,
            double DeltaTimeSec,
            int SubStepCount,
            Vec3 InitialInstantaneousForceWorldN,
            Vec3 InitialInstantaneousTorqueBodyNm,
            Vec3 StepWeightedExternalForceWorldN,
            Vec3 StepWeightedDragForceWorldN,
            Vec3 StepWeightedNetForceWorldN,
            Vec3 StepWeightedExternalTorqueBodyNm,
            Vec3 StepWeightedAngularDampingTorqueBodyNm,
            Vec3 StepWeightedNetTorqueBodyNm,
            double DragDissipationEnergyJ,
            double ExternalMechanicalWorkJ);

        /// <summary>
        /// Deniz / sualtı akışkan ortamları için geriye dönük uyumluluk metodu.
        /// </summary>
        public VehicleState IntegrateMarine(
            double dt,
            double mass,
            Vec3 inertia,
            Vec3 linearDragBody,
            Vec3 quadraticDragBody,
            Vec3 angularLinearDragBody,
            Vec3 angularQuadraticDragBody,
            double maxLinearSpeed = 50.0,
            double maxAngularSpeedDeg = 720.0
        ) => IntegrateMarine(
            dt, mass, inertia, linearDragBody, quadraticDragBody,
            angularLinearDragBody, angularQuadraticDragBody,
            out _, maxLinearSpeed, maxAngularSpeedDeg);

        /// <summary>
        /// Adaptive RK2 midpoint integrator returning exact single-source-of-truth step diagnostics
        /// (initial instantaneous derivative vs sub-step time-averaged force, torque, drag loss, and work).
        /// </summary>
        public VehicleState IntegrateMarine(
            double dt,
            double mass,
            Vec3 inertia,
            Vec3 linearDragBody,
            Vec3 quadraticDragBody,
            Vec3 angularLinearDragBody,
            Vec3 angularQuadraticDragBody,
            out MarineIntegrationDiagnostics diagnostics,
            double maxLinearSpeed = 50.0,
            double maxAngularSpeedDeg = 720.0
        )
        {
            if (dt <= 0.0 || !double.IsFinite(dt))
            {
                diagnostics = new MarineIntegrationDiagnostics(
                    "AdaptiveRK2Midpoint", 0.0, 0, Vec3.Zero, Vec3.Zero,
                    Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, 0.0, 0.0);
                return this;
            }

            var current = Sanitized();
            double safeMass = SafePositive(mass, DefaultMassKg);
            double safeIx = SafePositive(inertia.X, 1.0);
            double safeIy = SafePositive(inertia.Y, 1.0);
            double safeIz = SafePositive(inertia.Z, 1.0);

            // Adaptive 2nd-order midpoint (RK2) sub-stepping prevents explicit-Euler drag truncation & sign-flip
            // instability on stiff / low-inertia vehicles (e.g. compact UUVs with Izz=0.146 at dt=0.05s).
            // If physical stiffness exceeds the maximum sub-step stability ceiling, fail explicitly rather than hiding blowup.
            const double targetSubStepStiffness = 0.10;
            const int maxAdaptiveSubSteps = 64;

            var initVelBody = current.Orientation.WorldToBody(current.LinearVelocity);
            var initOmegaRad = current.AngularVelocity * DegToRad;
            double maxLinStiff = Math.Max(
                (SafeAbs(linearDragBody.X) + 2.0 * SafeAbs(quadraticDragBody.X) * Math.Abs(initVelBody.X)) * dt / safeMass,
                Math.Max(
                    (SafeAbs(linearDragBody.Y) + 2.0 * SafeAbs(quadraticDragBody.Y) * Math.Abs(initVelBody.Y)) * dt / safeMass,
                    (SafeAbs(linearDragBody.Z) + 2.0 * SafeAbs(quadraticDragBody.Z) * Math.Abs(initVelBody.Z)) * dt / safeMass));
            double maxAngStiff = Math.Max(
                (SafeAbs(angularLinearDragBody.X) + 2.0 * SafeAbs(angularQuadraticDragBody.X) * Math.Abs(initOmegaRad.X)) * dt / safeIx,
                Math.Max(
                    (SafeAbs(angularLinearDragBody.Y) + 2.0 * SafeAbs(angularQuadraticDragBody.Y) * Math.Abs(initOmegaRad.Y)) * dt / safeIy,
                    (SafeAbs(angularLinearDragBody.Z) + 2.0 * SafeAbs(angularQuadraticDragBody.Z) * Math.Abs(initOmegaRad.Z)) * dt / safeIz));
            double maxStiff = Math.Max(maxLinStiff, maxAngStiff);
            if (maxStiff / maxAdaptiveSubSteps >= 1.0)
            {
                throw new InvalidOperationException(
                    $"INTEGRATE_MARINE_STIFFNESS_EXCEEDS_SUBSTEP_CEILING: stiffness={maxStiff:F3} exceeds maxSubSteps={maxAdaptiveSubSteps} stability bound at dt={dt:F4}s.");
            }
            int subSteps = maxStiff > targetSubStepStiffness
                ? Math.Clamp((int)Math.Ceiling(maxStiff / targetSubStepStiffness), 2, maxAdaptiveSubSteps)
                : 1;
            double subDt = dt / subSteps;

            var body = new RigidBodyProperties(
                MassKg: mass,
                InertiaBody: inertia,
                MaxLinearSpeed: maxLinearSpeed,
                MaxAngularSpeedDeg: maxAngularSpeedDeg
            );

            var options = PhysicsIntegrationOptions.Default with
            {
                EnableGyroscopicTerm = true
            };

            var stateStep = current;
            Vec3 initialInstForceWorld = Vec3.Zero;
            Vec3 initialInstTorqueBody = Vec3.Zero;
            Vec3 sumExtForceWorld = Vec3.Zero;
            Vec3 sumDragForceWorld = Vec3.Zero;
            Vec3 sumNetForceWorld = Vec3.Zero;
            Vec3 sumExtTorqueBody = Vec3.Zero;
            Vec3 sumDampTorqueBody = Vec3.Zero;
            Vec3 sumNetTorqueBody = Vec3.Zero;
            double dragEnergyJ = 0.0;
            double extWorkJ = 0.0;

            for (int s = 0; s < subSteps; s++)
            {
                var externalForceBody = stateStep.Orientation.WorldToBody(stateStep.LinearForce);
                var bodyVelocity = stateStep.Orientation.WorldToBody(stateStep.LinearVelocity);
                var dragForceBody0 = ComputeLinearQuadraticResistance(bodyVelocity, linearDragBody, quadraticDragBody);
                var accBody0 = (externalForceBody + dragForceBody0) * (1.0 / safeMass);

                // Midpoint (RK2) velocity prediction for drag evaluation -> 2nd-order accuracy O(dt^2)
                var midVelocity = bodyVelocity + accBody0 * (0.5 * subDt);
                var dragForceBodyMid = ComputeLinearQuadraticResistance(midVelocity, linearDragBody, quadraticDragBody);
                var dragForceWorldMid = stateStep.Orientation.BodyToWorld(dragForceBodyMid);
                var netForceWorld = stateStep.Orientation.BodyToWorld(externalForceBody + dragForceBodyMid);

                var omegaRad = stateStep.AngularVelocity * DegToRad;
                var dragTorqueBody0 = ComputeLinearQuadraticResistance(omegaRad, angularLinearDragBody, angularQuadraticDragBody);
                var alphaBody0 = ComponentDivide(stateStep.AngularTorque + dragTorqueBody0, new Vec3(safeIx, safeIy, safeIz));

                var midOmegaRad = omegaRad + alphaBody0 * (0.5 * subDt);
                var dragTorqueBodyMid = ComputeLinearQuadraticResistance(midOmegaRad, angularLinearDragBody, angularQuadraticDragBody);
                var netTorqueBody = stateStep.AngularTorque + dragTorqueBodyMid;

                if (s == 0)
                {
                    initialInstForceWorld = stateStep.Orientation.BodyToWorld(externalForceBody + dragForceBody0);
                    initialInstTorqueBody = stateStep.AngularTorque + dragTorqueBody0;
                }

                sumExtForceWorld += stateStep.LinearForce;
                sumDragForceWorld += dragForceWorldMid;
                sumNetForceWorld += netForceWorld;
                sumExtTorqueBody += stateStep.AngularTorque;
                sumDampTorqueBody += dragTorqueBodyMid;
                sumNetTorqueBody += netTorqueBody;

                double subDragPowerW =
                    Math.Max(0.0, -Vec3.Dot(dragForceBodyMid, midVelocity)) +
                    Math.Max(0.0, -Vec3.Dot(dragTorqueBodyMid, midOmegaRad));
                dragEnergyJ += subDragPowerW * subDt;
                extWorkJ += (Vec3.Dot(externalForceBody, midVelocity) + Vec3.Dot(stateStep.AngularTorque, midOmegaRad)) * subDt;

                var loads = new PhysicsLoads(
                    ForceWorld: netForceWorld,
                    TorqueBody: netTorqueBody
                );

                stateStep = stateStep.IntegrateAdvanced(subDt, body, loads, options, out _);
            }

            double invSub = 1.0 / subSteps;
            diagnostics = new MarineIntegrationDiagnostics(
                IntegratorMethod: "AdaptiveRK2Midpoint",
                DeltaTimeSec: dt,
                SubStepCount: subSteps,
                InitialInstantaneousForceWorldN: initialInstForceWorld,
                InitialInstantaneousTorqueBodyNm: initialInstTorqueBody,
                StepWeightedExternalForceWorldN: sumExtForceWorld * invSub,
                StepWeightedDragForceWorldN: sumDragForceWorld * invSub,
                StepWeightedNetForceWorldN: sumNetForceWorld * invSub,
                StepWeightedExternalTorqueBodyNm: sumExtTorqueBody * invSub,
                StepWeightedAngularDampingTorqueBodyNm: sumDampTorqueBody * invSub,
                StepWeightedNetTorqueBodyNm: sumNetTorqueBody * invSub,
                DragDissipationEnergyJ: dragEnergyJ,
                ExternalMechanicalWorkJ: extWorkJ);

            return stateStep;
        }

        private static Vec3 ComputeLinearQuadraticResistance(Vec3 velocity, Vec3 linear, Vec3 quadratic)
        {
            return new Vec3(
                -(SafeAbs(linear.X) * velocity.X + SafeAbs(quadratic.X) * velocity.X * Math.Abs(velocity.X)),
                -(SafeAbs(linear.Y) * velocity.Y + SafeAbs(quadratic.Y) * velocity.Y * Math.Abs(velocity.Y)),
                -(SafeAbs(linear.Z) * velocity.Z + SafeAbs(quadratic.Z) * velocity.Z * Math.Abs(velocity.Z))
            );
        }

        private static Vec3 Cross(Vec3 a, Vec3 b)
        {
            return new Vec3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X
            );
        }

        private static Vec3 ComponentMultiply(Vec3 a, Vec3 b)
        {
            return new Vec3(
                a.X * b.X,
                a.Y * b.Y,
                a.Z * b.Z
            );
        }

        private static Vec3 ComponentDivide(Vec3 numerator, Vec3 denominator)
        {
            return new Vec3(
                numerator.X / SafePositive(denominator.X, 1.0),
                numerator.Y / SafePositive(denominator.Y, 1.0),
                numerator.Z / SafePositive(denominator.Z, 1.0)
            );
        }

        private static Vec3 ClampMagnitude(Vec3 v, double maxMagnitude)
        {
            if (maxMagnitude <= 0.0 || !double.IsFinite(maxMagnitude))
                return v;

            double magSq = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            double maxSq = maxMagnitude * maxMagnitude;

            if (!double.IsFinite(magSq) || magSq <= maxSq)
                return v;

            double mag = Math.Sqrt(magSq);
            if (mag < MinPositive)
                return v;

            double scale = maxMagnitude / mag;
            return new Vec3(v.X * scale, v.Y * scale, v.Z * scale);
        }

        private static Vec3 ClampComponents(Vec3 v, double min, double max)
        {
            return new Vec3(
                Clamp(v.X, min, max),
                Clamp(v.Y, min, max),
                Clamp(v.Z, min, max)
            );
        }

        private static double Magnitude(Vec3 v)
        {
            double s = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            return s <= 0.0 || !double.IsFinite(s) ? 0.0 : Math.Sqrt(s);
        }

        private static Vec3 SanitizeVec(Vec3 v)
        {
            return new Vec3(
                SanitizeScalar(v.X),
                SanitizeScalar(v.Y),
                SanitizeScalar(v.Z)
            );
        }

        private static bool IsFiniteVec(Vec3 v) =>
            double.IsFinite(v.X) &&
            double.IsFinite(v.Y) &&
            double.IsFinite(v.Z);

        private static double SanitizeScalar(double value, double fallback = 0.0)
        {
            return double.IsFinite(value) ? value : fallback;
        }

        private static double SafePositive(double value, double fallback)
        {
            if (!double.IsFinite(value))
                return fallback;

            return Math.Abs(value) < MinPositive ? fallback : value;
        }

        private static double SafeAbs(double value)
        {
            return double.IsFinite(value) ? Math.Abs(value) : 0.0;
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

        private static double Clamp(double value, double min, double max)
        {
            if (!double.IsFinite(value))
                return 0.0;

            if (value < min)
                return min;

            if (value > max)
                return max;

            return value;
        }
    }
}
