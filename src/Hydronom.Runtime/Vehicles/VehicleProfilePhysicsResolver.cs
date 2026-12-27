using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.Runtime.Vehicles
{
    /// <summary>
    /// Aktif VehicleProfile'dan türetilmiş, doğrulanmış 6-DoF fizik parametre setidir.
    /// Platform adına göre sabit değer veya sessiz fallback içermez.
    /// </summary>
    public readonly record struct VehicleProfilePhysicsParameters(
        string ProfileId,
        string VehicleId,
        double MassKg,
        Vec3 Inertia,
        Vec3 LinearDragBody,
        Vec3 QuadraticDragBody,
        Vec3 AngularLinearDragBody,
        Vec3 AngularQuadraticDragBody,
        double MaxLinearSpeedMps,
        double MaxAngularSpeedDegPerSec)
    {
        /// <summary>
        /// Gövde eksenindeki kuvvet/moment ile VehicleState'i profilin gerçek fizik parametreleriyle ilerletir.
        /// </summary>
        public VehicleState IntegrateBodyWrench(
            VehicleState state,
            Vec3 forceBody,
            Vec3 torqueBody,
            double dtSeconds)
        {
            if (!state.IsFinite || !IsFinite(forceBody) || !IsFinite(torqueBody) ||
                !double.IsFinite(dtSeconds) || dtSeconds <= 0.0)
            {
                throw new InvalidOperationException("Invalid vehicle state, wrench, or time step for physics integration.");
            }

            var withForces = state.ClearForces() with
            {
                LinearForce = state.Orientation.BodyToWorld(forceBody),
                AngularTorque = torqueBody
            };

            return withForces.IntegrateMarine(
                dt: dtSeconds,
                mass: MassKg,
                inertia: Inertia,
                linearDragBody: LinearDragBody,
                quadraticDragBody: QuadraticDragBody,
                angularLinearDragBody: AngularLinearDragBody,
                angularQuadraticDragBody: AngularQuadraticDragBody,
                maxLinearSpeed: MaxLinearSpeedMps,
                maxAngularSpeedDeg: MaxAngularSpeedDegPerSec);
        }

        private static bool IsFinite(Vec3 v) =>
            double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    }

    /// <summary>
    /// VehicleProfile fiziksel ve simülasyon sözleşmelerini doğrudan Runtime fizik integratörüne bağlar.
    /// </summary>
    public static class VehicleProfilePhysicsResolver
    {
        public static VehicleProfilePhysicsParameters Resolve(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
            return Resolve(twin);
        }

        public static VehicleProfilePhysicsParameters Resolve(VehicleDigitalTwinView twin)
        {
            ArgumentNullException.ThrowIfNull(twin);

            var massKg = twin.MassKg;
            if (!double.IsFinite(massKg) || massKg <= 0.0)
                throw new InvalidOperationException(
                    $"VehicleProfile '{twin.ProfileId}' has invalid Physical.Mass.MassKg ({massKg}).");

            var inertia = twin.InertiaKgM2;
            if (!double.IsFinite(inertia.X) || inertia.X <= 0.0 ||
                !double.IsFinite(inertia.Y) || inertia.Y <= 0.0 ||
                !double.IsFinite(inertia.Z) || inertia.Z <= 0.0)
            {
                throw new InvalidOperationException(
                    $"VehicleProfile '{twin.ProfileId}' has invalid Physical.Mass.InertiaKgM2 ({inertia}). All inertia components must be finite and positive.");
            }

            var hydro = twin.Hydrodynamics;
            var sim = twin.Simulation;

            var useHydroDrag = hydro.Enabled && sim.EnableHydrodynamicDrag;
            var linearDrag = useHydroDrag ? hydro.LinearDrag : Vec3.Zero;
            var quadraticDrag = useHydroDrag ? hydro.QuadraticDrag : Vec3.Zero;
            var angularLinearDrag = useHydroDrag ? hydro.AngularLinearDrag : Vec3.Zero;
            var angularQuadraticDrag = useHydroDrag ? hydro.AngularQuadraticDrag : Vec3.Zero;

            ValidateNonNegativeVector(twin.ProfileId, "Physical.Hydrodynamics.LinearDrag", linearDrag);
            ValidateNonNegativeVector(twin.ProfileId, "Physical.Hydrodynamics.QuadraticDrag", quadraticDrag);
            ValidateNonNegativeVector(twin.ProfileId, "Physical.Hydrodynamics.AngularLinearDrag", angularLinearDrag);
            ValidateNonNegativeVector(twin.ProfileId, "Physical.Hydrodynamics.AngularQuadraticDrag", angularQuadraticDrag);

            var maxLinearSpeed = sim.MaxSimulationSpeedMps;
            if (!double.IsFinite(maxLinearSpeed) || maxLinearSpeed <= 0.0)
            {
                throw new InvalidOperationException(
                    $"VehicleProfile '{twin.ProfileId}' has invalid Simulation.MaxSimulationSpeedMps ({maxLinearSpeed}).");
            }

            var maxAngularSpeedDeg = sim.MaxSimulationAngularSpeedDegps;
            if (!double.IsFinite(maxAngularSpeedDeg) || maxAngularSpeedDeg <= 0.0)
            {
                throw new InvalidOperationException(
                    $"VehicleProfile '{twin.ProfileId}' has invalid Simulation.MaxSimulationAngularSpeedDegps ({maxAngularSpeedDeg}).");
            }

            return new VehicleProfilePhysicsParameters(
                ProfileId: twin.ProfileId.Trim(),
                VehicleId: twin.VehicleId.Trim(),
                MassKg: massKg,
                Inertia: inertia,
                LinearDragBody: linearDrag,
                QuadraticDragBody: quadraticDrag,
                AngularLinearDragBody: angularLinearDrag,
                AngularQuadraticDragBody: angularQuadraticDrag,
                MaxLinearSpeedMps: maxLinearSpeed,
                MaxAngularSpeedDegPerSec: maxAngularSpeedDeg);
        }

        private static void ValidateNonNegativeVector(string profileId, string fieldName, Vec3 v)
        {
            if (!double.IsFinite(v.X) || v.X < 0.0 ||
                !double.IsFinite(v.Y) || v.Y < 0.0 ||
                !double.IsFinite(v.Z) || v.Z < 0.0)
            {
                throw new InvalidOperationException(
                    $"VehicleProfile '{profileId}' has invalid {fieldName} ({v}). Components must be finite and non-negative.");
            }
        }
    }
}
