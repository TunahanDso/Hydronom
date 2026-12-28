using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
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
    double NoGoHalfAngleDeg = 40.0)
{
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
            NoGoHalfAngleDeg: ParseTag("noGoHalfAngleDeg", 40.0));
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
        bool isWindSailboat = false)
    {
        ArgumentNullException.ThrowIfNull(prior);
        ArgumentNullException.ThrowIfNull(observations);

        if (isWindSailboat)
            return IdentifyWindSailboatFromObservations(prior, observations, outputLabel);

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

            double axBody = (vxCurrBody - vxPrevBody) / dt;
            double fx = curr.AppliedForceBodyX;
            // For 3D non-level pitch/roll, world acceleration projected onto body X avoids centrifugal cross-term bias
            if (Math.Abs(prev.EstPitchDeg) > 1.0 || Math.Abs(prev.EstRollDeg) > 1.0)
            {
                var accWorld = new Vec3(
                    (curr.EstVxWorld - prev.EstVxWorld) / dt,
                    (curr.EstVyWorld - prev.EstVyWorld) / dt,
                    (curr.EstVzWorld - prev.EstVzWorld) / dt);
                axBody = orientPrev.WorldToBody(accWorld).X;
            }
            if (allowSurgeIdentification && !linSaturated && double.IsFinite(axBody) && double.IsFinite(fx) &&
                (Math.Abs(fx) > 0.05 || Math.Abs(vxPrevBody) > 0.02))
            {
                surgeRows.Add((fx, -vxPrevBody, -Math.Abs(vxPrevBody) * vxPrevBody, axBody));
            }

            if (allowHeaveIdentification && !linSaturated &&
                double.IsFinite(prev.EstVzWorld) && double.IsFinite(curr.EstVzWorld))
            {
                var accWorldZ = new Vec3(
                    (curr.EstVxWorld - prev.EstVxWorld) / dt,
                    (curr.EstVyWorld - prev.EstVyWorld) / dt,
                    (curr.EstVzWorld - prev.EstVzWorld) / dt);
                double azBody = orientPrev.WorldToBody(accWorldZ).Z;
                double vzPrevBody = velPrevBody.Z;
                double fz = curr.AppliedForceBodyZ;
                if (double.IsFinite(azBody) && double.IsFinite(fz) && (Math.Abs(fz) > 0.05 || Math.Abs(vzPrevBody) > 0.02))
                {
                    heaveRows.Add((fz, -vzPrevBody, -Math.Abs(vzPrevBody) * vzPrevBody, azBody));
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
            if (!angSaturated && double.IsFinite(alphaZ) && double.IsFinite(tz) &&
                (Math.Abs(tz) > 0.01 || Math.Abs(wzPrevRad) > 0.005))
            {
                yawRows.Add((tz, -wzPrevRad, -Math.Abs(wzPrevRad) * wzPrevRad, alphaZ));
            }
        }

        // Persistence-of-excitation guard: never fit mass/inertia to unexcited near-zero noise!
        double maxAbsFx = surgeRows.Count > 0 ? surgeRows.Max(r => Math.Abs(r.P0)) : 0.0;
        double maxAbsFz = heaveRows.Count > 0 ? heaveRows.Max(r => Math.Abs(r.P0)) : 0.0;
        double maxAbsTz = yawRows.Count > 0 ? yawRows.Max(r => Math.Abs(r.P0)) : 0.0;
        if (maxAbsFx < 1.0) surgeRows.Clear();
        if (maxAbsFz < 1.0) heaveRows.Clear();
        if (maxAbsTz < 0.05) yawRows.Clear();

        double priorInvM = 1.0 / prior.MassKg;
        double priorDxOverM = prior.LinearDragBody.X / prior.MassKg;
        double priorQxOverM = prior.QuadraticDragBody.X / prior.MassKg;
        double priorDzLinOverM = prior.LinearDragBody.Z / prior.MassKg;
        double priorQzLinOverM = prior.QuadraticDragBody.Z / prior.MassKg;
        double priorInvIz = 1.0 / prior.Inertia.Z;
        double priorDzOverIz = prior.AngularLinearDragBody.Z / prior.Inertia.Z;
        double priorQzOverIz = prior.AngularQuadraticDragBody.Z / prior.Inertia.Z;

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
                measurementNoiseStd: 0.025)
            : (new[] { priorInvM, priorDzLinOverM, priorQzLinOverM },
               new[] { prior.SurgeInverseMassStd, prior.HeaveDragOverMassStd, priorQzLinStd },
               double.NaN);

        var (yTheta, yStd, yawRms) = SolveBayesian3x3(
            yawRows,
            new[] { priorInvIz, priorDzOverIz, priorQzOverIz },
            new[] { prior.YawInverseInertiaStd, prior.YawDragOverInertiaStd, priorQzStd },
            measurementNoiseStd: 0.020);

        // Fuse mass estimate from surge and (if surge unexcited) heave
        double learnedMass = prior.MassKg;
        if (surgeRows.Count >= 4 && sTheta[0] > 1e-4)
            learnedMass = Math.Clamp(1.0 / sTheta[0], prior.MassKg * 0.25, prior.MassKg * 4.0);
        else if (allowHeaveIdentification && heaveRows.Count >= 4 && hTheta[0] > 1e-4)
            learnedMass = Math.Clamp(1.0 / hTheta[0], prior.MassKg * 0.25, prior.MassKg * 4.0);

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
        double learnedAngQuadDragZ = yawRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, yTheta[2]) * learnedIz, prior.AngularQuadraticDragBody.Z * 0.1, prior.AngularQuadraticDragBody.Z * 10.0)
            : prior.AngularQuadraticDragBody.Z;

        double ratioSurgeM = sStd[0] / Math.Max(1e-12, prior.SurgeInverseMassStd);
        double ratioSurgeD = sStd[1] / Math.Max(1e-12, prior.SurgeDragOverMassStd);
        double ratioHeaveD = hStd[1] / Math.Max(1e-12, prior.HeaveDragOverMassStd);
        double ratioYawI = yStd[0] / Math.Max(1e-12, prior.YawInverseInertiaStd);
        double ratioYawD = yStd[1] / Math.Max(1e-12, prior.YawDragOverInertiaStd);

        double postUncIndex = allowHeaveIdentification
            ? 0.20 * (ratioSurgeM + ratioSurgeD + ratioHeaveD + ratioYawI + ratioYawD)
            : (allowSurgeIdentification
                ? 0.25 * (ratioSurgeM + ratioSurgeD + ratioYawI + ratioYawD)
                : 0.50 * (ratioYawI + ratioYawD));

        var rmsList = new List<double>(3);
        if (double.IsFinite(surgeRms)) rmsList.Add(surgeRms);
        if (double.IsFinite(heaveRms)) rmsList.Add(heaveRms);
        if (double.IsFinite(yawRms)) rmsList.Add(yawRms);
        double combinedRms = rmsList.Count > 0 ? rmsList.Average() : double.NaN;

        return prior with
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
            IdentificationResidualRms = combinedRms
        };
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
        bool isWindSailboat = false)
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
            if (!double.IsFinite(dt) || dt <= 1e-4) continue;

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
            else
            {
                var fBody = isSurfaceWaterMedium
                    ? new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, 0.0)
                    : new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, obs.AppliedForceBodyZ);
                var tBody = isSurfaceWaterMedium
                    ? new Vec3(0.0, 0.0, obs.AppliedTorqueBodyZ)
                    : new Vec3(obs.AppliedTorqueBodyX, obs.AppliedTorqueBodyY, obs.AppliedTorqueBodyZ);

                var withForces = simState.ClearForces() with
                {
                    LinearForce = simState.Orientation.BodyToWorld(fBody),
                    AngularTorque = tBody
                };

                simState = withForces.IntegrateMarine(
                    dt: dt,
                    mass: model.MassKg,
                    inertia: model.Inertia,
                    linearDragBody: model.LinearDragBody,
                    quadraticDragBody: model.QuadraticDragBody,
                    angularLinearDragBody: model.AngularLinearDragBody,
                    angularQuadraticDragBody: model.AngularQuadraticDragBody,
                    maxLinearSpeed: model.MaxLinearSpeedMps,
                    maxAngularSpeedDeg: model.MaxAngularSpeedDegPerSec);
            }

            double dx = simState.Position.X - obs.EstX;
            double dy = simState.Position.Y - obs.EstY;
            double dz = (isSurfaceWaterMedium || isWindSailboat) ? 0.0 : (simState.Position.Z - obs.EstZ);
            sumPosSq += dx * dx + dy * dy + dz * dz;

            double dvx = simState.LinearVelocity.X - (double.IsFinite(obs.EstVxWorld) ? obs.EstVxWorld : 0.0);
            double dvy = simState.LinearVelocity.Y - (double.IsFinite(obs.EstVyWorld) ? obs.EstVyWorld : 0.0);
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
