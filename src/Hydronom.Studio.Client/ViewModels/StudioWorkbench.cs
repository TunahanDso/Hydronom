using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Editors;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

public sealed partial class StudioShellViewModel
{
    private bool _localHistory;
    private VehicleProfileWorkbenchEditor? _editor;
    private readonly SceneProjectionAdapter _projection = new();
    private readonly Queue<VizSceneDeltaV1> _history = new();
    public IReadOnlyCollection<VizSceneDeltaV1> History => _history;
    public IReadOnlyList<VizSceneDeltaV1> Replay { get; private set; } = [];

    public string EditVehicle(string action, string path, string mass, string destination)
    {
        if (action == "Open") _editor = VehicleProfileWorkbenchEditor.LoadFromDirectory(path);
        var editor = _editor ?? throw new InvalidOperationException("Open a vehicle package first");
        switch (action)
        {
            case "Mass": editor.SetMassKg(double.Parse(mass, CultureInfo.InvariantCulture)); break;
            case "Undo": editor.Undo(); break;
            case "Redo": editor.Redo(); break;
            case "Save":
                if (!Path.IsPathFullyQualified(destination) || Directory.Exists(destination))
                    throw new IOException("Choose a new absolute output directory");
                return JsonSerializer.Serialize(editor.SaveAtomically(destination));
        }
        return JsonSerializer.Serialize(new { editor.PackageDirectory, Changes = editor.ComputeDiffFromBaseline(), Errors = editor.ValidateCurrent() });
    }

    public IReadOnlyList<ScenarioWaypointDraft> PreviewPoints { get; private set; } = [];

    public CompiledMissionPreview PreviewRoute(string input, string radius)
    {
        var points = input.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select((line, index) =>
        {
            var xyz = line.Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            if (xyz.Length != 3 || !xyz.All(double.IsFinite)) throw new FormatException("Expected x,y,z in metres");
            return new ScenarioWaypointDraft($"wp-{index}", MissionWaypointKind.LocalRelativeWaypoint, xyz[0], xyz[1], xyz[2]);
        }).ToArray();
        PreviewPoints = points;
        return MissionScenarioPreviewCompiler.CompilePreview(
            new ScenarioMissionDraft("preview", "Studio", "classic", double.Parse(radius, CultureInfo.InvariantCulture), points, []),
            new VehicleMissionCapabilitiesSummary("local-planar-preview", false, false, false, false));
    }

    public VizSceneDeltaV1 ObserveSimulation(JsonElement root, DateTimeOffset now, VizSceneDomainV1 domain)
    {
        // A Gateway without a Runtime reports these members as null.
        if (new[] { "vehicleTelemetry", "runtimeSensorState", "lastVehicleTelemetryUtc" }.Any(name => root.GetProperty(name).ValueKind == JsonValueKind.Null))
            throw new InvalidDataException("Waiting for matching live SIL telemetry");
        var v = root.GetProperty("vehicleTelemetry");
        var s = root.GetProperty("runtimeSensorState");
        var time = root.GetProperty("lastVehicleTelemetryUtc").GetDateTimeOffset();
        string id = v.GetProperty("vehicleId").GetString()!;
        if (!root.GetProperty("runtimeConnected").GetBoolean() || (now-time).TotalSeconds is < 0 or > 5 ||
            !s.GetProperty("isSimulated").GetBoolean() || s.GetProperty("isReplay").GetBoolean() ||
            s.GetProperty("vehicleId").GetString() != id || string.IsNullOrWhiteSpace(id))
            throw new InvalidDataException("Waiting for matching live SIL telemetry");
        if (_localHistory) { _history.Clear(); _localHistory = false; }
        double Read(string name) => v.GetProperty(name).GetDouble();
        var node = new VizVehicleNodeV1(id, ActiveProfileId == MissingValueMarker ? "unresolved" : ActiveProfileId,
            Read("x"), Read("y"), Read("z"), Read("rollDeg"), Read("pitchDeg"), Read("yawDeg"), 0, true);
        if (_history.Count > 0 && (_history.Peek().Vehicles[0].VehicleId != id || _history.Peek().Domain != domain))
            _history.Clear();
        double t = time.ToUnixTimeMilliseconds() / 1000d;
        if (_history.Count > 0 && t <= _history.Last().SimTimeSeconds)
            throw new InvalidDataException("No newer telemetry");
        var frame = _projection.ProjectVehicles(1, t, domain, [node], true, 0, 0);
        if (_history.TryPeek(out var first))
            frame = frame with { LocalOriginX = first.LocalOriginX, LocalOriginY = first.LocalOriginY, LocalOriginZ = first.LocalOriginZ };
        if (_history.Count == 600) _history.Dequeue();
        _history.Enqueue(frame);
        return frame;
    }

    public SilRouteV1 PrepareSilRoute(string profile, string points, string fence)
    {
        var preview = PreviewRoute(points, fence);
        var route = new SilRouteV1(1, profile, double.Parse(fence, CultureInfo.InvariantCulture),
            PreviewPoints.Select(p => new Vector3SiV1(p.X, p.Y, p.Z)).ToArray());
        if (!preview.IsValid || !route.IsValid())
            throw new InvalidDataException("Use 1–256 planar waypoints with z=0 inside a positive radius.");
        return route;
    }

    public VizSceneDeltaV1 ObserveLocal(SilObservationV1 step, VizSceneDomainV1 domain)
    {
        if (step.Sequence == 1) { _history.Clear(); _localHistory = true; }
        var p = step.Position;
        var node = new VizVehicleNodeV1(step.VehicleId, step.ProfileId, p.X, p.Y, p.Z,
            step.RollDeg, step.PitchDeg, step.YawDeg, 0, true);
        var frame = _projection.ProjectVehicles(1, step.Seconds, domain, [node], true, 0, 0);
        if (_history.TryPeek(out var first))
            frame = frame with { LocalOriginX = first.LocalOriginX, LocalOriginY = first.LocalOriginY, LocalOriginZ = first.LocalOriginZ };
        if (_history.Count == 600) _history.Dequeue();
        _history.Enqueue(frame);
        return frame;
    }

    public void LoadReplay(string file)
    {
        if (new FileInfo(file).Length > 64 * 1024 * 1024) throw new IOException("Replay exceeds 64 MiB");
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var list = new List<VizSceneDeltaV1>();
        foreach (var line in File.ReadLines(file))
        {
            var f = JsonSerializer.Deserialize<VizSceneDeltaV1>(line, options);
            if (f == null || !f.IsValid() || !f.IsFullSnapshot || f.Vehicles.Count == 0 || f.AxisConvention != "ENU" ||
                list.Count > 0 && (f.Epoch != list[0].Epoch || f.Domain != list[0].Domain ||
                    f.Sequence <= list[^1].Sequence || f.SimTimeSeconds <= list[^1].SimTimeSeconds))
                throw new InvalidDataException($"Invalid scene at line {list.Count + 1}");
            list.Add(f);
        }
        if (list.Count < 2) throw new InvalidDataException("Need at least two snapshots");
        Replay = list;
    }
}
