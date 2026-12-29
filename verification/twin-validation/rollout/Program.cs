using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;

namespace Hydronom.TwinValidation.Rollout;

/// <summary>
/// Offline driver for the production PredictiveRolloutEngine.
/// Reads JSONL forecast requests and writes JSONL engine outcomes.
/// Does not command actuators and does not modify Runtime.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.Error.WriteLine("hydronom-twin-rollout --input requests.jsonl --output predictions.jsonl");
            return args.Length == 0 ? 2 : 0;
        }

        string? input = null;
        string? output = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--input" && i + 1 < args.Length) input = args[++i];
            else if (args[i] == "--output" && i + 1 < args.Length) output = args[++i];
        }

        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output))
        {
            Console.Error.WriteLine("Both --input and --output are required.");
            return 2;
        }

        var loader = new VehicleProfileJsonLoader();
        var profileCache = new Dictionary<string, VehicleProfile>(StringComparer.Ordinal);
        var engine = new PredictiveRolloutEngine();
        int ok = 0;
        int failed = 0;

        using var reader = new StreamReader(input);
        using var writer = new StreamWriter(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            ForecastRequest? req;
            try
            {
                req = JsonSerializer.Deserialize<ForecastRequest>(line, JsonOptions);
            }
            catch (Exception ex)
            {
                failed++;
                writer.WriteLine(JsonSerializer.Serialize(ForecastResponse.Fail("", "REQUEST_PARSE_ERROR", ex.Message), JsonOptions));
                continue;
            }

            if (req is null)
            {
                failed++;
                writer.WriteLine(JsonSerializer.Serialize(ForecastResponse.Fail("", "REQUEST_EMPTY", "Null request."), JsonOptions));
                continue;
            }

            try
            {
                if (!profileCache.TryGetValue(req.ProfileDir, out var profile))
                {
                    profile = loader.LoadProfile(req.ProfileDir);
                    profileCache[req.ProfileDir] = profile;
                }

                var response = Evaluate(engine, profile, req);
                writer.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
                if (response.ForecastValid) ok++;
                else failed++;
            }
            catch (Exception ex)
            {
                failed++;
                writer.WriteLine(JsonSerializer.Serialize(
                    ForecastResponse.Fail(req.Id, "ENGINE_EXCEPTION", ex.GetType().Name + ": " + ex.Message),
                    JsonOptions));
            }
        }

        Console.Error.WriteLine($"rollout complete valid={ok} invalid_or_failed={failed}");
        return 0;
    }

    private static ForecastResponse Evaluate(PredictiveRolloutEngine engine, VehicleProfile profile, ForecastRequest req)
    {
        double yawRateField = req.AngularUnitMode switch
        {
            "si_rad" => req.YawRateDegPerSec * Math.PI / 180.0,
            _ => req.YawRateDegPerSec // main SilReserve writes VehicleState deg/s into the rad/s field
        };

        var initial = new RigidBody6DofState(
            new Vec3(req.X, req.Y, req.Z),
            new Orientation(0.0, 0.0, req.YawDeg),
            new Vec3(req.Vx, req.Vy, req.Vz),
            new Vec3(0.0, 0.0, yawRateField));

        TwinDynamicsOverride? dynamics = null;
        if (req.Dynamics is { } d)
        {
            dynamics = new TwinDynamicsOverride(
                d.ModelHashSha256,
                d.ModelVersion,
                d.LearningArm,
                d.VehicleId,
                d.ProfileId,
                d.MassKg,
                new Vec3(d.InertiaX, d.InertiaY, d.InertiaZ),
                new Vec3(d.LinearDragX, d.LinearDragY, d.LinearDragZ),
                new Vec3(d.QuadraticDragX, d.QuadraticDragY, d.QuadraticDragZ),
                new Vec3(d.AngularLinearDragX, d.AngularLinearDragY, d.AngularLinearDragZ),
                new Vec3(d.AngularQuadraticDragX, d.AngularQuadraticDragY, d.AngularQuadraticDragZ),
                d.SailDriveEfficiencyScale,
                d.RudderYawEffectivenessScale);
        }

        int steps = Math.Max(1, (int)Math.Round(req.HorizonSeconds / 0.05));
        var budget = new PredictiveRolloutBudget(
            HorizonSeconds: req.HorizonSeconds,
            DtSeconds: 0.05,
            MaxCandidateCount: 1,
            DeadlineBudgetMs: 5000.0,
            MaxTrajectoryPointsPerFork: Math.Max(256, steps + 8),
            MinObstacleClearanceM: 0.0,
            MinRemainingEnergyWh: 0.0);

        var candidate = new RolloutCandidateHypothesis(
            "recorded_wrench",
            true,
            new Vec3(req.Fx, req.Fy, req.Fz),
            new Vec3(0.0, 0.0, req.Tz),
            ElectricalPowerFactorWPerN: 3.5,
            SteeringPowerWPerNm: 5.0);

        var manifest = engine.EvaluateRollouts(
            profile,
            initial,
            new Vec3(req.CurrentEastMps, req.CurrentNorthMps, 0.0),
            initialUncertaintyStdM: 0.0,
            currentBatteryWh: 1.0e6,
            candidates: new[] { candidate },
            obstacles: null,
            budget: budget,
            deterministicSeed: req.Seed,
            dynamicsOverride: dynamics);

        var outcome = manifest.Candidates.Count > 0 ? manifest.Candidates[0] : null;
        bool valid = manifest.Status == RolloutRunStatus.Completed
            && outcome is not null
            && outcome.Status == RolloutCandidateStatus.Feasible
            && outcome.FinalState.IsFinite;

        return new ForecastResponse
        {
            Id = req.Id,
            Predictor = "PredictiveRolloutEngine",
            ForecastValid = valid,
            EngineStatus = manifest.Status.ToString(),
            CandidateStatus = outcome?.Status.ToString() ?? "NONE",
            Reason = outcome?.Reason ?? manifest.Reason,
            HorizonSeconds = req.HorizonSeconds,
            AngularUnitMode = req.AngularUnitMode,
            PredX = outcome?.FinalState.PositionWorldM.X,
            PredY = outcome?.FinalState.PositionWorldM.Y,
            PredZ = outcome?.FinalState.PositionWorldM.Z,
            PredYawDeg = outcome?.FinalState.Orientation.YawDeg,
            PredVx = outcome?.FinalState.LinearVelocityWorldMps.X,
            PredVy = outcome?.FinalState.LinearVelocityWorldMps.Y,
            PredVz = outcome?.FinalState.LinearVelocityWorldMps.Z,
            PredYawRateRadPerSec = outcome?.FinalState.AngularVelocityBodyRadPerSec.Z,
            PredictedEnergyWh = outcome?.PredictedEnergyWh,
            EngineUncertaintyRadiusM = outcome?.UncertaintyRadiusAtHorizonM,
            ComputeElapsedMs = manifest.ComputeElapsedMs,
            RolloutDigestSha256 = manifest.RolloutDigestSha256
        };
    }
}

