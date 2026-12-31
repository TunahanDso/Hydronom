using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Runtime.Sensors.Backends.Sim;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        private readonly SimSurroundings _surroundings = new(-100.0);
        private Vec3 _externalForceWorldN;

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
