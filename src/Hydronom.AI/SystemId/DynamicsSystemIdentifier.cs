using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.AI.SystemId;

/// <summary>
/// Per-tick sensor observation + applied virtual actuator wrench / sail-rudder command collected strictly
/// from allowed Runtime sensor fusion outputs and HydroLink/HydRust acknowledgments (ZERO simulator truth parameters!).
/// </summary>
public sealed record SystemIdObservationSample(
    double SimTimeSec,
    double DtSeconds,
    double EstX,
    double EstY,
    double EstZ,
    double EstVxWorld,
    double EstVyWorld,
    double EstVzWorld,
    double EstYawDeg,
    double EstYawRateDegPerSec,
    double AppliedForceBodyX,
    double AppliedForceBodyY,
    double AppliedForceBodyZ,
    double AppliedTorqueBodyZ,
    double StepEnergyWh,
    double SailRudderDeflectionDeg = 0.0,
    double WindNorthMps = 0.0,
    double AppliedTorqueBodyX = 0.0,
    double AppliedTorqueBodyY = 0.0,
    double EstRollDeg = 0.0,
    double EstPitchDeg = 0.0);

/// <summary>
/// Physical dynamics parameter set (initial nominal or learned from observations) with real
/// Fisher/Bayesian posterior standard deviations across surge (X), heave (Z), yaw (Z), and wind-sail regimes.
/// </summary>
public sealed record DynamicsModelParameters(
    string ModelLabel,
    double MassKg,
    Vec3 Inertia,
    Vec3 LinearDragBody,
    Vec3 QuadraticDragBody,
    Vec3 AngularLinearDragBody,
    Vec3 AngularQuadraticDragBody,
    double MaxLinearSpeedMps,
    double MaxAngularSpeedDegPerSec,
    double SurgeInverseMassStd,
    double SurgeDragOverMassStd,
    double HeaveDragOverMassStd,
    double YawInverseInertiaStd,
    double YawDragOverInertiaStd,
    double SailDriveEfficiencyScale,
    double RudderYawEffectivenessScale,
    double SailEfficiencyStd,
    double RudderEffectivenessStd,
    double PosteriorUncertaintyIndex,
    int SurgeExcitationSamples,
    int HeaveExcitationSamples,
    int YawExcitationSamples,
    int SailExcitationSamples,
    double IdentificationResidualRms,
    double SailAreaM2 = 1.65,
    double KeelAreaM2 = 0.24,
    double NoGoHalfAngleDeg = 40.0,
    bool FallbackToNominalTriggered = false,
    string? FallbackReason = null)
{
    /// <summary>Buoyancy less weight of a submerged vehicle by its profile. 0 for all others and when its volume is unknown.</summary>
    public double NetBuoyancyN { get; init; }
    /// <summary>Moment that drags the tyres of a wheeled vehicle sideways. Learned from its turns. 0 = no wheels.</summary>
    public double TyreScrubNm { get; init; }
    public double WheelHalfBaseM { get; init; }
    public double WheelHalfTrackM { get; init; }

    public static DynamicsModelParameters FromNominalProfile(VehicleProfile profile, string label = "Nominal")
    {
        ArgumentNullException.ThrowIfNull(profile);
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        var hydro = twin.Hydrodynamics;
        var sim = twin.Simulation;
        bool useHydroDrag = hydro.Enabled && sim.EnableHydrodynamicDrag;

        double massKg = twin.MassKg;
        var inertia = twin.InertiaKgM2;
        var linDrag = useHydroDrag ? hydro.LinearDrag : Vec3.Zero;
        var quadDrag = useHydroDrag ? hydro.QuadraticDrag : Vec3.Zero;
        var angLinDrag = useHydroDrag ? hydro.AngularLinearDrag : Vec3.Zero;
        var angQuadDrag = useHydroDrag ? hydro.AngularQuadraticDrag : Vec3.Zero;
        double maxLin = sim.MaxSimulationSpeedMps;
        double maxAng = sim.MaxSimulationAngularSpeedDegps;

        double invM = 1.0 / massKg;
        double invIz = 1.0 / inertia.Z;
        double priorSurgeInvMStd = 0.50 * invM;
        double priorSurgeDragStd = Math.Max(0.05, 0.50 * (linDrag.X / massKg));
        double priorHeaveDragStd = Math.Max(0.05, 0.50 * (linDrag.Z / massKg));
        double priorYawInvIStd = 0.50 * invIz;
        double priorYawDragStd = Math.Max(0.05, 0.50 * (angLinDrag.Z / inertia.Z));

        double ParseTag(string key, double fallback) =>
            profile.Physical.Tags.TryGetValue(key, out var raw) &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
            double.IsFinite(v) && v > 0.0
                ? v : fallback;

        // The mass is found from how the vehicle speeds up. That says nothing about its weight in water, which stays that of the data sheet.
        var body = VehiclePlantProfile.Model(profile, massKg, inertia, linDrag, quadDrag, angLinDrag, angQuadDrag, addedVolumeM3: VehiclePlantProfile.CarriedWaterM3(profile, massKg));
        var gear = body.Medium == PlantMedium.Ground ? body.Gear : null;
        return new DynamicsModelParameters(
            ModelLabel: label,
            MassKg: massKg,
            Inertia: inertia,
            LinearDragBody: linDrag,
            QuadraticDragBody: quadDrag,
            AngularLinearDragBody: angLinDrag,
            AngularQuadraticDragBody: angQuadDrag,
            MaxLinearSpeedMps: maxLin,
            MaxAngularSpeedDegPerSec: maxAng,
            SurgeInverseMassStd: priorSurgeInvMStd,
            SurgeDragOverMassStd: priorSurgeDragStd,
            HeaveDragOverMassStd: priorHeaveDragStd,
            YawInverseInertiaStd: priorYawInvIStd,
            YawDragOverInertiaStd: priorYawDragStd,
            SailDriveEfficiencyScale: 1.0,
            RudderYawEffectivenessScale: 1.0,
            SailEfficiencyStd: 0.50,
            RudderEffectivenessStd: 0.50,
            PosteriorUncertaintyIndex: 1.0,
            SurgeExcitationSamples: 0,
            HeaveExcitationSamples: 0,
            YawExcitationSamples: 0,
            SailExcitationSamples: 0,
            IdentificationResidualRms: double.NaN,
            SailAreaM2: ParseTag("sailAreaM2", 1.65),
            KeelAreaM2: ParseTag("keelAreaM2", 0.24),
            NoGoHalfAngleDeg: ParseTag("noGoHalfAngleDeg", 40.0))
        {
            NetBuoyancyN = body is { Medium: PlantMedium.Underwater, Hull: { } hull } ? (hull.FluidDensityKgM3 * hull.DisplacedVolumeM3 - massKg) * body.GravityMps2 : 0.0,
            TyreScrubNm = gear is null ? 0.0 : SkidSteer.ScrubMomentNm(SkidSteer.PlannedGrip * massKg * body.GravityMps2, gear.HalfBaseM, gear.HalfTrackM),
            WheelHalfBaseM = gear?.HalfBaseM ?? 0.0, WheelHalfTrackM = gear?.HalfTrackM ?? 0.0
        };
    }
}