internal sealed class ForecastRequest
{
    public string Id { get; set; } = "";
    public string ProfileDir { get; set; } = "";
    public int Seed { get; set; }
    public double HorizonSeconds { get; set; }
    public string AngularUnitMode { get; set; } = "production_main_deg_as_rad";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double YawDeg { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
    public double Vz { get; set; }
    public double YawRateDegPerSec { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double Fz { get; set; }
    public double Tz { get; set; }
    public double CurrentEastMps { get; set; }
    public double CurrentNorthMps { get; set; }
    public DynamicsPayload? Dynamics { get; set; }
}

internal sealed class DynamicsPayload
{
    public string ModelHashSha256 { get; set; } = "";
    public string ModelVersion { get; set; } = "";
    public string LearningArm { get; set; } = "";
    public string VehicleId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public double MassKg { get; set; }
    public double InertiaX { get; set; }
    public double InertiaY { get; set; }
    public double InertiaZ { get; set; }
    public double LinearDragX { get; set; }
    public double LinearDragY { get; set; }
    public double LinearDragZ { get; set; }
    public double QuadraticDragX { get; set; }
    public double QuadraticDragY { get; set; }
    public double QuadraticDragZ { get; set; }
    public double AngularLinearDragX { get; set; }
    public double AngularLinearDragY { get; set; }
    public double AngularLinearDragZ { get; set; }
    public double AngularQuadraticDragX { get; set; }
    public double AngularQuadraticDragY { get; set; }
    public double AngularQuadraticDragZ { get; set; }
    public double SailDriveEfficiencyScale { get; set; } = 1.0;
    public double RudderYawEffectivenessScale { get; set; } = 1.0;
}

internal sealed class ForecastResponse
{
    public string Id { get; set; } = "";
    public string Predictor { get; set; } = "PredictiveRolloutEngine";
    public bool ForecastValid { get; set; }
    public string EngineStatus { get; set; } = "";
    public string CandidateStatus { get; set; } = "";
    public string Reason { get; set; } = "";
    public double HorizonSeconds { get; set; }
    public string AngularUnitMode { get; set; } = "";
    public double? PredX { get; set; }
    public double? PredY { get; set; }
    public double? PredZ { get; set; }
    public double? PredYawDeg { get; set; }
    public double? PredVx { get; set; }
    public double? PredVy { get; set; }
    public double? PredVz { get; set; }
    public double? PredYawRateRadPerSec { get; set; }
    public double? PredictedEnergyWh { get; set; }
    public double? EngineUncertaintyRadiusM { get; set; }
    public double ComputeElapsedMs { get; set; }
    public string RolloutDigestSha256 { get; set; } = "";

    public static ForecastResponse Fail(string id, string status, string reason) => new()
    {
        Id = id,
        ForecastValid = false,
        EngineStatus = status,
        CandidateStatus = "NONE",
        Reason = reason
    };
}
