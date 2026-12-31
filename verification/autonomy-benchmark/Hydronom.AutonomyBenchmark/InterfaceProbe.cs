namespace Hydronom.AutonomyBenchmark;

public static class InterfaceProbe
{
    public static InterfaceSurface Probe(string checkoutRoot, string commitSha)
    {
        var surface = new InterfaceSurface
        {
            CheckoutRoot = checkoutRoot,
            CommitSha = commitSha
        };

        string silSession = Path.Combine(checkoutRoot, "src", "Hydronom.Runtime", "ProgramParts", "Program.SilSession.cs");
        string silText = File.Exists(silSession) ? File.ReadAllText(silSession) : "";
        string telemetry = Path.Combine(checkoutRoot, "src", "Hydronom.Runtime", "ProgramParts", "Program.RuntimeTelemetry.cs");
        string telemetryText = File.Exists(telemetry) ? File.ReadAllText(telemetry) : "";
        string gpsSensor = Path.Combine(checkoutRoot, "src", "Hydronom.Runtime", "Sensors", "Backends", "Sim", "SimGpsSensor.cs");
        string gpsText = File.Exists(gpsSensor) ? File.ReadAllText(gpsSensor) : "";
        string world = Path.Combine(checkoutRoot, "src", "Hydronom.Runtime", "Program.cs");
        string worldText = File.Exists(world) ? File.ReadAllText(world) : "";
        string worldOptions = Path.Combine(checkoutRoot, "src", "Hydronom.Runtime", "ProgramParts", "Program.WorldOptions.cs");
        string worldOptionsText = File.Exists(worldOptions) ? File.ReadAllText(worldOptions) : "";

        void Support(string key, bool ok, string missing)
        {
            surface.Supported[key] = ok;
            if (!ok) surface.Missing[key] = missing;
        }

        Support("sil_session", silText.Contains("--sil-session") || File.Exists(silSession),
            "Program.SilSession.cs / --sil-session is missing in the target checkout.");
        Support("static_obstacles", silText.Contains("ReadSilObstacles"),
            "SilSession:Obstacles reader is missing.");
        Support("waypoints", silText.Contains("ReadSilWaypoints"),
            "SilSession:Waypoints reader is missing.");
        Support("abort_at_tick", silText.Contains("AbortAtTick"),
            "SilSession:AbortAtTick is missing.");
        Support("station_hold", silText.Contains("StationHoldSeconds"),
            "SilSession:StationHoldSeconds is missing.");
        Support("energy_reserve", silText.Contains("InitialBatteryWh"),
            "SilSession:InitialBatteryWh is missing.");
        Support("variable_current", silText.Contains("CurrentOscillationAmpMps"),
            "SilSession:CurrentOscillationAmpMps is missing.");
        Support("crosswind", silText.Contains("WindNorthMps") || silText.Contains("WindOscillationAmpMps") || silText.Contains("CurrentEastMps"),
            "No wind or aerodynamic current override is readable from the SIL session.");
        Support("vertical_setpoint", silText.Contains("VerticalArrivalRadiusM"),
            "SIL session has no vertical arrival interface.");
        Support("world_visibility", worldOptionsText.Contains("World:VisibilityMeters") && worldText.Contains("ReadWorldOptions"),
            "World:VisibilityMeters is not loaded by the Runtime host.");
        Support("gps_static_loss", telemetryText.Contains("EnableGps") && telemetryText.Contains("SensorSource"),
            "VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:EnableGps is missing.");

        bool moving = silText.Contains("VelocityXMps") && silText.Contains("VelocityYMps") &&
            silText.Contains("UpsertDynamicSensorObstacle") && silText.Contains("obs.At(seconds)");
        Support("moving_obstacles", moving,
            "Program.SilSession.ReadSilObstacles does not read VelocityXMps/VelocityYMps, so moving obstacles stay static.");

        bool delayed = gpsText.Contains("Latency") || silText.Contains("PositionDelay") || silText.Contains("GpsDelay");
        Support("delayed_position", delayed,
            "SimGpsSensor latency / delayed position is not wired into --sil-session.");

        bool actuator = silText.Contains("ThrusterEfficiency") || silText.Contains("ActuatorDegradation") || silText.Contains("portScale");
        Support("actuator_degradation", actuator,
            "Per-thruster efficiency or asymmetry is not a --sil-session interface.");

        bool retarget = silText.Contains("Retarget") || silText.Contains("ReplaceWaypoint") || silText.Contains("MidMission");
        Support("mid_mission_retarget", retarget,
            "--sil-session has no mid-mission retarget command.");

        bool stale = moving && (silText.Contains("TrackAge") || silText.Contains("StaleObstacle") || silText.Contains("ObstacleObservationAge"));
        Support("stale_obstacle_tracks", stale,
            "Stale moving-obstacle tracks are not exposed by --sil-session.");

        return surface;
    }

    public static (bool Supported, string? Missing) Assess(ScenarioDefinition scenario, InterfaceSurface surface)
    {
        foreach (var iface in scenario.RequiredInterfaces)
        {
            if (!surface.Supported.TryGetValue(iface, out bool ok) || !ok)
            {
                string missing = surface.Missing.TryGetValue(iface, out var reason)
                    ? reason
                    : scenario.UnsupportedOnBase?.MissingInterface ?? $"Required interface '{iface}' is not available on this checkout.";
                return (false, missing);
            }
        }
        return (true, null);
    }
}
