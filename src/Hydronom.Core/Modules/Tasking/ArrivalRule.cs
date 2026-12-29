using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules
{
    /// <summary>What a route point asks of the vehicle.</summary>
    public enum ArrivalKind
    {
        /// <summary>Pass within the tolerance at any speed. Used for points that the route goes on from.</summary>
        FlyThrough = 0,
        /// <summary>Be within the tolerance and slow enough to stay there. Used for the point that ends a task.</summary>
        Arrive = 1,
        /// <summary>Arrive, then stay within the tolerance for the required time.</summary>
        HoldPosition = 2
    }

    /// <summary>Physical facts of the vehicle that the rule needs. They come from the capability evaluation, never from a name.</summary>
    /// <param name="CanStop">False for a vehicle that only the wind drives: no speed limit applies to it.</param>
    /// <param name="ControlsVertical">False for a surface or ground vehicle: its height does not count.</param>
    public sealed record ArrivalVehicle(bool CanStop = true, bool ControlsVertical = true)
    {
        public static ArrivalVehicle Default { get; } = new();
    }

    /// <param name="ErrorM">Distance on the axes that the task uses.</param>
    /// <param name="VerticalErrorM">Only when the task judges the height with a tolerance of its own.</param>
    /// <param name="SpeedLimitMps">Null when the rule sets no speed limit.</param>
    public readonly record struct ArrivalCheck(ArrivalKind Kind, double ErrorM, double ToleranceM, double? VerticalErrorM, double? VerticalToleranceM,
        double? HeadingErrorDeg, double SpeedMps, double? SpeedLimitMps, bool WithinTolerance)
    {
        public bool SlowEnough => SpeedLimitMps is not { } limit || SpeedMps <= limit;
        public bool Satisfied => WithinTolerance && SlowEnough;
    }

    /// <summary>
    /// The one arrival rule of the production autonomy (docs/autonomy/ARRIVAL_RULE.md). Every execution path uses it through the task manager.
    /// <list type="bullet">
    /// <item>The tolerance is the acceptance radius of the task, exactly as given. It is never widened, neither by speed nor by a lower bound.</item>
    /// <item>A depth task judges the height alone. A vehicle without vertical control is judged in the plane. Everything else is judged in space.</item>
    /// <item>Arrive and HoldPosition also need a speed that keeps the vehicle inside the tolerance: tolerance / 1.5 s, between 0.1 and 0.5 m/s.</item>
    /// </list>
    /// </summary>
    public static class ArrivalRule
    {
        public const double SettleHorizonSeconds = 1.5;
        public const double MinSpeedLimitMps = 0.1;
        public const double MaxSpeedLimitMps = 0.5;
        public const double HeadingToleranceDeg = 10.0;

        public static double SpeedLimitMps(double toleranceM) =>
            Math.Clamp(toleranceM / SettleHorizonSeconds, MinSpeedLimitMps, MaxSpeedLimitMps);

        public static bool IsVerticalOnly(TaskDefinition task) =>
            task.Kind is TaskKind.DiveToDepth or TaskKind.MaintainDepth or TaskKind.Surface or TaskKind.HoldHeading ||
            task.Completion.Mode is TaskCompletionMode.DepthReached or TaskCompletionMode.Surfaced;

        /// <param name="previousPosition">Position of the previous evaluation for the same point. A fast vehicle can cross the tolerance between two of them.</param>
        public static ArrivalCheck Evaluate(TaskDefinition task, ArrivalKind kind, Vec3 target, VehicleState state, Vec3? previousPosition,
            double toleranceM, ArrivalVehicle vehicle)
        {
            ArgumentNullException.ThrowIfNull(task);
            ArgumentNullException.ThrowIfNull(vehicle);
            bool verticalOnly = IsVerticalOnly(task);
            double? verticalTolerance = !verticalOnly && vehicle.ControlsVertical ? task.Spatial.DepthToleranceM : null;
            bool useZ = (verticalOnly || verticalTolerance is null) && vehicle.ControlsVertical, useXy = !verticalOnly;

            Vec3 Error(Vec3 p) => new(useXy ? target.X - p.X : 0.0, useXy ? target.Y - p.Y : 0.0, useZ ? target.Z - p.Z : 0.0);
            var now = Error(state.Position);
            double error = Length(now);
            double nearest = kind == ArrivalKind.FlyThrough && previousPosition is { } before ? NearestToOrigin(Error(before), now) : error;

            double? verticalError = verticalTolerance is null ? null : Math.Abs(target.Z - state.Position.Z);
            double? headingError = null;
            if (task.Kind == TaskKind.HoldHeading)
            {
                double wanted = Math.Atan2(target.Y - state.Position.Y, target.X - state.Position.X) * 180.0 / Math.PI;
                headingError = Math.Abs(Math.IEEERemainder(state.Orientation.YawDeg - wanted, 360.0));
            }

            bool within = double.IsFinite(nearest) && nearest <= toleranceM &&
                (verticalTolerance is not { } v || verticalError <= v) &&
                (headingError is not { } h || h <= HeadingToleranceDeg);
            var velocity = state.LinearVelocity;
            double speed = Length(new Vec3(useXy ? velocity.X : 0.0, useXy ? velocity.Y : 0.0, vehicle.ControlsVertical ? velocity.Z : 0.0));
            // An external owner judges the settling of its own objective.
            double? limit = kind == ArrivalKind.FlyThrough || !vehicle.CanStop || task.IsExternallyCompleted
                ? null : SpeedLimitMps(Math.Min(toleranceM, verticalTolerance ?? toleranceM));
            return new ArrivalCheck(kind, error, toleranceM, verticalError, verticalTolerance, headingError, speed, limit, within);
        }

        private static double NearestToOrigin(Vec3 a, Vec3 b)
        {
            var d = new Vec3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            double lengthSquared = d.X * d.X + d.Y * d.Y + d.Z * d.Z;
            double t = lengthSquared > 1e-12 ? Math.Clamp(-(a.X * d.X + a.Y * d.Y + a.Z * d.Z) / lengthSquared, 0.0, 1.0) : 1.0;
            return Length(new Vec3(a.X + t * d.X, a.Y + t * d.Y, a.Z + t * d.Z));
        }

        private static double Length(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    }
}