public sealed record HeldOutTrajectoryMetrics(
    string ModelLabel,
    int SampleCount,
    double PositionRmseM,
    double VelocityRmseMps,
    double WrappedHeadingRmseDeg,
    double PredictionAccuracyScore,
    double MissionEnergyWh);

/// <summary>
/// Real Bayesian Ridge / Gauss-Markov System Identification from sensor observations ONLY.
/// Identifies:
/// - Surge (X): mass, linear drag X, quadratic drag X (3x3 Bayesian MAP)
/// - Heave (Z): vertical damping Z, quadratic drag Z for 3D vertical-capable vehicles (Derun UUV, Demirağ VTOL)
/// - Yaw (Z): yaw inertia Izz, angular linear/quadratic drag Z (3x3 Bayesian MAP)
/// - Wind-Sailboat (Yelkin): sail drive efficiency scale, hull surge drag, and rudder yaw effectiveness
///   strictly from fused velocity/heading + ambient wind + commanded rudder deflection (zero motor force!).
/// </summary>
public sealed class DynamicsSystemIdentifier
{
    private const double DegToRad = Math.PI / 180.0;
    private const double AirDensity = 1.225;
    private const double WaterDensity = 1025.0;
    private const double RudderAreaM2 = 0.065;
    private const double RudderLeverArmM = 1.12;
    private const double NominalSailTrimDeg = 40.0;

