using HydronomOps.Gateway.Contracts.Actuators;
using HydronomOps.Gateway.Contracts.Diagnostics;
using HydronomOps.Gateway.Contracts.Mission;
using HydronomOps.Gateway.Contracts.Sensors;
using HydronomOps.Gateway.Contracts.Vehicle;
using HydronomOps.Gateway.Contracts.World;
using HydronomOps.Gateway.Domain;

namespace HydronomOps.Gateway.Services.State;

/// <summary>
/// Gateway'in tuttuğu birleşik araç durumunu thread-safe şekilde yönetir.
/// </summary>
public sealed class GatewayStateStore : IGatewayStateStore
{
    private readonly object _lock = new();

    private readonly VehicleAggregateState _current = new()
    {
        VehicleId = "hydronom-main",
        StartedUtc = DateTime.UtcNow
    };

    public VehicleAggregateState GetCurrent()
    {
        lock (_lock)
        {
            return Clone(_current);
        }
    }

    public VehicleTelemetryDto? GetVehicleTelemetry()
    {
        lock (_lock)
        {
            if (_current.VehicleTelemetry is null)
            {
                return null;
            }

            return CloneVehicleTelemetry(_current.VehicleTelemetry);
        }
    }

    public void SetVehicleTelemetry(VehicleTelemetryDto telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        lock (_lock)
        {
            // Repeated external samples may indicate transport activity only.
            if (_current.VehicleTelemetry is { } previous &&
                string.Equals(previous.VehicleId, telemetry.VehicleId, StringComparison.OrdinalIgnoreCase) &&
                telemetry.TimestampUtc <= previous.TimestampUtc)
                return;
            _current.VehicleTelemetry = CloneVehicleTelemetry(telemetry);
            _current.LastVehicleTelemetryUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetMissionState(MissionStateDto missionState)
    {
        ArgumentNullException.ThrowIfNull(missionState);

        lock (_lock)
        {
            _current.MissionState = CloneMissionState(missionState);
            _current.LastMissionStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetWorldState(WorldStateDto worldState)
    {
        ArgumentNullException.ThrowIfNull(worldState);

        lock (_lock)
        {
            _current.WorldState = CloneWorldState(worldState);
            _current.LastWorldStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetSensorState(SensorStateDto sensorState)
    {
        ArgumentNullException.ThrowIfNull(sensorState);

        lock (_lock)
        {
            _current.SensorState = CloneSensorState(sensorState);
            _current.LastSensorStateSource = sensorState.Source;
            _current.LastSensorStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetRuntimeSensorState(SensorStateDto sensorState)
    {
        ArgumentNullException.ThrowIfNull(sensorState);

        lock (_lock)
        {
            var cloned = CloneSensorState(sensorState);

            _current.RuntimeSensorState = cloned;

            // Eski endpoint ve websocket akışı bozulmasın diye genel SensorState
            // ana runtime sensör özetiyle beslenir.
            // Twin/debug sensörler bu alanı ezmemelidir.
            _current.SensorState = CloneSensorState(cloned);

            _current.LastSensorStateSource = "runtime-telemetry-summary";
            _current.LastSensorStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetDebugSensorState(SensorStateDto sensorState)
    {
        ArgumentNullException.ThrowIfNull(sensorState);

        lock (_lock)
        {
            var cloned = CloneSensorState(sensorState);

            _current.DebugSensorState = cloned;
            _current.LastDebugSensorName = cloned.SensorName;
            _current.LastDebugSensorStateUtc = DateTime.UtcNow;

            // Bilerek _current.SensorState güncellenmiyor.
            // TwinImu/TwinGps gibi debug sensörler ana runtime sensor özetini ezmemeli.
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetActuatorState(ActuatorStateDto actuatorState)
    {
        ArgumentNullException.ThrowIfNull(actuatorState);

        lock (_lock)
        {
            _current.ActuatorState = CloneActuatorState(actuatorState);
            _current.LastActuatorStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetDiagnosticsState(DiagnosticsStateDto diagnosticsState)
    {
        ArgumentNullException.ThrowIfNull(diagnosticsState);

        lock (_lock)
        {
            _current.DiagnosticsState = CloneDiagnosticsState(diagnosticsState);
            _current.LastDiagnosticsStateUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void AddLog(GatewayLogDto log)
    {
        ArgumentNullException.ThrowIfNull(log);

        lock (_lock)
        {
            _current.Logs.Add(CloneGatewayLog(log));

            if (_current.Logs.Count > 200)
            {
                _current.Logs.RemoveAt(0);
            }

            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void TouchRuntimeMessage(string? rawLine = null)
    {
        lock (_lock)
        {
            _current.LastRuntimeIngressUtc = DateTime.UtcNow;
            _current.LastRawRuntimeLine = rawLine;
            _current.TotalMessagesReceived++;
            _current.RuntimeConnected = true;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetRuntimeConnected(bool isConnected)
    {
        lock (_lock)
        {
            _current.RuntimeConnected = isConnected;

            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetWebSocketClientCount(int count)
    {
        lock (_lock)
        {
            _current.WebSocketClientCount = count;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void IncrementBroadcastCount()
    {
        lock (_lock)
        {
            _current.TotalMessagesBroadcast++;
            _current.LastGatewayBroadcastUtc = DateTime.UtcNow;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public void SetLastError(string? error)
    {
        lock (_lock)
        {
            _current.LastError = error;
            _current.LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    private static VehicleAggregateState Clone(VehicleAggregateState source)
    {
        return new VehicleAggregateState
        {
            VehicleId = source.VehicleId,
            StartedUtc = source.StartedUtc,
            LastUpdatedUtc = source.LastUpdatedUtc,
            LastRuntimeIngressUtc = source.LastRuntimeIngressUtc,
            LastVehicleTelemetryUtc = source.LastVehicleTelemetryUtc,
            LastMissionStateUtc = source.LastMissionStateUtc,
            LastWorldStateUtc = source.LastWorldStateUtc,
            LastSensorStateUtc = source.LastSensorStateUtc,
            LastDebugSensorStateUtc = source.LastDebugSensorStateUtc,
            LastActuatorStateUtc = source.LastActuatorStateUtc,
            LastDiagnosticsStateUtc = source.LastDiagnosticsStateUtc,
            LastGatewayBroadcastUtc = source.LastGatewayBroadcastUtc,
            LastRawRuntimeLine = source.LastRawRuntimeLine,
            LastError = source.LastError,
            RuntimeConnected = source.RuntimeConnected,
            WebSocketClientCount = source.WebSocketClientCount,
            TotalMessagesReceived = source.TotalMessagesReceived,
            TotalMessagesBroadcast = source.TotalMessagesBroadcast,
            VehicleTelemetry = source.VehicleTelemetry is null ? null : CloneVehicleTelemetry(source.VehicleTelemetry),
            MissionState = source.MissionState is null ? null : CloneMissionState(source.MissionState),
            WorldState = source.WorldState is null ? null : CloneWorldState(source.WorldState),
            SensorState = source.SensorState is null ? null : CloneSensorState(source.SensorState),
            RuntimeSensorState = source.RuntimeSensorState is null ? null : CloneSensorState(source.RuntimeSensorState),
            DebugSensorState = source.DebugSensorState is null ? null : CloneSensorState(source.DebugSensorState),
            LastSensorStateSource = source.LastSensorStateSource,
            LastDebugSensorName = source.LastDebugSensorName,
            ActuatorState = source.ActuatorState is null ? null : CloneActuatorState(source.ActuatorState),
            DiagnosticsState = source.DiagnosticsState is null ? null : CloneDiagnosticsState(source.DiagnosticsState),
            Logs = source.Logs.Select(CloneGatewayLog).ToList()
        };
    }

    private static VehicleTelemetryDto CloneVehicleTelemetry(VehicleTelemetryDto source)
    {
        return new VehicleTelemetryDto
        {
            TimestampUtc = source.TimestampUtc,
            VehicleId = source.VehicleId,
            X = source.X,
            Y = source.Y,
            Z = source.Z,
            RollDeg = source.RollDeg,
            PitchDeg = source.PitchDeg,
            YawDeg = source.YawDeg,
            HeadingDeg = source.HeadingDeg,
            Vx = source.Vx,
            Vy = source.Vy,
            Vz = source.Vz,
            RollRateDeg = source.RollRateDeg,
            PitchRateDeg = source.PitchRateDeg,
            YawRateDeg = source.YawRateDeg,
            TargetX = source.TargetX,
            TargetY = source.TargetY,
            DistanceToGoalM = source.DistanceToGoalM,
            HeadingErrorDeg = source.HeadingErrorDeg,
            ObstacleAhead = source.ObstacleAhead,
            ObstacleCount = source.ObstacleCount,

            Obstacles = source.Obstacles is null
                ? new List<ObstacleDto>()
                : source.Obstacles.Select(CloneObstacle).ToList(),

            Landmarks = source.Landmarks is null
                ? new List<LandmarkDto>()
                : source.Landmarks.Select(CloneLandmark).ToList(),

            Metrics = source.Metrics is null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(source.Metrics),

            Fields = source.Fields is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(source.Fields),

            Freshness = source.Freshness
        };
    }

    private static ObstacleDto CloneObstacle(ObstacleDto source)
    {
        return new ObstacleDto
        {
            X = source.X,
            Y = source.Y,
            R = source.R
        };
    }

    private static LandmarkDto CloneLandmark(LandmarkDto source)
    {
        return new LandmarkDto
        {
            Id = source.Id,
            Type = source.Type,
            Shape = source.Shape,
            Points = source.Points is null
                ? new List<ObstaclePointDto>()
                : source.Points.Select(CloneObstaclePoint).ToList(),
            Style = source.Style,
            Metrics = source.Metrics is null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(source.Metrics),
            Fields = source.Fields is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(source.Fields)
        };
    }

    private static ObstaclePointDto CloneObstaclePoint(ObstaclePointDto source)
    {
        return new ObstaclePointDto
        {
            X = source.X,
            Y = source.Y
        };
    }

    private static MissionStateDto CloneMissionState(MissionStateDto source)
    {
        return new MissionStateDto
        {
            TimestampUtc = source.TimestampUtc,
            VehicleId = source.VehicleId,
            MissionId = source.MissionId,
            MissionName = source.MissionName,
            Status = source.Status,
            CurrentStepIndex = source.CurrentStepIndex,
            TotalStepCount = source.TotalStepCount,
            CurrentStepTitle = source.CurrentStepTitle,
            NextObjective = source.NextObjective,
            RemainingDistanceMeters = source.RemainingDistanceMeters,
            StartedAtUtc = source.StartedAtUtc,
            FinishedAtUtc = source.FinishedAtUtc,
            Warnings = source.Warnings is null
                ? new List<string>()
                : source.Warnings.ToList(),
            Freshness = source.Freshness
        };
    }

    private static WorldStateDto CloneWorldState(WorldStateDto source)
    {
        return new WorldStateDto
        {
            TimestampUtc = source.TimestampUtc,
            VehicleId = source.VehicleId,
            Source = source.Source,
            ScenarioId = source.ScenarioId,
            ScenarioName = source.ScenarioName,
            RunId = source.RunId,
            CurrentObjectiveId = source.CurrentObjectiveId,
            ActiveObjectiveTarget = source.ActiveObjectiveTarget is null
                ? null
                : CloneWorldTarget(source.ActiveObjectiveTarget),
            Route = source.Route is null
                ? new List<WorldRoutePointDto>()
                : source.Route.Select(CloneWorldRoutePoint).ToList(),
            Objects = source.Objects is null
                ? new List<WorldObjectDto>()
                : source.Objects.Select(CloneWorldObject).ToList(),
            Metrics = source.Metrics is null
                ? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, double>(source.Metrics, StringComparer.OrdinalIgnoreCase),
            Fields = source.Fields is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(source.Fields, StringComparer.OrdinalIgnoreCase),
            Freshness = source.Freshness
        };
    }

    private static WorldTargetDto CloneWorldTarget(WorldTargetDto source)
    {
        return new WorldTargetDto
        {
            X = source.X,
            Y = source.Y,
            Z = source.Z,
            ToleranceMeters = source.ToleranceMeters
        };
    }

    private static WorldRoutePointDto CloneWorldRoutePoint(WorldRoutePointDto source)
    {
        return new WorldRoutePointDto
        {
            Id = source.Id,
            Label = source.Label,
            ObjectiveId = source.ObjectiveId,
            Index = source.Index,
            Type = source.Type,
            X = source.X,
            Y = source.Y,
            Z = source.Z,
            ToleranceMeters = source.ToleranceMeters,
            Active = source.Active,
            Completed = source.Completed
        };
    }

    private static WorldObjectDto CloneWorldObject(WorldObjectDto source)
    {
        return new WorldObjectDto
        {
            Id = source.Id,
            Type = source.Type,
            Label = source.Label,
            ObjectiveId = source.ObjectiveId,
            Side = source.Side,
            X = source.X,
            Y = source.Y,
            Z = source.Z,
            Radius = source.Radius,
            Color = source.Color,
            Active = source.Active,
            Completed = source.Completed,
            Metrics = source.Metrics is null
                ? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, double>(source.Metrics, StringComparer.OrdinalIgnoreCase),
            Fields = source.Fields is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(source.Fields, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static SensorStateDto CloneSensorState(SensorStateDto source)
    {
        return new SensorStateDto
        {
            TimestampUtc = source.TimestampUtc,
            VehicleId = source.VehicleId,
            SensorName = source.SensorName,
            SensorType = source.SensorType,
            Source = source.Source,
            Backend = source.Backend,
            IsSimulated = source.IsSimulated,
            IsReplay = source.IsReplay,
            Provenance = source.Provenance,
            IsEnabled = source.IsEnabled,
            IsHealthy = source.IsHealthy,
            ConfiguredRateHz = source.ConfiguredRateHz,
            EffectiveRateHz = source.EffectiveRateHz,
            LastSampleUtc = source.LastSampleUtc,
            LastError = source.LastError,
            TemporalEvidence = source.TemporalEvidence is null ? null : CloneTemporalEvidence(source.TemporalEvidence),
            Metrics = source.Metrics is null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(source.Metrics),
            Fields = source.Fields is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(source.Fields),
            Freshness = source.Freshness
        };
    }

    private static FusionTemporalEvidenceDto CloneTemporalEvidence(FusionTemporalEvidenceDto source) => new()
    {
        Domain = source.Domain,
        EvaluatedUtc = source.EvaluatedUtc,
        CohortStartUtc = source.CohortStartUtc,
        CohortEndUtc = source.CohortEndUtc,
        OldestObservationUtc = source.OldestObservationUtc,
        HorizontalPosition = CloneComponentEvidence(source.HorizontalPosition),
        VerticalPosition = CloneComponentEvidence(source.VerticalPosition),
        Yaw = CloneComponentEvidence(source.Yaw),
        Roll = CloneComponentEvidence(source.Roll),
        Pitch = CloneComponentEvidence(source.Pitch),
        HorizontalVelocity = CloneComponentEvidence(source.HorizontalVelocity),
        VerticalVelocity = CloneComponentEvidence(source.VerticalVelocity),
        AngularVelocity = CloneComponentEvidence(source.AngularVelocity)
    };

    private static FusionComponentEvidenceDto CloneComponentEvidence(FusionComponentEvidenceDto source) => new()
    {
        Mode = source.Mode,
        Observation = source.Observation is null ? null : CloneObservation(source.Observation),
        PreviousObservation = source.PreviousObservation is null ? null : CloneObservation(source.PreviousObservation)
    };

    private static FusionObservationDto CloneObservation(FusionObservationDto source) => new()
    {
        SampleId = source.SampleId,
        SensorId = source.SensorId,
        SourceId = source.SourceId,
        DataKind = source.DataKind,
        CaptureUtc = source.CaptureUtc,
        TruthTraceId = source.TruthTraceId
    };

    private static ActuatorStateDto CloneActuatorState(ActuatorStateDto source)
    {
        return new ActuatorStateDto
        {
            TimestampUtc = source.TimestampUtc,
            VehicleId = source.VehicleId,
            ActuatorName = source.ActuatorName,
            ActuatorType = source.ActuatorType,
            IsEnabled = source.IsEnabled,
            IsHealthy = source.IsHealthy,
            Command = source.Command,
            RawCommand = source.RawCommand,
            Rpm = source.Rpm,
            CurrentMa = source.CurrentMa,
            Voltage = source.Voltage,
            TemperatureC = source.TemperatureC,
            LastError = source.LastError,
            Metrics = source.Metrics is null
                ? new Dictionary<string, double>()
                : new Dictionary<string, double>(source.Metrics),
            Fields = source.Fields is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(source.Fields),
            Freshness = source.Freshness
        };
    }

    private static DiagnosticsStateDto CloneDiagnosticsState(DiagnosticsStateDto source)
    {
        return new DiagnosticsStateDto
        {
            TimestampUtc = source.TimestampUtc,
            GatewayStatus = source.GatewayStatus,
            RuntimeConnected = source.RuntimeConnected,
            HasWebSocketClients = source.HasWebSocketClients,
            ConnectedWebSocketClients = source.ConnectedWebSocketClients,
            LastRuntimeMessageUtc = source.LastRuntimeMessageUtc,
            RuntimeFreshness = source.RuntimeFreshness,
            LastError = source.LastError,
            LastErrorUtc = source.LastErrorUtc,
            IngressMessageCount = source.IngressMessageCount,
            BroadcastMessageCount = source.BroadcastMessageCount
        };
    }

    private static GatewayLogDto CloneGatewayLog(GatewayLogDto source)
    {
        return new GatewayLogDto
        {
            TimestampUtc = source.TimestampUtc,
            Level = source.Level,
            Category = source.Category,
            Message = source.Message,
            Detail = source.Detail
        };
    }
}