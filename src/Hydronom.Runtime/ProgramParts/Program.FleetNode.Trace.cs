using System.Reflection;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Hosting;

partial class Program
{
    private sealed partial class FleetBody
    {
        // Once a second, and at each change of the work. The control loop itself does nothing for it.
        private const int TraceEvery = 20;
        private static readonly FieldInfo[] LimitFields = [.. typeof(LimitFlags).GetFields().Where(f => f.FieldType == typeof(bool))];
        private string? _tracedWork;
        private (string Id, double AtS, double Speed, double Yaw, Vec3 At)? _traced;

        private FleetCausalTraceV1? Trace(RuntimeAutonomyStepResult r)
        {
            string work = $"{Agent.TaskId}/{Agent.TaskRevision}/{Agent.Activity}/{r.ControlMode}/{Agent.Emergency}";
            if (r.TickIndex - _traceTick < TraceEvery && work == _tracedWork) return null;
            (_tracedWork, _traceTick) = (work, r.TickIndex);
            static double R(double v, int d = 2) => double.IsFinite(v) ? Math.Round(v, d) : 0;
            static CausalWrenchV1 W(DecisionCommand c) => new(R(c.Fx), R(c.Fy), R(c.Fz), R(c.Tx), R(c.Ty), R(c.Tz));
            double? Second(DateTime? at) => at is { } t && t != default ? R(NowS - (NowUtc - t).TotalSeconds, 3) : null;
            var evidence = Store?.Current.TemporalEvidence;
            CausalObservationV1 Seen(string part, FusionComponentEvidence e) => new(part, e.Mode.ToString(), e.Observation?.SampleId, e.Observation?.SensorId, Second(e.Observation?.CaptureUtc));
            string id = $"{_config.VehicleId}:{r.TickIndex}";
            double speed = Math.Sqrt(Velocity.X * Velocity.X + Velocity.Y * Velocity.Y);
            var motion = _traced is { } p && HasEstimate ? new CausalMotionV1(p.Id, R(NowS - p.AtS), R(speed - p.Speed, 3), R(Math.IEEERemainder(YawDeg - p.Yaw, 360), 1), R((Position - p.At).Length)) : null;
            _traced = HasEstimate ? (id, NowS, speed, YawDeg, Position) : null;
            var intent = _host.LastConsumedIntent;
            var (state, rust) = (r.LastDecisionStateProvenance, r.ExternalHydRustResult);
            object flags = r.LimitReport.Flags;
            return new(id, r.TickIndex, R(NowS, 3),
                evidence is { } e ? [Seen("position", e.HorizontalPosition), Seen("velocity", e.HorizontalVelocity), Seen("heading", e.Yaw), Seen("turn", e.AngularVelocity)] : [],
                HasEstimate ? new(state?.EstimationRevision, Second(state?.StateTimestampUtc), R(Position.X), R(Position.Y), R(Position.Z), R(YawDeg, 1), R(speed), R(PositionStdM)) : null,
                new(Agent.Activity, Agent.Emergency, Agent.Foreseen is { } f ? $"{f.Id} in {f.InS:0} s at {f.DistanceM:0.0} m" : null, Agent.Foreseen?.Pace, Agent.TwinActs),
                new(Agent.TaskId, Agent.TaskRevision, LegName), new(r.ControlMode, Short(intent?.Reason), intent is null ? null : R(intent.TargetPosition.X), intent is null ? null : R(intent.TargetPosition.Y), R(intent?.DesiredForwardSpeedMps ?? 0)),
                W(r.LimitReport.Input), W(r.LimitReport.Output), [.. LimitFields.Where(f => (bool)f.GetValue(flags)!).Select(f => f.Name)],
                rust is null ? null : new(_host.ExternalHydRustCommandCount, rust.Succeeded, [.. ThrustsOf(r).Select(t => R(t))], rust.SaturatedMask, rust.UnreachableAxesMask, R(rust.StepElapsedNanoseconds / 1000.0, 1),
                    _host.DriveHealth is { } d ? [.. d.Shares.Select(x => R(x))] : null),
                new(R(r.ForceBody.X), R(r.ForceBody.Y), R(r.ForceBody.Z), R(r.TorqueBody.X), R(r.TorqueBody.Y), R(r.TorqueBody.Z)), motion);
        }

        private long _traceTick = long.MinValue / 2;
    }
}
