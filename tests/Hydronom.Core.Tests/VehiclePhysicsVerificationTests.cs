using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Modules.Control;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.State.Models;
using Hydronom.Core.Vehicles;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// Analytical reference, timestep convergence, and physical-consistency verification tests for:
/// - Common 6-DoF marine/rigid-body integrator (<see cref="VehicleState.IntegrateMarine"/>): zero force, constant force, linear/quadratic drag, adaptive sub-stepping, timestep convergence
/// - Arazi UGV lateral tire cornering grip and terrain wheel-slip (<see cref="GroundTirePhysics"/>)
/// - Demirag VTOL gravity, fuselage aerodynamic drag, hover, climb, cruise, descent, landing, and station-hold (<see cref="AerialFlightPhysics"/>)
/// - Yelkin sailboat GNSS observability gating and pure wind/sail capability preservation (<see cref="MissionObservabilityGate"/>)
/// </summary>
public sealed class VehiclePhysicsVerificationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln repository root.");
    }

    // =========================================================================
    // 1. COMMON INTEGRATOR & DERUN UUV — ANALYTICAL & CONVERGENCE TESTS
    // =========================================================================

    [Fact]
    public void IntegrateMarine_ZeroForceAndConstantForce_MatchExactNewtonianKinematics()
    {
        const double mass = 20.0;
        const double fx = 10.0; // a = F/m = 0.5 m/s^2
        const double dt = 0.05;
        const double totalSec = 2.0;
        int steps = (int)Math.Round(totalSec / dt);

        // Zero force at rest remains exactly at rest
        var still = VehicleState.Zero;
        for (int i = 0; i < steps; i++)
        {
            still = still.IntegrateMarine(
                dt: dt, mass: mass, inertia: new Vec3(1.0, 1.0, 1.0),
                linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 20.0, maxAngularSpeedDeg: 360.0);
        }
        Assert.Equal(0.0, still.Position.X, 12);
        Assert.Equal(0.0, still.LinearVelocity.X, 12);

        // Constant force with zero drag: exact v(t) = (F/m)*t, x(t) ≈ 0.5*(F/m)*t^2 (semi-implicit Euler order O(dt))
        var moving = VehicleState.Zero;
        for (int i = 0; i < steps; i++)
        {
            moving = (moving with { LinearForce = new Vec3(fx, 0.0, 0.0) }).IntegrateMarine(
                dt: dt, mass: mass, inertia: new Vec3(1.0, 1.0, 1.0),
                linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 20.0, maxAngularSpeedDeg: 360.0);
        }
        double expectedV = (fx / mass) * totalSec;
        double expectedX = 0.5 * (fx / mass) * totalSec * totalSec;
        Assert.Equal(expectedV, moving.LinearVelocity.X, 9);
        Assert.True(Math.Abs(moving.Position.X - expectedX) <= 0.05,
            $"Constant force displacement x={moving.Position.X:F4} diverged from exact {expectedX:F4}.");
    }

    [Fact]
    public void DerunAdaptiveSubstepping_LinearDragDecay_MatchesAnalyticalExponentialWithoutOscillation()
    {
        // Stiff rotational yaw dynamics matching Derun UUV (Izz = 0.146 kg*m^2, d_lin = 1.90 N*m*s/rad).
        // At dt = 0.05 s, single-step explicit Euler stiffness (d_lin * dt / Izz = 0.651) would overshoot/oscillate;
        // adaptive sub-stepping keeps the decay strictly monotonic and close to exact exponential decay.
        const double izz = 0.146;
        const double dLin = 1.90;
        const double dt = 0.05;
        const double w0DegPerSec = 90.0;
        const double totalSec = 0.50;
        int steps = (int)Math.Round(totalSec / dt);

        var state = VehicleState.Zero with
        {
            AngularVelocity = new Vec3(0.0, 0.0, w0DegPerSec)
        };

        double prevW = w0DegPerSec;
        for (int k = 1; k <= steps; k++)
        {
            state = state.IntegrateMarine(
                dt: dt,
                mass: 18.0,
                inertia: new Vec3(0.25, 0.25, izz),
                linearDragBody: Vec3.Zero,
                quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: new Vec3(0.0, 0.0, dLin),
                angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 10.0,
                maxAngularSpeedDeg: 360.0);

            double wNow = state.AngularVelocity.Z;
            double t = k * dt;
            double wExact = w0DegPerSec * Math.Exp(-(dLin / izz) * t);

            Assert.True(wNow > 0.0, $"Yaw rate flipped sign / oscillated at t={t:F2}s (w={wNow:F4}).");
            Assert.True(wNow < prevW, $"Yaw rate failed to decay monotonically at t={t:F2}s ({wNow:F4} >= {prevW:F4}).");
            Assert.True(Math.Abs(wNow - wExact) < 2.0, $"At t={t:F2}s numerical w={wNow:F3} diverged from exact {wExact:F3}.");
            prevW = wNow;
        }
    }

    [Fact]
    public void DerunAdaptiveSubstepping_QuadraticDragDecay_MatchesAnalyticalSolution()
    {
        // Exact ODE: m * dv/dt = -d_quad * v^2 => v(t) = v0 / (1 + (d_quad / m) * v0 * t)
        const double mass = 12.0;
        const double dQuad = 18.0;
        const double v0 = 2.0;
        const double dt = 0.05;
        const double totalSec = 1.0;
        int steps = (int)Math.Round(totalSec / dt);

        var state = VehicleState.Zero with
        {
            LinearVelocity = new Vec3(v0, 0.0, 0.0)
        };

        double prevV = v0;
        for (int k = 1; k <= steps; k++)
        {
            state = state.IntegrateMarine(
                dt: dt,
                mass: mass,
                inertia: new Vec3(0.5, 0.5, 0.5),
                linearDragBody: Vec3.Zero,
                quadraticDragBody: new Vec3(dQuad, 0.0, 0.0),
                angularLinearDragBody: Vec3.Zero,
                angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 10.0,
                maxAngularSpeedDeg: 360.0);

            double vNow = state.LinearVelocity.X;
            double t = k * dt;
            double vExact = v0 / (1.0 + (dQuad / mass) * v0 * t);

            Assert.True(vNow > 0.0 && vNow < prevV, $"Velocity must decay monotonically at t={t:F2}s.");
            Assert.True(Math.Abs(vNow - vExact) < 0.03, $"At t={t:F2}s numerical v={vNow:F4} diverged from exact {vExact:F4}.");
            prevV = vNow;
        }
    }

    [Fact]
    public void DerunAdaptiveSubstepping_TimestepConvergence_MonotonicallyConvergesToReference()
    {
        static (double YawDeg, double YawRateDeg) SimulateYaw(double dt)
        {
            const double totalSec = 1.0;
            int steps = (int)Math.Round(totalSec / dt);
            var s = VehicleState.Zero;
            for (int i = 0; i < steps; i++)
            {
                s = s with { AngularTorque = new Vec3(0.0, 0.0, 1.5) };
                s = s.IntegrateMarine(
                    dt: dt,
                    mass: 18.0,
                    inertia: new Vec3(0.25, 0.25, 0.146),
                    linearDragBody: Vec3.Zero,
                    quadraticDragBody: Vec3.Zero,
                    angularLinearDragBody: new Vec3(0.0, 0.0, 1.90),
                    angularQuadraticDragBody: new Vec3(0.0, 0.0, 0.80),
                    maxLinearSpeed: 10.0,
                    maxAngularSpeedDeg: 360.0);
            }
            return (s.Orientation.YawDeg, s.AngularVelocity.Z);
        }

        var reference = SimulateYaw(0.00025);
        double[] dts = { 0.05, 0.025, 0.01, 0.005, 0.0025, 0.001 };
        double prevErr = double.PositiveInfinity;

        foreach (double dt in dts)
        {
            var res = SimulateYaw(dt);
            double err = Math.Abs(res.YawDeg - reference.YawDeg) + Math.Abs(res.YawRateDeg - reference.YawRateDeg);
            // Adaptive sub-stepping may pick identical effective subDt across adjacent coarse/medium dts,
            // so error must be non-increasing across refinements and strictly converge as dt -> 0.001s.
            Assert.True(err <= prevErr + 1e-9, $"Timestep convergence violated at dt={dt}: err={err:F6} > prevErr={prevErr:F6}.");
            prevErr = err;
        }

        Assert.True(prevErr < 0.02, $"Finest dt=0.001s must converge tightly to dt=0.00025s reference (err={prevErr:F6}).");
    }

    [Fact]
    public void DerunAdaptiveSubstepping_ExceedingSubstepStabilityCeiling_FailsExplicitlyWithoutHidingInstability()
    {
        var extreme = VehicleState.Zero with { AngularVelocity = new Vec3(0.0, 0.0, 90.0) };
        var ex = Assert.Throws<InvalidOperationException>(() =>
            extreme.IntegrateMarine(
                dt: 0.5,
                mass: 10.0,
                inertia: new Vec3(0.1, 0.1, 0.01),
                linearDragBody: Vec3.Zero,
                quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: new Vec3(0.0, 0.0, 50.0), // stiffness = 50 * 0.5 / 0.01 = 2500 >> 64
                angularQuadraticDragBody: Vec3.Zero));
        Assert.Contains("INTEGRATE_MARINE_STIFFNESS_EXCEEDS_SUBSTEP_CEILING", ex.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // 2. ARAZİ UGV — LATERAL TIRE CORNERING GRIP & SLIP CONSISTENCY TESTS
    // =========================================================================

    [Fact]
    public void AraziGroundTirePhysics_PassivitySymmetryAndMonotonicSlipAttenuation()
    {
        double[] velocities = { -3.0, -1.0, -0.2, 0.0, 0.2, 1.0, 3.0 };
        double[] slips = { 0.0, 0.20, 0.40, 0.75 };

        foreach (double slip in slips)
        {
            foreach (double vy in velocities)
            {
                var f = GroundTirePhysics.ApplyLateralGripAndSlip(
                    new Vec3(20.0, 0.0, 0.0),
                    new Vec3(1.5, vy, 0.0),
                    slip);

                // Passivity: lateral tire force must ALWAYS oppose lateral velocity (never add kinetic energy)
                Assert.True(f.Y * vy <= 1e-12, $"Lateral tire force injected energy: vy={vy}, Fy={f.Y}, slip={slip}");
                Assert.True(Math.Abs(f.Y) <= GroundTirePhysics.MaxLateralTireForceN + 1e-9);

                // Symmetry: flipping vy flips Fy identically
                var fNeg = GroundTirePhysics.ApplyLateralGripAndSlip(
                    new Vec3(20.0, 0.0, 0.0),
                    new Vec3(1.5, -vy, 0.0),
                    slip);
                Assert.Equal(-f.Y, fNeg.Y, 9);
            }

            // Zero lateral velocity => zero lateral force
            var fZero = GroundTirePhysics.ApplyLateralGripAndSlip(new Vec3(20.0, 0.0, 0.0), new Vec3(2.0, 0.0, 0.0), slip);
            Assert.Equal(0.0, fZero.Y, 9);
        }

        // Monotonic slip degradation for both tractive Fx and lateral grip Fy
        var dry = GroundTirePhysics.ApplyLateralGripAndSlip(new Vec3(25.0, 0.0, 0.0), new Vec3(1.0, 0.8, 0.0), 0.0);
        var gravel = GroundTirePhysics.ApplyLateralGripAndSlip(new Vec3(25.0, 0.0, 0.0), new Vec3(1.0, 0.8, 0.0), 0.40);
        var mud = GroundTirePhysics.ApplyLateralGripAndSlip(new Vec3(25.0, 0.0, 0.0), new Vec3(1.0, 0.8, 0.0), 0.70);

        Assert.True(dry.X > gravel.X && gravel.X > mud.X, "Higher terrain slip must reduce tractive force monotonically.");
        Assert.True(Math.Abs(dry.Y) > Math.Abs(gravel.Y) && Math.Abs(gravel.Y) > Math.Abs(mud.Y),
            "Higher terrain slip must reduce lateral cornering grip monotonically.");
    }

    [Fact]
    public void AraziGroundTirePhysics_ClosedLoopLateralSkid_DecaysMonotonicallyWithoutEnergyGain()
    {
        static double SimulateLateralSkidResidual(double slip)
        {
            var s = VehicleState.Zero with { LinearVelocity = new Vec3(1.0, 2.0, 0.0) };
            double prevAbsVy = Math.Abs(s.LinearVelocity.Y);
            for (int i = 0; i < 40; i++)
            {
                var velBody = s.Orientation.WorldToBody(s.LinearVelocity);
                var fBody = GroundTirePhysics.ApplyLateralGripAndSlip(Vec3.Zero, velBody, slip);
                s = (s with { LinearForce = s.Orientation.BodyToWorld(fBody) }).IntegrateMarine(
                    dt: 0.05, mass: 28.0, inertia: new Vec3(1.0, 1.0, 2.5),
                    linearDragBody: new Vec3(4.0, 4.0, 4.0), quadraticDragBody: Vec3.Zero,
                    angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                    maxLinearSpeed: 8.0, maxAngularSpeedDeg: 180.0);

                double absVy = Math.Abs(s.LinearVelocity.Y);
                Assert.True(s.LinearVelocity.Y >= -1e-9, $"Lateral skid overshot sign at step {i} (vy={s.LinearVelocity.Y}).");
                Assert.True(absVy <= prevAbsVy + 1e-9, $"Lateral skid gained energy at step {i} ({absVy} > {prevAbsVy}).");
                prevAbsVy = absVy;
            }
            return prevAbsVy;
        }

        double dryResidual = SimulateLateralSkidResidual(0.0);
        double slipResidual = SimulateLateralSkidResidual(0.40);

        Assert.True(dryResidual < 0.05, $"Dry tire lateral grip must arrest 2 m/s skid within 2s (residual={dryResidual:F4}).");
        Assert.True(slipResidual > dryResidual, $"40% gravel slip must arrest lateral skid more slowly than dry surface ({slipResidual:F4} <= {dryResidual:F4}).");
    }

    // =========================================================================
    // 3. DEMİRAĞ VTOL — GRAVITY, DRAG, HOVER, CLIMB, CRUISE, DESCENT & LANDING
    // =========================================================================

    [Fact]
    public void DemiragAerialFlightPhysics_FreeFallHoverClimbAndDescent_FollowRealGravityAndDrag()
    {
        const double massKg = 11.9;
        double hoverN = AerialFlightPhysics.ComputeHoverThrustN(massKg);

        // (a) Hover equilibrium: Fz == m*g maintains exact altitude z = 3.0 m with zero velocity
        var hoverState = VehicleState.Zero with { Position = new Vec3(0.0, 0.0, 3.0) };
        for (int i = 0; i < 40; i++)
        {
            var fBody = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
                new Vec3(0.0, 0.0, hoverN), hoverState.Orientation, hoverState.LinearVelocity, massKg);
            hoverState = (hoverState with { LinearForce = hoverState.Orientation.BodyToWorld(fBody) }).IntegrateMarine(
                dt: 0.05, mass: massKg, inertia: new Vec3(0.61, 0.81, 1.28),
                linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 32.0, maxAngularSpeedDeg: 180.0);
        }
        Assert.True(Math.Abs(hoverState.Position.Z - 3.0) < 1e-9, $"Hover drifted from 3.0m: z={hoverState.Position.Z}");
        Assert.True(Math.Abs(hoverState.LinearVelocity.Z) < 1e-9);

        // (b) Free-fall under gravity (Fz == 0): accelerates downward and feels aerodynamic drag
        var fallState = VehicleState.Zero with { Position = new Vec3(0.0, 0.0, 10.0) };
        for (int i = 0; i < 10; i++)
        {
            var fBody = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
                Vec3.Zero, fallState.Orientation, fallState.LinearVelocity, massKg);
            fallState = (fallState with { LinearForce = fallState.Orientation.BodyToWorld(fBody) }).IntegrateMarine(
                dt: 0.05, mass: massKg, inertia: new Vec3(0.61, 0.81, 1.28),
                linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                maxLinearSpeed: 32.0, maxAngularSpeedDeg: 180.0);
        }
        Assert.True(fallState.Position.Z < 9.0 && fallState.LinearVelocity.Z < -4.0,
            $"Zero-thrust VTOL must fall under real gravity (z={fallState.Position.Z:F2}, vz={fallState.LinearVelocity.Z:F2}).");

        // (c) Climb (Fz > m*g) and upward-only descent (0 < Fz < m*g — NO negative thrust!)
        var climbF = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
            new Vec3(0.0, 0.0, hoverN + 25.0), Orientation.Zero, Vec3.Zero, massKg);
        var descendF = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
            new Vec3(0.0, 0.0, hoverN - 25.0), Orientation.Zero, Vec3.Zero, massKg);
        Assert.True(climbF.Z > 20.0, "Fz > m*g must produce positive upward net climb force.");
        Assert.True(descendF.Z < -20.0, "0 < Fz < m*g must produce negative downward net descent force without reverse lift thrust.");
    }

    [Fact]
    public void DemiragAerialFlightControl_TakeoffClimbCruiseDescendHoverAndLanding_ConvergesCleanly()
    {
        const double massKg = 11.9;
        const double maxLiftN = 152.0; // Real 4x38N upward-only VTOL rotor array from hydronom_vtol_demirag_2026
        const double maxPushN = 42.0;

        var ctrl = new PlatformControlModule();
        ctrl.SetCapabilityProfile(new VehicleCapabilityProfile(
            HasAnyThruster: true,
            HasReverseAuthority: false,
            IsUnderactuatedSurfaceVehicle: false,
            CanGenerateLateralForce: false,
            CanGenerateYawMoment: true,
            PositiveSurgeAuthority: maxPushN,
            NegativeSurgeAuthority: 0.0,
            PositiveSwayAuthority: 0.0,
            NegativeSwayAuthority: 0.0,
            PositiveYawAuthority: 1.1,
            NegativeYawAuthority: 1.1,
            ReverseConfidence: 0.0,
            LateralConfidence: 0.0,
            YawConfidence: 0.5,
            Summary: "DemiragVTOL"));
        ctrl.SetDynamicsModel(new ControlDynamicsAdaptation(
            Enabled: true,
            MassKg: massKg,
            NominalMassKg: 8.5,
            InertiaZ: 1.28,
            NominalInertiaZ: 0.88,
            LinearDragX: 1.5,
            QuadraticDragX: 0.0,
            LinearDragZ: 4.0,
            QuadraticDragZ: 0.0,
            AngularLinearDragZ: 0.5,
            AngularQuadraticDragZ: 0.0,
            RudderYawEffectivenessScale: 1.0,
            HoverGravityTrimN: AerialFlightPhysics.ComputeHoverThrustN(massKg)));

        var state = VehicleState.Zero;

        void RunPhase(Vec3 target, double seconds, bool holdMode)
        {
            int ticks = (int)Math.Round(seconds / 0.05);
            for (int i = 0; i < ticks; i++)
            {
                var intent = new ControlIntent(
                    Kind: holdMode ? ControlIntentKind.HoldPosition : ControlIntentKind.Navigate,
                    TargetPosition: target,
                    TargetHeadingDeg: 0.0,
                    DesiredForwardSpeedMps: holdMode ? 0.0 : 1.2,
                    DesiredDepthMeters: target.Z,
                    DesiredAltitudeMeters: target.Z,
                    HoldHeading: true,
                    HoldDepth: true,
                    AllowReverse: false,
                    RiskLevel: 0.0,
                    Reason: holdMode ? "HOVER_HOLD" : "FLIGHT_NAV");

                var cmd = ctrl.Update(intent, state, 0.05).Command;
                // Physical upward-only rotor and forward-only pusher clamps (never altered!)
                double appliedFx = Math.Clamp(cmd.Fx, 0.0, maxPushN);
                double appliedFz = Math.Clamp(cmd.Fz, 0.0, maxLiftN);
                Assert.True(appliedFz >= 0.0 && appliedFz <= maxLiftN);

                var fBody = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(
                    new Vec3(appliedFx, 0.0, appliedFz), state.Orientation, state.LinearVelocity, massKg);
                state = (state with { LinearForce = state.Orientation.BodyToWorld(fBody) }).IntegrateMarine(
                    dt: 0.05, mass: massKg, inertia: new Vec3(0.61, 0.81, 1.28),
                    linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                    angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                    maxLinearSpeed: 32.0, maxAngularSpeedDeg: 180.0);
                if (state.Position.Z < 0.0)
                    state = state with { Position = state.Position with { Z = 0.0 }, LinearVelocity = state.LinearVelocity with { Z = Math.Max(0.0, state.LinearVelocity.Z) } };
            }
        }

        // Phase 0: Ground idle (zero thrust on ground stays at z = 0)
        var idleF = AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(Vec3.Zero, Orientation.Zero, Vec3.Zero, massKg);
        Assert.True(idleF.Z < -100.0);

        // Phase 1: Takeoff + Target Altitude Acquisition (z=2.5m)
        RunPhase(new Vec3(0.0, 0.0, 2.5), seconds: 6.0, holdMode: true);
        Assert.InRange(state.Position.Z, 2.35, 2.65);

        // Phase 2: Forward Cruise + Altitude Climb to (10.0, 0.0, 4.0)
        RunPhase(new Vec3(10.0, 0.0, 4.0), seconds: 10.0, holdMode: false);
        Assert.True(state.Position.X > 6.0, $"Cruise must advance along +X (x={state.Position.X:F2}).");
        Assert.InRange(state.Position.Z, 3.70, 4.20);

        // Phase 3: Controlled Descent to z=1.5m + Hover Station-Hold
        RunPhase(new Vec3(state.Position.X, 0.0, 1.5), seconds: 8.0, holdMode: true);
        Assert.InRange(state.Position.Z, 1.40, 1.60);
        Assert.True(Math.Abs(state.LinearVelocity.Z) < 0.10, $"Hover hold must settle vertical speed (vz={state.LinearVelocity.Z:F3}).");

        // Phase 4: Controlled Landing to z=0.0m (no runaway climb!)
        RunPhase(new Vec3(state.Position.X, 0.0, 0.0), seconds: 6.0, holdMode: true);
        Assert.True(state.Position.Z <= 0.15, $"Landing must descend cleanly to ground (z={state.Position.Z:F3}).");
    }

    // =========================================================================
    // 4. YELKİN SAILBOAT — FIRST GNSS FIX GATE & WIND/SAIL CAPABILITY
    // =========================================================================

    [Fact]
    public void YelkinObservabilityGate_RejectsGlobalWaypointWithoutGnssFix_AndAuthorizesWindSailOnceGnssArrives()
    {
        string profilesRoot = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var yelkinProfile = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_sailboat_yelkin_2026");

        var nowUtc = new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc);
        var req = MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.GlobalWaypoint);

        var imuObs = new FusionObservation("imu-1", "sail_imu", "sim", SensorDataKind.Imu, nowUtc, null);
        var gpsObs = new FusionObservation("gps-1", "sail_gps", "sim", SensorDataKind.Gps, nowUtc, null);

        // Before first GNSS fix: IMU is valid, but HorizontalPosition is Unavailable (invalid/default (0,0) pose!)
        var awaitingGnssEvidence = new FusionTemporalEvidence(
            Domain: FusionInputDomain.ProceduralSimulation,
            EvaluatedUtc: nowUtc,
            CohortStartUtc: nowUtc,
            CohortEndUtc: nowUtc,
            HorizontalPosition: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            VerticalPosition: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            Yaw: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            Roll: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            Pitch: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            HorizontalVelocity: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            VerticalVelocity: new FusionComponentEvidence(FusionComponentMode.Unavailable, null),
            AngularVelocity: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs));

        var awaitingState = new FusedState(
            VehicleId: yelkinProfile.Identity.VehicleId,
            TimestampUtc: nowUtc,
            Pose: VehiclePose.Zero,
            Twist: VehicleTwist.Zero,
            Attitude: VehicleAttitude.Zero,
            Quality: FusionQuality.FromInputs(0.72, 0.0, 1, 0, "imu_only"),
            FrameId: "map",
            InputSampleIds: new[] { "imu-1" },
            TraceId: "yelkin-await-gnss")
        {
            TemporalEvidence = awaitingGnssEvidence
        };

        var blocked = MissionObservabilityGate.Evaluate(req, yelkinProfile, awaitingState, nowUtc);
        Assert.False(blocked.IsAuthorized, "Yelkin must NOT authorize GlobalWaypoint while awaiting its first GNSS fix.");
        Assert.Contains(blocked.FailureReasons, r => r.Contains("AXIS_UNAVAILABLE:HorizontalPosition", StringComparison.Ordinal));

        // Once first valid GNSS fix arrives: GlobalWaypoint MUST authorize using pure wind sail+rudder capability (0 thrusters!)
        var gnssArrivedEvidence = awaitingGnssEvidence with
        {
            HorizontalPosition = new FusionComponentEvidence(FusionComponentMode.Measured, gpsObs),
            HorizontalVelocity = new FusionComponentEvidence(FusionComponentMode.Measured, gpsObs)
        };
        var validState = awaitingState with { TemporalEvidence = gnssArrivedEvidence };

        var authorized = MissionObservabilityGate.Evaluate(req, yelkinProfile, validState, nowUtc);
        Assert.True(authorized.IsAuthorized, $"Yelkin with valid GNSS + wind sail/rudder must authorize GlobalWaypoint (got: {authorized.Summary}).");
        Assert.False(yelkinProfile.Actuation.HasAnyActiveThruster);
        Assert.True(yelkinProfile.Actuation.HasSailAuthority && yelkinProfile.Actuation.HasRudderAuthority);
    }
}
