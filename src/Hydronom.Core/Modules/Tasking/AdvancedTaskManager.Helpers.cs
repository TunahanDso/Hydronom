using System;
using System.Diagnostics;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules
{
    public partial class AdvancedTaskManager
    {
        /*
         * Bu dosyanın görevi:
         * - Task Manager iç durumunu sıfırlamak
         * - Görev ilerleme mesafelerini hesaplamak
         * - Varış eşiğini hesaplamak
         * - Monotonic clock ölçümü yapmak
         * - Güvenli numeric sanitize / clamp helper'ları sağlamak
         * - TaskDefinition tabanlı yapısal görev semantiği okumak
         *
         * Bu dosyanın görevi değildir:
         * - Heading üretmek
         * - Force / torque üretmek
         * - Obstacle avoidance yapmak
         * - Planner yerine rota seçmek
         * - Controller hedefi üretmek
         * - Görev adından davranış tahmin etmek
         */

        private void ResetInternalState(bool clearLastIdentity)
        {
            _currentIndex = 0;

            _taskStartTicks = null;
            _waypointArriveTicks = null;
            _lastProgressDist = null;
            _lastProgressTicks = null;
            _waypointStartDistance = null;
            _obstacleSinceTicks = null;
            _previousPosition = null;

            _completedWaypointCount = 0;

            LastStatusReason = null;

            if (clearLastIdentity)
            {
                _lastTaskName = null;
                _lastTarget = null;
            }
        }

        private void ResetProgressTracking()
        {
            _lastProgressDist = null;
            _lastProgressTicks = null;
            _waypointStartDistance = null;
            _previousPosition = null;
            // The route to the last point says nothing about the next one.
            _plannedWayM = null;
            _plannedRouteRevision = -1;
        }

        private double EstimateCurrentDistance(VehicleState? state)
        {
            if (state is null)
                return 0.0;

            if (!HasRunnableRoute())
                return 0.0;

            if (!IsValidRouteIndex(_currentIndex))
                return 0.0;

            return CurrentTask is { } task ? CheckArrival(task, _currentIndex, state.Value).ErrorM : 0.0;
        }

        private double EstimateFinalDistance(VehicleState? state)
        {
            if (state is null)
                return 0.0;

            if (!HasRunnableRoute())
                return 0.0;

            return CurrentTask is { } task ? CheckArrival(task, _routePoints.Count - 1, state.Value).ErrorM : 0.0;
        }

        private bool HasRunnableRoute()
        {
            return _routePoints.Count > 0;
        }

        private bool IsValidRouteIndex(int index)
        {
            return index >= 0 && index < _routePoints.Count;
        }

        private int ClampRouteIndex(int index)
        {
            if (_routePoints.Count == 0)
                return 0;

            return Math.Clamp(index, 0, _routePoints.Count - 1);
        }

        /// <summary>Tolerance of the task. A task that keeps the default uses Task:ArriveThresholdM. Nothing widens it.</summary>
        private double ArrivalToleranceM(TaskDefinition? task)
        {
            double tolerance = task?.Normalize().Completion.AcceptanceRadiusM ?? _arriveThresholdM;
            return tolerance == TaskCompletionCriteria.Default.AcceptanceRadiusM ? _arriveThresholdM : tolerance;
        }

        private ArrivalKind ResolveArrivalKind(TaskDefinition task, int index)
        {
            bool isLast = index == _routePoints.Count - 1;
            if (GetRequiredWaypointWaitSeconds(task, isLast) > 0.0 || (isLast && ShouldHoldIndefinitelyOnFinal(task)))
                return ArrivalKind.HoldPosition;
            return !isLast || task.Loop || task.Completion.PassThroughFinalPoint ? ArrivalKind.FlyThrough : ArrivalKind.Arrive;
        }

        private ArrivalCheck CheckArrival(TaskDefinition task, int index, VehicleState state) =>
            ArrivalRule.Evaluate(task, ResolveArrivalKind(task, index), _routePoints[index], state,
                index == _currentIndex ? _previousPosition : null, ArrivalToleranceM(task), _arrivalVehicle);

        private static double ComputeSpeedMps(VehicleState? state)
        {
            if (state is null)
                return 0.0;

            var v = state.Value.Velocity;

            double vx = Safe(v.X);
            double vy = Safe(v.Y);
            double vz = Safe(v.Z);

            double speedSquared = vx * vx + vy * vy + vz * vz;
            if (!double.IsFinite(speedSquared) || speedSquared <= 0.0)
                return 0.0;

            double speed = Math.Sqrt(speedSquared);
            return double.IsFinite(speed) ? speed : 0.0;
        }

        private static bool IsStationKeepingTask(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return
                normalized.IsStationKeeping ||
                normalized.Kind is TaskKind.HoldStation or TaskKind.Wait or TaskKind.MaintainDepth ||
                normalized.Behavior.IsStationKeeping ||
                normalized.Completion.Mode == TaskCompletionMode.HoldDurationSatisfied;
        }

        private static bool IsRouteFreeTask(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return
                normalized.Target is null &&
                normalized.Waypoints.Count == 0 &&
                !RequiresRouteTarget(normalized);
        }

        private static bool RequiresRouteTarget(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return normalized.Kind is
                TaskKind.GoToWaypoint or
                TaskKind.FollowRoute or
                TaskKind.ReturnHome or
                TaskKind.HoldStation or
                TaskKind.Surface or
                TaskKind.DiveToDepth or
                TaskKind.MaintainDepth;
        }

        private static bool IsExternalTask(TaskDefinition? task)
        {
            if (task is null)
                return false;

            return task.Normalize().IsExternallyCompleted;
        }

        private static bool RequiresExternalCompletion(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return
                normalized.IsExternallyCompleted ||
                normalized.Completion.RequiresExternalAck;
        }

        private static bool IsGuardTask(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return
                normalized.IsGuardTask ||
                normalized.Behavior.IsGuardTask ||
                normalized.Priority is TaskPriority.SafetyCritical or TaskPriority.Emergency;
        }

        private static bool IsFleetTask(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return
                normalized.IsFleetTask ||
                normalized.Behavior.IsFleetTask ||
                normalized.Kind is
                    TaskKind.Rendezvous or
                    TaskKind.MaintainFormation or
                    TaskKind.CooperateWithFleet or
                    TaskKind.WaitForPartner or
                    TaskKind.RestoreFormation;
        }

        private static bool AllowsParallelExecution(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return normalized.AllowsParallelExecution;
        }

        private static bool CanGenerateSubtasks(TaskDefinition? task)
        {
            if (task is null)
                return false;

            var normalized = task.Normalize();

            return normalized.CanGenerateSubtasks;
        }

        private static Vec3 SanitizeVec(Vec3 v)
        {
            return new Vec3(
                Safe(v.X),
                Safe(v.Y),
                Safe(v.Z)
            );
        }

        private static string SafeReason(string? reason, string fallback)
        {
            if (string.IsNullOrWhiteSpace(reason))
                return string.IsNullOrWhiteSpace(fallback)
                    ? "TASK_MANAGER"
                    : fallback.Trim();

            return reason.Trim();
        }

        private static string SafeTaskName(TaskDefinition? task)
        {
            if (task is null)
                return "NO_TASK";

            return string.IsNullOrWhiteSpace(task.Name)
                ? task.Kind.ToString()
                : task.Name.Trim();
        }

        private long NowTicks() => _clockTicks();

        private static double ElapsedSeconds(long startTicks, long nowTicks)
        {
            if (startTicks <= 0 || nowTicks <= startTicks)
                return 0.0;

            double elapsed = (nowTicks - startTicks) / (double)Stopwatch.Frequency;
            return double.IsFinite(elapsed) && elapsed >= 0.0 ? elapsed : 0.0;
        }

        private static double Safe(double value)
        {
            return double.IsFinite(value) ? value : 0.0;
        }

        private static double SafeNonNegative(double value, double fallback)
        {
            if (!double.IsFinite(value))
                return Math.Max(0.0, fallback);

            return Math.Max(0.0, value);
        }

        private static double ClampPositive(double value, double fallback, double min)
        {
            double safeMin = double.IsFinite(min) && min > 0.0 ? min : 0.000001;

            if (!double.IsFinite(value))
                return Math.Max(safeMin, fallback);

            return Math.Max(safeMin, value);
        }

        private static double ClampNonNegative(double value, double fallback)
        {
            if (!double.IsFinite(value))
                return Math.Max(0.0, fallback);

            return Math.Max(0.0, value);
        }

        private static double Clamp01(double value)
        {
            if (!double.IsFinite(value))
                return 0.0;

            return Math.Clamp(value, 0.0, 1.0);
        }

        private static double SafePercent(double numerator, double denominator)
        {
            if (!double.IsFinite(numerator) ||
                !double.IsFinite(denominator) ||
                denominator <= 0.0)
            {
                return 0.0;
            }

            return Clamp01(numerator / denominator);
        }
    }
}