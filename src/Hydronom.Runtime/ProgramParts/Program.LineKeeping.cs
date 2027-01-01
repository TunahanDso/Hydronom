using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Tasks;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        /// <summary>Four seconds at the speed of a road.</summary>
        private const double LineAheadM = 8;
        private (long Revision, Vec3 From)? _line;

        /// <summary>
        /// Wheels keep to the line of their way: a road and a bridge have edges, the open water has none. A way around an obstacle has another target and stays as it is.
        /// </summary>
        private ControlIntent KeepToTheLine(ControlIntent intent, RuntimeTaskSnapshot task, VehicleState estimate)
        {
            if (_activeVehicleContext.Profile?.Manifest.PlatformKind != VehiclePlatformKind.GroundVehicle || task.Task is not { Waypoints.Count: > 0 } way) return intent;
            if (_line is not { } line || line.Revision != task.Revision) _line = line = (task.Revision, estimate.Position);
            int next = task.WaypointIndex;
            if (intent.Kind != ControlIntentKind.Navigate || way.Spatial.Backwards || next < 0 || next >= way.Waypoints.Count) return intent;
            Vec3 to = way.Waypoints[next], from = next > 0 ? way.Waypoints[next - 1] : line.From;
            if (Math.Abs(intent.TargetPosition.X - to.X) + Math.Abs(intent.TargetPosition.Y - to.Y) > 0.1) return intent;
            return LineKeeping.HeadingDeg(from, to, estimate.Position, LineAheadM) is { } heading ? intent with { TargetHeadingDeg = heading } : intent;
        }
    }
}