    public DynamicsModelParameters IdentifyFromObservations(
        DynamicsModelParameters prior,
        IReadOnlyList<SystemIdObservationSample> observations,
        string outputLabel,
        bool allowSurgeIdentification = true,
        bool allowHeaveIdentification = false,
        bool isWindSailboat = false,
        bool hasHorizontalVelocityObservability = true,
        bool isPlanarMedium = false,
        bool enableAerialGravity = false)
    {
        ArgumentNullException.ThrowIfNull(prior);
        ArgumentNullException.ThrowIfNull(observations);

        if (isWindSailboat)
            return IdentifyWindSailboatFromObservations(prior, observations, outputLabel);

        // Surge (Fx -> vx) is ONLY physically identifiable when horizontal velocity is observable (GPS/DVL)!
        bool effectiveSurgeAllowed = allowSurgeIdentification && hasHorizontalVelocityObservability;

        bool wheels = prior.TyreScrubNm > 0.0;
        var surgeRows = new List<(double P0, double P1, double P2, double Y)>();
        var heaveRows = new List<(double P0, double P1, double P2, double Y)>();
        var yawRows = new List<(double P0, double P1, double P2, double Y)>();

        for (int i = 1; i < observations.Count; i++)
        {
            var prev = observations[i - 1];
            var curr = observations[i];
            double dt = curr.SimTimeSec - prev.SimTimeSec;
            if (!double.IsFinite(dt) || dt <= 1e-4 || dt > 0.5) continue;
            if (double.IsNaN(prev.EstX) || double.IsNaN(curr.EstX) ||
                double.IsNaN(prev.EstVxWorld) || double.IsNaN(curr.EstVxWorld) ||
                double.IsNaN(prev.EstYawDeg) || double.IsNaN(curr.EstYawDeg))
                continue;

            var orientPrev = new Orientation(prev.EstRollDeg, prev.EstPitchDeg, prev.EstYawDeg);
            var orientCurr = new Orientation(curr.EstRollDeg, curr.EstPitchDeg, curr.EstYawDeg);
            var velPrevBody = orientPrev.WorldToBody(new Vec3(prev.EstVxWorld, prev.EstVyWorld, double.IsFinite(prev.EstVzWorld) ? prev.EstVzWorld : 0.0));
            var velCurrBody = orientCurr.WorldToBody(new Vec3(curr.EstVxWorld, curr.EstVyWorld, double.IsFinite(curr.EstVzWorld) ? curr.EstVzWorld : 0.0));
            double vxPrevBody = velPrevBody.X;
            double vxCurrBody = velCurrBody.X;

            double prevSpeed = Math.Sqrt(prev.EstVxWorld * prev.EstVxWorld + prev.EstVyWorld * prev.EstVyWorld + prev.EstVzWorld * prev.EstVzWorld);
            double currSpeed = Math.Sqrt(curr.EstVxWorld * curr.EstVxWorld + curr.EstVyWorld * curr.EstVyWorld + curr.EstVzWorld * curr.EstVzWorld);
            bool linSaturated = prevSpeed >= 0.95 * prior.MaxLinearSpeedMps || currSpeed >= 0.95 * prior.MaxLinearSpeedMps;

            if (effectiveSurgeAllowed && !linSaturated && double.IsFinite(vxPrevBody) && double.IsFinite(vxCurrBody) &&
                i + 8 < observations.Count)
            {
                // Integral Equation of Motion over a K=8 tick (0.40s) window eliminates zero-order-hold (ZOH)
                // velocity aliasing when GNSS updates slower than the Runtime tick rate (e.g. 5 Hz or 10 Hz vs 20 Hz)!
                const int Ks = 8;
                int iEnd = i + Ks;
                double tSpan = observations[iEnd].SimTimeSec - observations[i].SimTimeSec;
                if (double.IsFinite(tSpan) && tSpan >= 0.20 && tSpan <= 0.65)
                {
                    var oStart = new Orientation(observations[i].EstRollDeg, observations[i].EstPitchDeg, observations[i].EstYawDeg);
                    var oEnd = new Orientation(observations[iEnd].EstRollDeg, observations[iEnd].EstPitchDeg, observations[iEnd].EstYawDeg);
                    double vxS = oStart.WorldToBody(new Vec3(observations[i].EstVxWorld, observations[i].EstVyWorld,
                        double.IsFinite(observations[i].EstVzWorld) ? observations[i].EstVzWorld : 0.0)).X;
                    double vxE = oEnd.WorldToBody(new Vec3(observations[iEnd].EstVxWorld, observations[iEnd].EstVyWorld,
                        double.IsFinite(observations[iEnd].EstVzWorld) ? observations[iEnd].EstVzWorld : 0.0)).X;
                    double dvx = vxE - vxS;
                    double intFx = 0.0, intVx = 0.0, intVxQuad = 0.0;
                    bool winOk = true;
                    for (int j = i + 1; j <= iEnd; j++)
                    {
                        double stepDt = observations[j].SimTimeSec - observations[j - 1].SimTimeSec;
                        if (!double.IsFinite(stepDt) || stepDt <= 1e-4 || stepDt > 0.25) { winOk = false; break; }
                        var oJ = new Orientation(observations[j - 1].EstRollDeg, observations[j - 1].EstPitchDeg, observations[j - 1].EstYawDeg);
                        var vWorldJ = new Vec3(observations[j - 1].EstVxWorld, observations[j - 1].EstVyWorld,
                            double.IsFinite(observations[j - 1].EstVzWorld) ? observations[j - 1].EstVzWorld : 0.0);
                        if (vWorldJ.Length >= 0.88 * prior.MaxLinearSpeedMps) { winOk = false; break; }
                        double vxJ = oJ.WorldToBody(vWorldJ).X;
                        double fxJ = observations[j].AppliedForceBodyX;
                        if (!double.IsFinite(vxJ) || !double.IsFinite(fxJ)) { winOk = false; break; }
                        intFx += fxJ * stepDt;
                        intVx += vxJ * stepDt;
                        intVxQuad += Math.Abs(vxJ) * vxJ * stepDt;
                    }
                    if (winOk && double.IsFinite(dvx) && (Math.Abs(intFx) > 0.25 || Math.Abs(intVx) > 0.05))
                    {
                        surgeRows.Add((intFx, -intVx, -intVxQuad, dvx));
                    }
                }
            }

            if (allowHeaveIdentification && !linSaturated &&
                double.IsFinite(prev.EstZ) && double.IsFinite(curr.EstZ) &&
                i >= 2 && i + 8 < observations.Count)
            {
                // Integral Equation of Motion over a K=6 tick (0.30s) window avoids 2nd-derivative depth-sensor noise amplification:
                // vz(t+T) - vz(t) = (1/m)*int(Fz dt) - (d1/m)*int(vz dt) - (d2/m)*int(|vz|*vz dt)
                const int K = 6;
                int iEnd = i + K;
                double tSpan = observations[iEnd].SimTimeSec - observations[i].SimTimeSec;
                double dtStartSpan = observations[i + 2].SimTimeSec - observations[i - 2].SimTimeSec;
                double dtEndSpan = observations[iEnd + 2].SimTimeSec - observations[iEnd - 2].SimTimeSec;
                if (double.IsFinite(tSpan) && tSpan >= 0.15 && tSpan <= 0.60 &&
                    double.IsFinite(dtStartSpan) && dtStartSpan >= 0.05 && dtStartSpan <= 0.50 &&
                    double.IsFinite(dtEndSpan) && dtEndSpan >= 0.05 && dtEndSpan <= 0.50)
                {
                    double vzStart = (observations[i + 2].EstZ - observations[i - 2].EstZ) / dtStartSpan;
                    double vzEnd = (observations[iEnd + 2].EstZ - observations[iEnd - 2].EstZ) / dtEndSpan;
                    // Exact integral heave equation under aerial gravity: (vz(t+T) - vz(t)) + g*T = (1/m)*int(Fz dt) - (d1/m)*int(vz dt) - (d2/m)*int(|vz|*vz dt)
                    double dvz = (vzEnd - vzStart) + (enableAerialGravity ? AerialFlightPhysics.StandardGravityMps2 * tSpan : 0.0);
                    double intFz = 0.0, intVz = 0.0, intVzQuad = 0.0;
                    bool windowOk = Math.Abs(vzStart) < 0.88 * prior.MaxLinearSpeedMps &&
                                    Math.Abs(vzEnd) < 0.88 * prior.MaxLinearSpeedMps;
                    for (int j = i + 1; j <= iEnd && windowOk; j++)
                    {
                        double stepDt = observations[j].SimTimeSec - observations[j - 1].SimTimeSec;
                        double midSpan = observations[j + 1].SimTimeSec - observations[j - 1].SimTimeSec;
                        if (!double.IsFinite(stepDt) || stepDt <= 1e-4 || stepDt > 0.25 ||
                            !double.IsFinite(midSpan) || midSpan <= 1e-4 || midSpan > 0.30)
                        {
                            windowOk = false;
                            break;
                        }
                        double vzMid = (observations[j + 1].EstZ - observations[j - 1].EstZ) / midSpan;
                        if (Math.Abs(vzMid) >= 0.88 * prior.MaxLinearSpeedMps) { windowOk = false; break; }
                        var oJ = new Orientation(observations[j - 1].EstRollDeg, observations[j - 1].EstPitchDeg, observations[j - 1].EstYawDeg);
                        double fzWorldJ = oJ.BodyToWorld(new Vec3(
                            observations[j].AppliedForceBodyX,
                            observations[j].AppliedForceBodyY,
                            observations[j].AppliedForceBodyZ)).Z;
                        if (!double.IsFinite(vzMid) || !double.IsFinite(fzWorldJ)) { windowOk = false; break; }
                        intFz += (fzWorldJ + prior.NetBuoyancyN) * stepDt;
                        intVz += vzMid * stepDt;
                        intVzQuad += Math.Abs(vzMid) * vzMid * stepDt;
                    }
                    if (windowOk && double.IsFinite(dvz) && Math.Abs(intFz) > 0.30)
                    {
                        heaveRows.Add((intFz, -intVz, -intVzQuad, dvz));
                    }
                }
            }

            double wzPrevDeg = double.IsFinite(prev.EstYawRateDegPerSec) ? prev.EstYawRateDegPerSec : 0.0;
            double wzCurrDeg = double.IsFinite(curr.EstYawRateDegPerSec)
                ? curr.EstYawRateDegPerSec
                : WrapDeg180(curr.EstYawDeg - prev.EstYawDeg) / dt;
            bool angSaturated = Math.Abs(wzPrevDeg) >= 0.92 * prior.MaxAngularSpeedDegPerSec ||
                                Math.Abs(wzCurrDeg) >= 0.92 * prior.MaxAngularSpeedDegPerSec;

            double wzPrevRad = wzPrevDeg * DegToRad;
            double wzCurrRad = wzCurrDeg * DegToRad;
            double alphaZ = (wzCurrRad - wzPrevRad) / dt;
            double tz = curr.AppliedTorqueBodyZ;
            if (wheels)
            {
                if (TurnOnWheels(prior, observations, i) is { } row) yawRows.Add(row);
            }
            else if (!angSaturated && double.IsFinite(alphaZ) && double.IsFinite(tz) &&
                (Math.Abs(tz) > 0.01 || Math.Abs(wzPrevRad) > 0.005))
            {
                yawRows.Add((tz, -wzPrevRad, -Math.Abs(wzPrevRad) * wzPrevRad, alphaZ));
            }
        }

        // Persistence-of-excitation guard: never fit mass/inertia to unexcited near-zero noise!
        double maxAbsFx = surgeRows.Count > 0 ? surgeRows.Max(r => Math.Abs(r.P0)) : 0.0;
        double maxAbsFz = heaveRows.Count > 0 ? heaveRows.Max(r => Math.Abs(r.P0)) : 0.0;
        double maxAbsTz = yawRows.Count > 0 ? yawRows.Max(r => Math.Abs(r.P0)) : 0.0;
        if (maxAbsFx < 0.40) surgeRows.Clear();
        if (maxAbsFz < 0.40) heaveRows.Clear();
        if (maxAbsTz < 0.05) yawRows.Clear();

        double priorInvM = 1.0 / prior.MassKg;
        double priorDxOverM = prior.LinearDragBody.X / prior.MassKg;
        double priorQxOverM = prior.QuadraticDragBody.X / prior.MassKg;
        double priorDzLinOverM = prior.LinearDragBody.Z / prior.MassKg;
        double priorQzLinOverM = prior.QuadraticDragBody.Z / prior.MassKg;
        double priorInvIz = 1.0 / prior.Inertia.Z;
        double priorDzOverIz = prior.AngularLinearDragBody.Z / prior.Inertia.Z;
        double priorQzOverIz = (wheels ? prior.TyreScrubNm : prior.AngularQuadraticDragBody.Z) / prior.Inertia.Z;

        double priorQxStd = Math.Max(0.05, 0.50 * priorQxOverM);
        double priorQzLinStd = Math.Max(0.05, 0.50 * priorQzLinOverM);
        double priorQzStd = Math.Max(0.05, 0.50 * priorQzOverIz);

        var (sTheta, sStd, surgeRms) = SolveBayesian3x3(
            surgeRows,
            new[] { priorInvM, priorDxOverM, priorQxOverM },
            new[] { prior.SurgeInverseMassStd, prior.SurgeDragOverMassStd, priorQxStd },
            measurementNoiseStd: 0.025);

        var (hTheta, hStd, heaveRms) = allowHeaveIdentification
            ? SolveBayesian3x3(
                heaveRows,
                new[] { priorInvM, priorDzLinOverM, priorQzLinOverM },
                new[] { prior.SurgeInverseMassStd, prior.HeaveDragOverMassStd, priorQzLinStd },
                measurementNoiseStd: 0.08)
            : (new[] { priorInvM, priorDzLinOverM, priorQzLinOverM },
               new[] { prior.SurgeInverseMassStd, prior.HeaveDragOverMassStd, priorQzLinStd },
               double.NaN);

        var (yTheta, yStd, yawRms) = SolveBayesian3x3(
            yawRows,
            new[] { priorInvIz, priorDzOverIz, priorQzOverIz },
            new[] { prior.YawInverseInertiaStd, prior.YawDragOverInertiaStd, priorQzStd },
            measurementNoiseStd: 0.020);

        // Explicit invalid-identification guard: physically impossible non-positive inverse mass/inertia must flag safe fallback!
        if ((surgeRows.Count >= 4 && (!double.IsFinite(sTheta[0]) || sTheta[0] <= 1e-4)) ||
            (allowHeaveIdentification && heaveRows.Count >= 4 && (!double.IsFinite(hTheta[0]) || hTheta[0] <= 1e-4)) ||
            (yawRows.Count >= 4 && (!double.IsFinite(yTheta[0]) || yTheta[0] <= 1e-4)))
        {
            return prior with
            {
                ModelLabel = $"{outputLabel}_SafeFallbackToNominal",
                FallbackToNominalTriggered = true,
                FallbackReason = "NON_POSITIVE_INVERSE_INERTIA_FALLBACK_TO_NOMINAL"
            };
        }

        // Fuse inverse-mass estimate from surge and heave via inverse-variance precision weighting
        double learnedMass = prior.MassKg;
        bool hasSurgeMass = surgeRows.Count >= 4 && sTheta[0] > 1e-4;
        bool hasHeaveMass = allowHeaveIdentification && heaveRows.Count >= 4 && hTheta[0] > 1e-4;
        if (hasSurgeMass && hasHeaveMass)
        {
            double precS = 1.0 / Math.Max(1e-12, sStd[0] * sStd[0]);
            double precH = 1.0 / Math.Max(1e-12, hStd[0] * hStd[0]);
            double fusedInvM = (precS * sTheta[0] + precH * hTheta[0]) / (precS + precH);
            learnedMass = Math.Clamp(1.0 / fusedInvM, prior.MassKg * 0.25, prior.MassKg * 4.0);
        }
        else if (hasSurgeMass)
        {
            learnedMass = Math.Clamp(1.0 / sTheta[0], prior.MassKg * 0.25, prior.MassKg * 4.0);
        }
        else if (hasHeaveMass)
        {
            learnedMass = Math.Clamp(1.0 / hTheta[0], prior.MassKg * 0.25, prior.MassKg * 4.0);
        }

        double learnedDragX = surgeRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[1]) * learnedMass, prior.LinearDragBody.X * 0.1, prior.LinearDragBody.X * 10.0)
            : prior.LinearDragBody.X;
        double learnedQuadDragX = surgeRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[2]) * learnedMass, prior.QuadraticDragBody.X * 0.1, prior.QuadraticDragBody.X * 10.0)
            : prior.QuadraticDragBody.X;

        double learnedDragZ = allowHeaveIdentification && heaveRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, hTheta[1]) * learnedMass, prior.LinearDragBody.Z * 0.1, prior.LinearDragBody.Z * 10.0)
            : prior.LinearDragBody.Z;
        double learnedQuadDragZ = allowHeaveIdentification && heaveRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, hTheta[2]) * learnedMass, prior.QuadraticDragBody.Z * 0.1, prior.QuadraticDragBody.Z * 10.0)
            : prior.QuadraticDragBody.Z;

        double learnedIz = yawRows.Count >= 4 && yTheta[0] > 1e-4
            ? Math.Clamp(1.0 / yTheta[0], prior.Inertia.Z * 0.25, prior.Inertia.Z * 4.0)
            : prior.Inertia.Z;
        double learnedAngDragZ = yawRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, yTheta[1]) * learnedIz, prior.AngularLinearDragBody.Z * 0.1, prior.AngularLinearDragBody.Z * 10.0)
            : prior.AngularLinearDragBody.Z;
        double learnedScrub = wheels && yawRows.Count >= 4 ? Math.Clamp(yTheta[2] * learnedIz, prior.TyreScrubNm * 0.1, prior.TyreScrubNm * 3.0) : prior.TyreScrubNm;
        double learnedAngQuadDragZ = yawRows.Count >= 4 && !wheels
            ? Math.Clamp(Math.Max(0.0, yTheta[2]) * learnedIz, prior.AngularQuadraticDragBody.Z * 0.1, prior.AngularQuadraticDragBody.Z * 10.0)
            : prior.AngularQuadraticDragBody.Z;

        double ratioSurgeM = sStd[0] / Math.Max(1e-12, prior.SurgeInverseMassStd);
        double ratioSurgeD = sStd[1] / Math.Max(1e-12, prior.SurgeDragOverMassStd);
        double ratioHeaveD = hStd[1] / Math.Max(1e-12, prior.HeaveDragOverMassStd);
        double ratioYawI = yStd[0] / Math.Max(1e-12, prior.YawInverseInertiaStd);
        double ratioYawD = yStd[1] / Math.Max(1e-12, prior.YawDragOverInertiaStd);

        double postUncIndex = allowHeaveIdentification
            ? (effectiveSurgeAllowed
                ? 0.20 * (ratioSurgeM + ratioSurgeD + ratioHeaveD + ratioYawI + ratioYawD)
                : (1.0 / 3.0) * (ratioHeaveD + ratioYawI + ratioYawD))
            : (effectiveSurgeAllowed
                ? 0.25 * (ratioSurgeM + ratioSurgeD + ratioYawI + ratioYawD)
                : 0.50 * (ratioYawI + ratioYawD));

        var rmsList = new List<double>(3);
        if (double.IsFinite(surgeRms)) rmsList.Add(surgeRms);
        if (double.IsFinite(heaveRms)) rmsList.Add(heaveRms);
        if (double.IsFinite(yawRms)) rmsList.Add(yawRms);
        double combinedRms = rmsList.Count > 0 ? rmsList.Average() : double.NaN;

        var candidate = prior with
        {
            ModelLabel = outputLabel,
            MassKg = learnedMass,
            Inertia = new Vec3(prior.Inertia.X, prior.Inertia.Y, learnedIz),
            LinearDragBody = new Vec3(learnedDragX, prior.LinearDragBody.Y, learnedDragZ),
            QuadraticDragBody = new Vec3(learnedQuadDragX, prior.QuadraticDragBody.Y, learnedQuadDragZ),
            AngularLinearDragBody = new Vec3(prior.AngularLinearDragBody.X, prior.AngularLinearDragBody.Y, learnedAngDragZ),
            AngularQuadraticDragBody = new Vec3(prior.AngularQuadraticDragBody.X, prior.AngularQuadraticDragBody.Y, learnedAngQuadDragZ),
            SurgeInverseMassStd = sStd[0],
            SurgeDragOverMassStd = sStd[1],
            HeaveDragOverMassStd = hStd[1],
            YawInverseInertiaStd = yStd[0],
            YawDragOverInertiaStd = yStd[1],
            PosteriorUncertaintyIndex = postUncIndex,
            SurgeExcitationSamples = surgeRows.Count,
            HeaveExcitationSamples = heaveRows.Count,
            YawExcitationSamples = yawRows.Count,
            IdentificationResidualRms = combinedRms,
            TyreScrubNm = learnedScrub
        };

        // Safe nominal fallback gate: if candidate model degrades trajectory fit on observed data vs trusted nominal
        // (e.g. poorly conditioned / unexcited maneuver), revert safely to trusted nominal parameters!
        if (observations.Count >= 10)
        {
            var priorFit = EvaluateHeldOutPrediction(prior, observations, isPlanarMedium, false, hasHorizontalVelocityObservability);
            var candFit = EvaluateHeldOutPrediction(candidate, observations, isPlanarMedium, false, hasHorizontalVelocityObservability);
            bool candInvalid = !double.IsFinite(candFit.PositionRmseM) || !double.IsFinite(candFit.WrappedHeadingRmseDeg);
            bool candDegraded = !candInvalid &&
                (candFit.PositionRmseM > priorFit.PositionRmseM * 1.15 + 0.03 ||
                 candFit.WrappedHeadingRmseDeg > priorFit.WrappedHeadingRmseDeg * 1.25 + 1.0);
            if (candInvalid || candDegraded)
            {
                return prior with
                {
                    ModelLabel = $"{outputLabel}_SafeFallbackToNominal",
                    FallbackToNominalTriggered = true,
                    FallbackReason = candInvalid
                        ? "CANDIDATE_NON_FINITE_FIT_FALLBACK_TO_NOMINAL"
                        : $"CANDIDATE_DEGRADED_VS_NOMINAL(candPos={candFit.PositionRmseM:F3}m>nomPos={priorFit.PositionRmseM:F3}m)"
                };
            }
        }

        return candidate;
    }

    /// <summary>
    /// Wind-propelled sailboat identification (Yelkin): identifies effective sail drive efficiency
    /// (sailArea / mass ratio) and rudder yaw effectiveness strictly from fused velocity/yaw observations,
    /// ambient wind velocity, and commanded rudder deflection — ZERO motor thrusters and ZERO truth parameter reads!
    /// In zero wind, uncertainty honestly stays 1.0 (unidentifiable).
    /// </summary>
    private DynamicsModelParameters IdentifyWindSailboatFromObservations(
        DynamicsModelParameters prior,
        IReadOnlyList<SystemIdObservationSample> observations,
        string outputLabel)
    {
        var sailRows = new List<(double P0, double P1, double P2, double Y)>();
        var rudderRows = new List<(double P0, double P1, double P2, double Y)>();

        for (int i = 1; i < observations.Count; i++)
        {
            var prev = observations[i - 1];
            var curr = observations[i];
            double dt = curr.SimTimeSec - prev.SimTimeSec;
            if (!double.IsFinite(dt) || dt <= 1e-4 || dt > 0.5) continue;
            if (double.IsNaN(prev.EstVxWorld) || double.IsNaN(curr.EstVxWorld) || double.IsNaN(prev.EstYawDeg))
                continue;

            double windN = Math.Abs(curr.WindNorthMps) > 1e-6 ? curr.WindNorthMps : prev.WindNorthMps;
            if (Math.Abs(windN) < 0.2) continue;

            double yawRadPrev = prev.EstYawDeg * DegToRad;
            double cosY = Math.Cos(yawRadPrev), sinY = Math.Sin(yawRadPrev);
            double vSurgePrev = cosY * prev.EstVxWorld + sinY * prev.EstVyWorld;
            double yawRadCurr = curr.EstYawDeg * DegToRad;
            double vSurgeCurr = Math.Cos(yawRadCurr) * curr.EstVxWorld + Math.Sin(yawRadCurr) * curr.EstVyWorld;

            ComputeNominalSailAndRudder(
                prior, prev.EstVxWorld, prev.EstVyWorld, prev.EstYawDeg,
                windN, curr.SailRudderDeflectionDeg,
                out double nomSailDriveN, out _, out double nomRudderTorqueNm);

            double axBody = (vSurgeCurr - vSurgePrev) / dt;
            double nomSailAcc = nomSailDriveN / prior.MassKg;
            if (double.IsFinite(axBody) && Math.Abs(nomSailAcc) > 1e-4)
            {
                sailRows.Add((nomSailAcc, -vSurgePrev, -Math.Abs(vSurgePrev) * vSurgePrev, axBody));
            }

            double wzPrevRad = (double.IsFinite(prev.EstYawRateDegPerSec) ? prev.EstYawRateDegPerSec : 0.0) * DegToRad;
            double wzCurrRad = (double.IsFinite(curr.EstYawRateDegPerSec) ? curr.EstYawRateDegPerSec : 0.0) * DegToRad;
            double alphaZ = (wzCurrRad - wzPrevRad) / dt;
            double nomRudAlpha = nomRudderTorqueNm / prior.Inertia.Z;
            if (double.IsFinite(alphaZ) && (Math.Abs(nomRudAlpha) > 1e-5 || Math.Abs(wzPrevRad) > 1e-4))
            {
                rudderRows.Add((nomRudAlpha, -wzPrevRad, -Math.Abs(wzPrevRad) * wzPrevRad, alphaZ));
            }
        }

        double priorDxOverM = prior.LinearDragBody.X / prior.MassKg;
        double priorQxOverM = prior.QuadraticDragBody.X / prior.MassKg;
        double priorYawDampOverIz = 10.0 / prior.Inertia.Z;

        var (sTheta, sStd, sailRms) = SolveBayesian3x3(
            sailRows,
            new[] { prior.SailDriveEfficiencyScale, priorDxOverM, priorQxOverM },
            new[] { prior.SailEfficiencyStd, Math.Max(0.05, 0.50 * priorDxOverM), Math.Max(0.05, 0.50 * priorQxOverM) },
            measurementNoiseStd: 0.008);

        var (rTheta, rStd, rudRms) = SolveBayesian3x3(
            rudderRows,
            new[] { prior.RudderYawEffectivenessScale, priorYawDampOverIz, 0.05 },
            new[] { prior.RudderEffectivenessStd, Math.Max(0.05, 0.50 * priorYawDampOverIz), 0.10 },
            measurementNoiseStd: 0.008);

        double learnedSailScale = sailRows.Count >= 4
            ? Math.Clamp(sTheta[0], 0.25, 3.0)
            : prior.SailDriveEfficiencyScale;
        double learnedDragX = sailRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[1]) * prior.MassKg, prior.LinearDragBody.X * 0.1, prior.LinearDragBody.X * 10.0)
            : prior.LinearDragBody.X;
        double learnedQuadDragX = sailRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[2]) * prior.MassKg, prior.QuadraticDragBody.X * 0.1, prior.QuadraticDragBody.X * 10.0)
            : prior.QuadraticDragBody.X;

        double learnedRudderScale = rudderRows.Count >= 4
            ? Math.Clamp(rTheta[0], 0.25, 3.0)
            : prior.RudderYawEffectivenessScale;

        double ratioSail = sStd[0] / Math.Max(1e-12, prior.SailEfficiencyStd);
        double ratioDrag = sStd[1] / Math.Max(1e-12, Math.Max(0.05, 0.50 * priorDxOverM));
        double ratioRud = rStd[0] / Math.Max(1e-12, prior.RudderEffectivenessStd);
        double ratioYawD = rStd[1] / Math.Max(1e-12, Math.Max(0.05, 0.50 * priorYawDampOverIz));
        double postUnc = 0.25 * (ratioSail + ratioDrag + ratioRud + ratioYawD);

        return prior with
        {
            ModelLabel = outputLabel,
            LinearDragBody = new Vec3(learnedDragX, prior.LinearDragBody.Y, prior.LinearDragBody.Z),
            QuadraticDragBody = new Vec3(learnedQuadDragX, prior.QuadraticDragBody.Y, prior.QuadraticDragBody.Z),
            SailDriveEfficiencyScale = learnedSailScale,
            RudderYawEffectivenessScale = learnedRudderScale,
            SailEfficiencyStd = sStd[0],
            RudderEffectivenessStd = rStd[0],
            PosteriorUncertaintyIndex = postUnc,
            SailExcitationSamples = sailRows.Count,
            YawExcitationSamples = rudderRows.Count,
            IdentificationResidualRms = double.IsFinite(sailRms) ? sailRms : rudRms
        };
    }

    public HeldOutTrajectoryMetrics EvaluateHeldOutPrediction(
        DynamicsModelParameters model,
        IReadOnlyList<SystemIdObservationSample> heldOutTrace,
        bool isSurfaceWaterMedium = false,
        bool isWindSailboat = false,
        bool hasHorizontalPositionObservability = true,
        bool enableAerialGravity = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(heldOutTrace);

        var valid = heldOutTrace.Where(s => !double.IsNaN(s.EstX) && !double.IsNaN(s.EstYawDeg)).ToList();
        if (valid.Count < 3)
            return new HeldOutTrajectoryMetrics(model.ModelLabel, valid.Count, double.NaN, double.NaN, double.NaN, 0.0, 0.0);

        var first = valid[0];
        var simState = new VehicleState(
            Position: new Vec3(first.EstX, first.EstY, first.EstZ),
            LinearVelocity: new Vec3(
                double.IsFinite(first.EstVxWorld) ? first.EstVxWorld : 0.0,
                double.IsFinite(first.EstVyWorld) ? first.EstVyWorld : 0.0,
                double.IsFinite(first.EstVzWorld) ? first.EstVzWorld : 0.0),
            Orientation: new Orientation(first.EstRollDeg, first.EstPitchDeg, first.EstYawDeg),
            AngularVelocity: new Vec3(0.0, 0.0, double.IsFinite(first.EstYawRateDegPerSec) ? first.EstYawRateDegPerSec : 0.0),
            LinearForce: Vec3.Zero,
            AngularTorque: Vec3.Zero);

        double sumPosSq = 0.0, sumVelSq = 0.0, sumYawSq = 0.0;
        double totalEnergyWh = valid.Sum(s => s.StepEnergyWh);
        int evaluated = 0;

        for (int i = 1; i < valid.Count; i++)
        {
            var prev = valid[i - 1];
            var obs = valid[i];
            double dt = obs.SimTimeSec - prev.SimTimeSec;
            if (!double.IsFinite(dt) || dt <= 1e-4 || dt > 0.5)
            {
                // Multi-episode observation boundary: re-anchor rollout state to the start of the new episode.
                simState = new VehicleState(
                    Position: new Vec3(obs.EstX, obs.EstY, obs.EstZ),
                    LinearVelocity: new Vec3(
                        double.IsFinite(obs.EstVxWorld) ? obs.EstVxWorld : 0.0,
                        double.IsFinite(obs.EstVyWorld) ? obs.EstVyWorld : 0.0,
                        double.IsFinite(obs.EstVzWorld) ? obs.EstVzWorld : 0.0),
                    Orientation: new Orientation(obs.EstRollDeg, obs.EstPitchDeg, obs.EstYawDeg),
                    AngularVelocity: new Vec3(0.0, 0.0, double.IsFinite(obs.EstYawRateDegPerSec) ? obs.EstYawRateDegPerSec : 0.0),
                    LinearForce: Vec3.Zero,
                    AngularTorque: Vec3.Zero);
                continue;
            }

            if (isWindSailboat)
            {
                double windN = Math.Abs(obs.WindNorthMps) > 1e-6 ? obs.WindNorthMps : prev.WindNorthMps;
                ComputeNominalSailAndRudder(
                    model, simState.LinearVelocity.X, simState.LinearVelocity.Y, simState.Orientation.YawDeg,
                    windN, obs.SailRudderDeflectionDeg,
                    out double nomDriveN, out double nomLateralN, out double nomRudTorqueNm);

                double yawRad = simState.Orientation.YawDeg * DegToRad;
                double cosY = Math.Cos(yawRad), sinY = Math.Sin(yawRad);
                double vSurge = cosY * simState.LinearVelocity.X + sinY * simState.LinearVelocity.Y;
                double hullDragX = -model.LinearDragBody.X * vSurge - model.QuadraticDragBody.X * Math.Abs(vSurge) * vSurge;
                double fBodyX = model.SailDriveEfficiencyScale * nomDriveN + hullDragX;
                double fBodyY = nomLateralN;
                double tBodyZ = model.RudderYawEffectivenessScale * nomRudTorqueNm - 10.0 * (simState.AngularVelocity.Z * DegToRad);

                var withSail = simState.ClearForces() with
                {
                    LinearForce = simState.Orientation.BodyToWorld(new Vec3(fBodyX, fBodyY, 0.0)),
                    AngularTorque = new Vec3(0.0, 0.0, tBodyZ)
                };
                simState = withSail.IntegrateMarine(
                    dt: dt, mass: model.MassKg, inertia: model.Inertia,
                    linearDragBody: Vec3.Zero, quadraticDragBody: Vec3.Zero,
                    angularLinearDragBody: Vec3.Zero, angularQuadraticDragBody: Vec3.Zero,
                    maxLinearSpeed: model.MaxLinearSpeedMps, maxAngularSpeedDeg: model.MaxAngularSpeedDegPerSec);
            }
            else if (model.TyreScrubNm > 0.0)
            {
                simState = RollAhead(model, simState, obs.AppliedForceBodyX, obs.AppliedTorqueBodyZ, dt);
            }
            else
            {
                var fBody = isSurfaceWaterMedium
                    ? new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, 0.0)
                    : new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, obs.AppliedForceBodyZ);
                var tBody = isSurfaceWaterMedium
                    ? new Vec3(0.0, 0.0, obs.AppliedTorqueBodyZ)
                    : new Vec3(obs.AppliedTorqueBodyX, obs.AppliedTorqueBodyY, obs.AppliedTorqueBodyZ);

                if (model.NetBuoyancyN != 0.0 && !isSurfaceWaterMedium) fBody += simState.Orientation.WorldToBody(new Vec3(0.0, 0.0, model.NetBuoyancyN));

                var linearDrag = model.LinearDragBody;
                if (enableAerialGravity)
                {
                    var gravBody = simState.Orientation.WorldToBody(new Vec3(0.0, 0.0, -model.MassKg * 9.80665));
                    fBody = new Vec3(fBody.X + gravBody.X, fBody.Y + gravBody.Y, fBody.Z + gravBody.Z);
                    linearDrag = new Vec3(
                        Math.Max(1.5, linearDrag.X),
                        Math.Max(3.0, linearDrag.Y),
                        Math.Max(4.0, linearDrag.Z));
                }

                var withForces = simState.ClearForces() with
                {
                    LinearForce = simState.Orientation.BodyToWorld(fBody),
                    AngularTorque = tBody
                };

                simState = withForces.IntegrateMarine(
                    dt: dt,
                    mass: model.MassKg,
                    inertia: model.Inertia,
                    linearDragBody: linearDrag,
                    quadraticDragBody: model.QuadraticDragBody,
                    angularLinearDragBody: model.AngularLinearDragBody,
                    angularQuadraticDragBody: model.AngularQuadraticDragBody,
                    maxLinearSpeed: model.MaxLinearSpeedMps,
                    maxAngularSpeedDeg: model.MaxAngularSpeedDegPerSec);

                if (enableAerialGravity && simState.Position.Z < 0.0)
                {
                    simState = simState with
                    {
                        Position = new Vec3(simState.Position.X, simState.Position.Y, 0.0),
                        LinearVelocity = new Vec3(
                            simState.LinearVelocity.X,
                            simState.LinearVelocity.Y,
                            Math.Max(0.0, simState.LinearVelocity.Z))
                    };
                }
            }

            double dx = hasHorizontalPositionObservability ? (simState.Position.X - obs.EstX) : 0.0;
            double dy = hasHorizontalPositionObservability ? (simState.Position.Y - obs.EstY) : 0.0;
            double dz = (isSurfaceWaterMedium || isWindSailboat) ? 0.0 : (simState.Position.Z - obs.EstZ);
            sumPosSq += dx * dx + dy * dy + dz * dz;

            double dvx = hasHorizontalPositionObservability ? (simState.LinearVelocity.X - (double.IsFinite(obs.EstVxWorld) ? obs.EstVxWorld : 0.0)) : 0.0;
            double dvy = hasHorizontalPositionObservability ? (simState.LinearVelocity.Y - (double.IsFinite(obs.EstVyWorld) ? obs.EstVyWorld : 0.0)) : 0.0;
            double dvz = (isSurfaceWaterMedium || isWindSailboat) ? 0.0 : (simState.LinearVelocity.Z - (double.IsFinite(obs.EstVzWorld) ? obs.EstVzWorld : 0.0));
            sumVelSq += dvx * dvx + dvy * dvy + dvz * dvz;

            double dyaw = WrapDeg180(simState.Orientation.YawDeg - obs.EstYawDeg);
            sumYawSq += dyaw * dyaw;
            evaluated++;
        }

        if (evaluated == 0)
            return new HeldOutTrajectoryMetrics(model.ModelLabel, 0, double.NaN, double.NaN, double.NaN, 0.0, totalEnergyWh);

        double posRmse = Math.Sqrt(sumPosSq / evaluated);
        double velRmse = Math.Sqrt(sumVelSq / evaluated);
        double yawRmse = Math.Sqrt(sumYawSq / evaluated);
        double accuracy = 1.0 / (1.0 + posRmse + 0.1 * yawRmse);

        return new HeldOutTrajectoryMetrics(
            model.ModelLabel, evaluated, posRmse, velRmse, yawRmse, accuracy, totalEnergyWh);
    }

    /// <summary>
    /// One equation for the turn of a wheeled vehicle over 0.4 s, where the third part is not the water but the tyres. The moment first spins up the wheels
    /// and bends the treads, so over a single step the turn lags behind it and the inertia looks three times too large. Null while a tyre still sticks, which
    /// takes every moment without a turn, and while the wheels are locked.
    /// </summary>
    private static (double P0, double P1, double P2, double Y)? TurnOnWheels(DynamicsModelParameters prior, IReadOnlyList<SystemIdObservationSample> seen, int from)
    {
        const int Window = 8;
        if (from + Window >= seen.Count) return null;
        double moment = 0, turned = 0, scrub = 0;
        for (int j = from; j <= from + Window; j++)
        {
            var o = seen[j];
            double rate = o.EstYawRateDegPerSec * DegToRad, dt = j == from ? 0.0 : o.SimTimeSec - seen[j - 1].SimTimeSec;
            if (!double.IsFinite(rate) || Math.Abs(rate) < 0.05 || Math.Abs(o.EstYawRateDegPerSec) >= 0.92 * prior.MaxAngularSpeedDegPerSec) return null;
            if (o.AppliedTorqueBodyZ == 0.0 && o.AppliedForceBodyX == 0.0) return null;
            if (j == from) continue;
            if (!double.IsFinite(dt) || dt <= 1e-4 || dt > 0.25) return null;
            double yaw = o.EstYawDeg * DegToRad, ahead = o.EstVxWorld * Math.Cos(yaw) + o.EstVyWorld * Math.Sin(yaw);
            moment += o.AppliedTorqueBodyZ * dt;
            turned += rate * dt;
            scrub += Math.Sign(rate) * SkidSteer.ScrubShare(rate, ahead, prior.WheelHalfBaseM, prior.WheelHalfTrackM) * dt;
        }
        double change = (seen[from + Window].EstYawRateDegPerSec - seen[from].EstYawRateDegPerSec) * DegToRad;
        return double.IsFinite(moment + turned + scrub + change) ? (moment, -turned, -scrub, change) : null;
    }

    /// <summary>One step of a wheeled vehicle that follows its track: the tyres let it neither slide sideways nor turn freely, and lock when nothing is asked.</summary>
    private static VehicleState RollAhead(DynamicsModelParameters model, VehicleState state, double forceN, double momentNm, double dt)
    {
        double yaw = state.Orientation.YawDeg * DegToRad, speed = state.LinearVelocity.X * Math.Cos(yaw) + state.LinearVelocity.Y * Math.Sin(yaw), rate = state.AngularVelocity.Z * DegToRad;
        double gripN = SkidSteer.PlannedGrip * model.MassKg * AerialFlightPhysics.StandardGravityMps2;
        double next = Math.Abs(forceN) < 1e-9 && Math.Abs(momentNm) < 1e-9
            ? Math.Sign(speed) * Math.Max(0.0, Math.Abs(speed) - gripN / model.MassKg * dt)
            : speed + (Math.Clamp(forceN, -gripN, gripN) - (model.LinearDragBody.X + model.QuadraticDragBody.X * Math.Abs(speed)) * speed) / model.MassKg * dt;
        double turned = SkidSteer.YawRateAfter(rate, momentNm, model.Inertia.Z, model.TyreScrubNm, model.AngularLinearDragBody.Z, next, model.WheelHalfBaseM, model.WheelHalfTrackM, dt);
        double heading = yaw + 0.5 * (rate + turned) * dt, way = 0.5 * (speed + next) * dt, middle = 0.5 * (yaw + heading);
        return state with
        {
            Position = state.Position + new Vec3(way * Math.Cos(middle), way * Math.Sin(middle), 0.0), LinearVelocity = new Vec3(next * Math.Cos(heading), next * Math.Sin(heading), 0.0),
            Orientation = new Orientation(0.0, 0.0, heading / DegToRad), AngularVelocity = new Vec3(0.0, 0.0, turned / DegToRad)
        };
    }

    private static void ComputeNominalSailAndRudder(
        DynamicsModelParameters model,
        double vxWorld, double vyWorld, double yawDeg,
        double windNorthMps, double rudderDeflectionDeg,
        out double sailDriveBodyN,
        out double lateralNetBodyN,
        out double rudderYawTorqueNm)
    {
        double yawRad = yawDeg * DegToRad;
        double cosY = Math.Cos(yawRad), sinY = Math.Sin(yawRad);
        double vSurge = cosY * vxWorld + sinY * vyWorld;
        double vSway = -sinY * vxWorld + cosY * vyWorld;

        double awX = -vxWorld;
        double awY = windNorthMps - vyWorld;
        double trueWindSpeed = Math.Abs(windNorthMps);
        double awSpeed = Math.Sqrt(awX * awX + awY * awY);

        double twaDeg = 180.0;
        if (trueWindSpeed > 1e-6)
        {
            double windFromY = -windNorthMps;
            double bodyFromX = sinY * windFromY;
            double bodyFromY = cosY * windFromY;
            twaDeg = Math.Atan2(bodyFromY, bodyFromX) * (180.0 / Math.PI);
        }
        double absTwa = Math.Abs(twaDeg);
        bool inNoGo = trueWindSpeed > 1e-6 && absTwa < model.NoGoHalfAngleDeg;

        sailDriveBodyN = 0.0;
        double sailHeelBodyN = 0.0;
        if (trueWindSpeed > 1e-6)
        {
            double polar = EvaluatePolar(absTwa, model.NoGoHalfAngleDeg);
            double qAir = 0.5 * AirDensity * awSpeed * awSpeed;
            double trimRad = NominalSailTrimDeg * DegToRad;
            double trimEff = Math.Clamp(0.45 + 0.55 * Math.Sin(trimRad + 0.35), 0.25, 1.0);
            if (inNoGo)
            {
                sailDriveBodyN = -qAir * model.SailAreaM2 * 0.18;
            }
            else
            {
                double leewardSign = twaDeg >= 0.0 ? -1.0 : 1.0;
                sailDriveBodyN = qAir * model.SailAreaM2 * polar * 1.45 * trimEff;
                sailHeelBodyN = leewardSign * qAir * model.SailAreaM2 * Math.Sin(absTwa * DegToRad) * 0.95 * trimEff;
            }
        }

        double qWaterSway = 0.5 * WaterDensity * Math.Abs(vSway) * vSway;
        double keelLateralN = -qWaterSway * model.KeelAreaM2 * 2.8 - model.QuadraticDragBody.Y * Math.Abs(vSway) * vSway - 35.0 * vSway;
        lateralNetBodyN = sailHeelBodyN + keelLateralN;

        double rudderRad = Math.Clamp(rudderDeflectionDeg, -35.0, 35.0) * DegToRad;
        double flowSpeedSq = vSurge * Math.Abs(vSurge);
        rudderYawTorqueNm = 0.5 * WaterDensity * flowSpeedSq * RudderAreaM2 * 2.4 * Math.Sin(rudderRad) * RudderLeverArmM;
    }

    private static double EvaluatePolar(double absTwa, double noGoHalfAngleDeg)
    {
        double a = Math.Clamp(absTwa, 0.0, 180.0);
        if (a < noGoHalfAngleDeg) return 0.0;
        (double Angle, double Ratio)[] table =
        {
            (noGoHalfAngleDeg, 0.28), (60.0, 0.42), (90.0, 0.52), (135.0, 0.48), (180.0, 0.36)
        };
        for (int i = 0; i < table.Length - 1; i++)
        {
            if (a >= table[i].Angle && a <= table[i + 1].Angle)
                return table[i].Ratio + (a - table[i].Angle) / (table[i + 1].Angle - table[i].Angle) * (table[i + 1].Ratio - table[i].Ratio);
        }
        return table[^1].Ratio;
    }

    private static (double[] Theta, double[] Stds, double ResidualRms) SolveBayesian3x3(
        List<(double P0, double P1, double P2, double Y)> rows,
        double[] prior,
        double[] priorStds,
        double measurementNoiseStd)
    {
        if (rows.Count < 4)
            return ((double[])prior.Clone(), (double[])priorStds.Clone(), double.NaN);

        double invNoiseVar = 1.0 / Math.Max(1e-12, measurementNoiseStd * measurementNoiseStd);
        var a = new double[3, 3];
        var b = new double[3];
        for (int k = 0; k < 3; k++)
        {
            double invP = 1.0 / Math.Max(1e-12, priorStds[k] * priorStds[k]);
            a[k, k] = invP;
            b[k] = invP * prior[k];
        }

        foreach (var r in rows)
        {
            double[] p = { r.P0, r.P1, r.P2 };
            for (int i = 0; i < 3; i++)
            {
                b[i] += invNoiseVar * p[i] * r.Y;
                for (int j = 0; j < 3; j++)
                    a[i, j] += invNoiseVar * p[i] * p[j];
            }
        }

        if (!TryInvert3x3(a, out var cov))
            return ((double[])prior.Clone(), (double[])priorStds.Clone(), double.NaN);

        var theta = new double[3];
        var stds = new double[3];
        for (int i = 0; i < 3; i++)
        {
            theta[i] = cov[i, 0] * b[0] + cov[i, 1] * b[1] + cov[i, 2] * b[2];
            stds[i] = Math.Sqrt(Math.Max(1e-18, cov[i, i]));
        }

        double sse = 0.0;
        foreach (var r in rows)
        {
            double err = r.Y - (theta[0] * r.P0 + theta[1] * r.P1 + theta[2] * r.P2);
            sse += err * err;
        }
        return (theta, stds, Math.Sqrt(sse / rows.Count));
    }

    private static bool TryInvert3x3(double[,] m, out double[,] inv)
    {
        inv = new double[3, 3];
        double c00 = m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1];
        double c01 = -(m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]);
        double c02 = m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0];
        double det = m[0, 0] * c00 + m[0, 1] * c01 + m[0, 2] * c02;
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-18)
            return false;
        double id = 1.0 / det;
        inv[0, 0] = c00 * id;
        inv[0, 1] = -(m[0, 1] * m[2, 2] - m[0, 2] * m[2, 1]) * id;
        inv[0, 2] = (m[0, 1] * m[1, 2] - m[0, 2] * m[1, 1]) * id;
        inv[1, 0] = c01 * id;
        inv[1, 1] = (m[0, 0] * m[2, 2] - m[0, 2] * m[2, 0]) * id;
        inv[1, 2] = -(m[0, 0] * m[1, 2] - m[0, 2] * m[1, 0]) * id;
        inv[2, 0] = c02 * id;
        inv[2, 1] = -(m[0, 0] * m[2, 1] - m[0, 1] * m[2, 0]) * id;
        inv[2, 2] = (m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0]) * id;
        return true;
    }

    private static double WrapDeg180(double deg)
    {
        double w = (deg + 180.0) % 360.0;
        if (w < 0.0) w += 360.0;
        return w - 180.0;
    }
}
