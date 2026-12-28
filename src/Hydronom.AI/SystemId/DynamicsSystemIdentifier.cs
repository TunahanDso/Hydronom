using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.AI.SystemId;

/// <summary>
/// Per-tick sensor observation + applied virtual actuator wrench collected strictly from allowed
/// Runtime sensor fusion outputs and HydroLink/HydRust acknowledgments (ZERO simulator truth parameters!).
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
    double StepEnergyWh);

/// <summary>
/// Physical dynamics parameter set (initial nominal or learned from observations) with real
/// Fisher/Bayesian posterior standard deviations.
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
    double YawInverseInertiaStd,
    double YawDragOverInertiaStd,
    double PosteriorUncertaintyIndex,
    int SurgeExcitationSamples,
    int YawExcitationSamples,
    double IdentificationResidualRms)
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
        double priorYawInvIStd = 0.50 * invIz;
        double priorYawDragStd = Math.Max(0.05, 0.50 * (angLinDrag.Z / inertia.Z));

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
            YawInverseInertiaStd: priorYawInvIStd,
            YawDragOverInertiaStd: priorYawDragStd,
            PosteriorUncertaintyIndex: 1.0,
            SurgeExcitationSamples: 0,
            YawExcitationSamples: 0,
            IdentificationResidualRms: double.NaN);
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
/// Identifies effective longitudinal surge (mass, linear drag X) and rotational yaw (Izz, angular drag Z)
/// parameters strictly from fused velocity/yaw-rate derivatives and applied HydRust wrench,
/// computes genuine posterior uncertainty from the Fisher information matrix, and rolls out candidate
/// models on unseen held-out missions using <see cref="VehicleState.IntegrateMarine"/>.
/// </summary>
public sealed class DynamicsSystemIdentifier
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    public DynamicsModelParameters IdentifyFromObservations(
        DynamicsModelParameters prior,
        IReadOnlyList<SystemIdObservationSample> observations,
        string outputLabel,
        bool allowSurgeIdentification = true)
    {
        ArgumentNullException.ThrowIfNull(prior);
        ArgumentNullException.ThrowIfNull(observations);

        // Build 3-parameter linear-in-parameters regressions matching VehicleState.IntegrateMarine:
        //   Surge: a_x = (1/m)*F_x - (d_lin_x/m)*v_x - (d_quad_x/m)*|v_x|*v_x
        //   Yaw:   alpha_z = (1/I_z)*T_z - (d_ang_lin_z/I_z)*w_z - (d_ang_quad_z/I_z)*|w_z|*w_z
        // Exclude ticks saturated at maxLinearSpeed / maxAngularSpeed where acceleration is clamped!
        var surgeRows = new List<(double P0, double P1, double P2, double Y)>();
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

            // Convert world velocity to body frame at prev heading
            double yawRadPrev = prev.EstYawDeg * DegToRad;
            double cosY = Math.Cos(yawRadPrev);
            double sinY = Math.Sin(yawRadPrev);
            double vxPrevBody = cosY * prev.EstVxWorld + sinY * prev.EstVyWorld;

            double yawRadCurr = curr.EstYawDeg * DegToRad;
            double vxCurrBody = Math.Cos(yawRadCurr) * curr.EstVxWorld + Math.Sin(yawRadCurr) * curr.EstVyWorld;

            double prevSpeed = Math.Sqrt(prev.EstVxWorld * prev.EstVxWorld + prev.EstVyWorld * prev.EstVyWorld);
            double currSpeed = Math.Sqrt(curr.EstVxWorld * curr.EstVxWorld + curr.EstVyWorld * curr.EstVyWorld);
            bool linSaturated = prevSpeed >= 0.95 * prior.MaxLinearSpeedMps || currSpeed >= 0.95 * prior.MaxLinearSpeedMps;

            double axBody = (vxCurrBody - vxPrevBody) / dt;
            double fx = curr.AppliedForceBodyX;

            if (allowSurgeIdentification && !linSaturated && double.IsFinite(axBody) && double.IsFinite(fx) &&
                (Math.Abs(fx) > 0.05 || Math.Abs(vxPrevBody) > 0.02))
            {
                surgeRows.Add((fx, -vxPrevBody, -Math.Abs(vxPrevBody) * vxPrevBody, axBody));
            }

            // Yaw angular acceleration (rad/s^2) from fused yaw rate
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

        // Prior parameters
        double priorInvM = 1.0 / prior.MassKg;
        double priorDxOverM = prior.LinearDragBody.X / prior.MassKg;
        double priorQxOverM = prior.QuadraticDragBody.X / prior.MassKg;
        double priorInvIz = 1.0 / prior.Inertia.Z;
        double priorDzOverIz = prior.AngularLinearDragBody.Z / prior.Inertia.Z;
        double priorQzOverIz = prior.AngularQuadraticDragBody.Z / prior.Inertia.Z;

        double priorQxStd = Math.Max(0.05, 0.50 * priorQxOverM);
        double priorQzStd = Math.Max(0.05, 0.50 * priorQzOverIz);

        var (sTheta, sStd, surgeRms) = SolveBayesian3x3(
            surgeRows,
            new[] { priorInvM, priorDxOverM, priorQxOverM },
            new[] { prior.SurgeInverseMassStd, prior.SurgeDragOverMassStd, priorQxStd },
            measurementNoiseStd: 0.025);

        var (yTheta, yStd, yawRms) = SolveBayesian3x3(
            yawRows,
            new[] { priorInvIz, priorDzOverIz, priorQzOverIz },
            new[] { prior.YawInverseInertiaStd, prior.YawDragOverInertiaStd, priorQzStd },
            measurementNoiseStd: 0.020);

        // Enforce physically bounded estimates (never negative/NaN mass, inertia, or drag!)
        double learnedMass = surgeRows.Count >= 4 && sTheta[0] > 1e-4
            ? Math.Clamp(1.0 / sTheta[0], prior.MassKg * 0.25, prior.MassKg * 4.0)
            : prior.MassKg;
        double learnedDragX = surgeRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[1]) * learnedMass, prior.LinearDragBody.X * 0.1, prior.LinearDragBody.X * 10.0)
            : prior.LinearDragBody.X;
        double learnedQuadDragX = surgeRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, sTheta[2]) * learnedMass, prior.QuadraticDragBody.X * 0.1, prior.QuadraticDragBody.X * 10.0)
            : prior.QuadraticDragBody.X;

        double learnedIz = yawRows.Count >= 4 && yTheta[0] > 1e-4
            ? Math.Clamp(1.0 / yTheta[0], prior.Inertia.Z * 0.25, prior.Inertia.Z * 4.0)
            : prior.Inertia.Z;
        double learnedAngDragZ = yawRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, yTheta[1]) * learnedIz, prior.AngularLinearDragBody.Z * 0.1, prior.AngularLinearDragBody.Z * 10.0)
            : prior.AngularLinearDragBody.Z;
        double learnedAngQuadDragZ = yawRows.Count >= 4
            ? Math.Clamp(Math.Max(0.0, yTheta[2]) * learnedIz, prior.AngularQuadraticDragBody.Z * 0.1, prior.AngularQuadraticDragBody.Z * 10.0)
            : prior.AngularQuadraticDragBody.Z;

        // Normalized posterior uncertainty ratio relative to initial prior stds
        double ratioSurgeM = sStd[0] / Math.Max(1e-12, prior.SurgeInverseMassStd);
        double ratioSurgeD = sStd[1] / Math.Max(1e-12, prior.SurgeDragOverMassStd);
        double ratioYawI = yStd[0] / Math.Max(1e-12, prior.YawInverseInertiaStd);
        double ratioYawD = yStd[1] / Math.Max(1e-12, prior.YawDragOverInertiaStd);
        double postUncIndex = allowSurgeIdentification
            ? 0.25 * (ratioSurgeM + ratioSurgeD + ratioYawI + ratioYawD)
            : 0.50 * (ratioYawI + ratioYawD);

        double combinedRms = (surgeRows.Count > 0 && yawRows.Count > 0)
            ? 0.5 * (surgeRms + yawRms)
            : (surgeRows.Count > 0 ? surgeRms : yawRms);

        return prior with
        {
            ModelLabel = outputLabel,
            MassKg = learnedMass,
            Inertia = new Vec3(prior.Inertia.X, prior.Inertia.Y, learnedIz),
            LinearDragBody = new Vec3(learnedDragX, prior.LinearDragBody.Y, prior.LinearDragBody.Z),
            QuadraticDragBody = new Vec3(learnedQuadDragX, prior.QuadraticDragBody.Y, prior.QuadraticDragBody.Z),
            AngularLinearDragBody = new Vec3(prior.AngularLinearDragBody.X, prior.AngularLinearDragBody.Y, learnedAngDragZ),
            AngularQuadraticDragBody = new Vec3(prior.AngularQuadraticDragBody.X, prior.AngularQuadraticDragBody.Y, learnedAngQuadDragZ),
            SurgeInverseMassStd = sStd[0],
            SurgeDragOverMassStd = sStd[1],
            YawInverseInertiaStd = yStd[0],
            YawDragOverInertiaStd = yStd[1],
            PosteriorUncertaintyIndex = postUncIndex,
            SurgeExcitationSamples = surgeRows.Count,
            YawExcitationSamples = yawRows.Count,
            IdentificationResidualRms = combinedRms
        };
    }

    /// <summary>
    /// Rolls out a candidate dynamics model open-loop over an UNSEEN held-out mission trace using ONLY
    /// the initial estimated state and the applied virtual actuator wrenches, then measures genuine RMSE
    /// against the held-out observed trajectory.
    /// </summary>
    public HeldOutTrajectoryMetrics EvaluateHeldOutPrediction(
        DynamicsModelParameters model,
        IReadOnlyList<SystemIdObservationSample> heldOutTrace,
        bool isSurfaceWaterMedium = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(heldOutTrace);

        var valid = heldOutTrace.Where(s => !double.IsNaN(s.EstX) && !double.IsNaN(s.EstYawDeg)).ToList();
        if (valid.Count < 3)
        {
            return new HeldOutTrajectoryMetrics(model.ModelLabel, valid.Count, double.NaN, double.NaN, double.NaN, 0.0, 0.0);
        }

        var first = valid[0];
        var simState = new VehicleState(
            Position: new Vec3(first.EstX, first.EstY, first.EstZ),
            LinearVelocity: new Vec3(
                double.IsFinite(first.EstVxWorld) ? first.EstVxWorld : 0.0,
                double.IsFinite(first.EstVyWorld) ? first.EstVyWorld : 0.0,
                double.IsFinite(first.EstVzWorld) ? first.EstVzWorld : 0.0),
            Orientation: new Orientation(0.0, 0.0, first.EstYawDeg),
            AngularVelocity: new Vec3(0.0, 0.0, double.IsFinite(first.EstYawRateDegPerSec) ? first.EstYawRateDegPerSec : 0.0),
            LinearForce: Vec3.Zero,
            AngularTorque: Vec3.Zero);

        double sumPosSq = 0.0;
        double sumVelSq = 0.0;
        double sumYawSq = 0.0;
        double totalEnergyWh = valid.Sum(s => s.StepEnergyWh);
        int evaluated = 0;

        for (int i = 1; i < valid.Count; i++)
        {
            var prev = valid[i - 1];
            var obs = valid[i];
            double dt = obs.SimTimeSec - prev.SimTimeSec;
            if (!double.IsFinite(dt) || dt <= 1e-4) continue;

            var fBody = isSurfaceWaterMedium
                ? new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, 0.0)
                : new Vec3(obs.AppliedForceBodyX, obs.AppliedForceBodyY, obs.AppliedForceBodyZ);
            var tBody = new Vec3(0.0, 0.0, obs.AppliedTorqueBodyZ);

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

            double dx = simState.Position.X - obs.EstX;
            double dy = simState.Position.Y - obs.EstY;
            double dz = isSurfaceWaterMedium ? 0.0 : (simState.Position.Z - obs.EstZ);
            sumPosSq += dx * dx + dy * dy + dz * dz;

            double dvx = simState.LinearVelocity.X - (double.IsFinite(obs.EstVxWorld) ? obs.EstVxWorld : 0.0);
            double dvy = simState.LinearVelocity.Y - (double.IsFinite(obs.EstVyWorld) ? obs.EstVyWorld : 0.0);
            sumVelSq += dvx * dvx + dvy * dvy;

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
