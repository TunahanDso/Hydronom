using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Runtime.Sensors.Backends.Sim;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        private readonly SimSurroundings _surroundings = new(-100.0);
        private Vec3 _externalForceWorldN;

        /// <summary>
        /// A submerged body turns until its center of buoyancy is above its center of mass. Off unless the host asks for it, because the earlier
        /// scenarios were accepted without it. Without it nothing takes away a roll that a disturbance has left.
        /// </summary>
        private Vec3 HydrostaticRightingBodyNm()
        {
            if (!_activeVehicleContext.IsUnderwater || !ReadBool(_config, "Simulation:HydrostaticRighting", false) || _activeVehicleContext.Profile?.Physical is not { Buoyancy: { Enabled: true } b } physical) return Vec3.Zero;
            var arm = b.CenterOfBuoyancyM - physical.Mass.CenterOfMassM;
            var f = _state.Orientation.WorldToBody(new Vec3(0, 0, b.FluidDensityKgM3 * b.DisplacedVolumeM3 * _world.GravityMps2));
            return new Vec3(arm.Y * f.Z - arm.Z * f.Y, arm.Z * f.X - arm.X * f.Z, arm.X * f.Y - arm.Y * f.X);
        }


        /// <summary>Height of the bottom under this vehicle, given by the shared world. Only the simulated DVL reads it, never a decision.</summary>
        public double SimulatedSeabedZ { get => _surroundings.SeabedZ; set => _surroundings.SeabedZ = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)); }

        /// <inheritdoc cref="SimSurroundings"/>
        public SimSurroundings SimulatedSurroundings => _surroundings;

        /// <summary>Force of the shared world on the hull: wind load, waves, wake of another vehicle. It acts in the simulated physics only.</summary>
        public Vec3 ExternalForceWorldN
        {
            get => _externalForceWorldN;
            set => _externalForceWorldN = double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z)
                ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>Standard deviation of the horizontal position that bottom-track navigation gives itself. Null when the vehicle does not navigate that way.</summary>
        public double? DeadReckoningStdM => _runtimeTelemetryRuntime?.Estimator?.DeadReckoning is { HasPosition: true } d ? d.StdM : null;

        /// <summary>Hands a position from outside the vehicle to the estimator. It decides whether the fix fits its own uncertainty.</summary>
        public PositionFixResult ApplyExternalPositionFix(ExternalPositionFix fix) =>
            _runtimeTelemetryRuntime?.Estimator?.ApplyExternalFix(fix) ?? new(false, 0, 0, 0, "NO_ESTIMATOR");
    }
}
