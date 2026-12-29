using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public static class ProfileCatalog
{
    public static IReadOnlyList<VehicleCapability> Load(string profilesRoot)
    {
        if (!Directory.Exists(profilesRoot))
            throw new DirectoryNotFoundException($"Profiles root not found: {profilesRoot}");

        var list = new List<VehicleCapability>();
        foreach (var dir in Directory.GetDirectories(profilesRoot).OrderBy(d => d, StringComparer.Ordinal))
        {
            var identityPath = Path.Combine(dir, "identity.json");
            var physicalPath = Path.Combine(dir, "physical.json");
            var sensorsPath = Path.Combine(dir, "sensors.json");
            var actuationPath = Path.Combine(dir, "actuation.json");
            if (!File.Exists(identityPath) || !File.Exists(physicalPath) || !File.Exists(actuationPath))
                continue;

            using var identity = JsonDocument.Parse(File.ReadAllText(identityPath));
            using var physical = JsonDocument.Parse(File.ReadAllText(physicalPath));
            using var actuation = JsonDocument.Parse(File.ReadAllText(actuationPath));
            JsonDocument? sensors = File.Exists(sensorsPath) ? JsonDocument.Parse(File.ReadAllText(sensorsPath)) : null;

            string profileId = identity.RootElement.GetProperty("profileId").GetString() ?? Path.GetFileName(dir);
            string vehicleId = identity.RootElement.TryGetProperty("vehicleId", out var vid) ? vid.GetString() ?? profileId : profileId;
            string platform = identity.RootElement.TryGetProperty("platformKind", out var pk) ? pk.GetString() ?? "" : "";
            double radius = physical.RootElement.TryGetProperty("collisionRadiusM", out var cr) ? cr.GetDouble() : 0.5;

            bool gps = false, lidar = false, depth = false;
            if (sensors is not null && sensors.RootElement.TryGetProperty("sensors", out var sensorArr))
            {
                foreach (var s in sensorArr.EnumerateArray())
                {
                    bool enabled = !s.TryGetProperty("isEnabled", out var en) || en.GetBoolean();
                    if (!enabled) continue;
                    string kind = s.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
                    if (kind is "Gps" or "Gnss" or "RtkGps") gps = true;
                    if (kind is "Lidar" or "Sonar" or "ImagingSonar") lidar = true;
                    if (kind is "DepthSensor" or "PressureSensor") depth = true;
                }
            }

            bool vertical = false, horizontal = false, reverse = false, sail = false, rudder = false;
            if (actuation.RootElement.TryGetProperty("hasRudder", out var hr) && hr.GetBoolean())
                rudder = true;
            if (actuation.RootElement.TryGetProperty("thrusters", out var thrusters))
            {
                foreach (var t in thrusters.EnumerateArray())
                {
                    bool enabled = !t.TryGetProperty("isEnabled", out var en) || en.GetBoolean();
                    if (!enabled) continue;
                    string kind = t.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
                    if (kind is "Rudder" or "Servo" or "Sail") sail = sail || kind is "Servo" or "Sail" || rudder;
                    if (kind == "Rudder") rudder = true;
                    double dx = 0, dy = 0, dz = 0;
                    if (t.TryGetProperty("direction", out var direction))
                    {
                        dx = direction.TryGetProperty("x", out var x) ? x.GetDouble() : 0;
                        dy = direction.TryGetProperty("y", out var y) ? y.GetDouble() : 0;
                        dz = direction.TryGetProperty("z", out var z) ? z.GetDouble() : 0;
                    }
                    if (Math.Abs(dz) >= 0.50) vertical = true;
                    if (Math.Abs(dx) >= 0.35 || Math.Abs(dy) >= 0.35) horizontal = true;
                    if (kind is "Wheel") horizontal = true;
                    bool canRev = t.TryGetProperty("canReverse", out var crv) && crv.GetBoolean();
                    double maxRev = t.TryGetProperty("maxReverseThrustN", out var mr) ? mr.GetDouble() : 0;
                    if (canRev && maxRev > 0) reverse = true;
                }
            }

            bool isSail = sail || rudder && platform.Contains("Surface", StringComparison.OrdinalIgnoreCase) && !horizontal;
            if (profileId.Contains("sailboat", StringComparison.OrdinalIgnoreCase))
                isSail = true;
            bool isAerial = platform.Contains("Aerial", StringComparison.OrdinalIgnoreCase);
            bool isGround = platform.Contains("Ground", StringComparison.OrdinalIgnoreCase);
            bool isWater = platform.Contains("Surface", StringComparison.OrdinalIgnoreCase)
                || platform.Contains("Underwater", StringComparison.OrdinalIgnoreCase)
                || platform.Contains("MiniRov", StringComparison.OrdinalIgnoreCase)
                || isSail;
            bool canStop = !isSail;
            if (isSail) horizontal = true;

            var cap = new VehicleCapability
            {
                ProfileId = profileId,
                VehicleId = vehicleId,
                PlatformKind = platform,
                FamilyName = FamilyName(profileId, platform),
                CollisionRadiusM = radius,
                HasGps = gps,
                HasLidar = lidar,
                HasDepth = depth,
                HasVertical = vertical,
                HasHorizontal = horizontal,
                CanReverse = reverse,
                CanStop = canStop,
                IsWater = isWater,
                IsAerial = isAerial,
                IsGround = isGround,
                IsSail = isSail
            };
            if (cap.HasHorizontal) cap.Capabilities.Add("horizontal_navigation");
            if (cap.HasGps) cap.Capabilities.Add("gps");
            if (cap.HasVertical) cap.Capabilities.Add("vertical");
            if (cap.HasLidar) cap.Capabilities.Add("lidar");
            if (cap.HasDepth) cap.Capabilities.Add("depth");
            if (cap.CanReverse) cap.Capabilities.Add("can_reverse");
            if (cap.CanStop) cap.Capabilities.Add("can_stop");
            if (cap.IsWater) cap.Capabilities.Add("water");
            if (cap.IsAerial) cap.Capabilities.Add("aerial");
            if (cap.IsGround) cap.Capabilities.Add("ground");
            if (cap.IsSail) cap.Capabilities.Add("sail");
            list.Add(cap);
            sensors?.Dispose();
        }

        if (list.Count == 0)
            throw new InvalidOperationException($"No vehicle profiles loaded from {profilesRoot}");
        return list;
    }

    private static string FamilyName(string profileId, string platform)
    {
        if (profileId.Contains("mavera", StringComparison.OrdinalIgnoreCase)) return "Mavera";
        if (profileId.Contains("arazi", StringComparison.OrdinalIgnoreCase)) return "Arazi";
        if (profileId.Contains("demirag", StringComparison.OrdinalIgnoreCase)) return "Demirag";
        if (profileId.Contains("uuv", StringComparison.OrdinalIgnoreCase)) return "Derun";
        if (profileId.Contains("mini_rov", StringComparison.OrdinalIgnoreCase)) return "MiniRov";
        if (profileId.Contains("sailboat", StringComparison.OrdinalIgnoreCase) || profileId.Contains("yelkin", StringComparison.OrdinalIgnoreCase)) return "Yelkin";
        if (profileId.Contains("quad", StringComparison.OrdinalIgnoreCase)) return "Quadrotor";
        if (profileId.Contains("surface_mk1", StringComparison.OrdinalIgnoreCase)) return "SurfaceMk1";
        return string.IsNullOrWhiteSpace(platform) ? profileId : platform;
    }
}
