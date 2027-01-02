using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>
/// One view of an operation. A shot with <see cref="File"/> is a picture of the time <see cref="From"/>; any other is a part of a film.
/// A plan chooses only the record, the time, the camera and the layers. What happens in the picture comes from the record.
/// </summary>
public sealed record CaptureShot
{
    /// <summary>Record folder, or null for the one of the job.</summary>
    public string? Record { get; init; }
    public string? File { get; init; }
    /// <summary>A prepared picture (title, logo or chart) that stands in the film for <see cref="To"/> minus <see cref="From"/> seconds. It shows nothing of a record and the index says so.</summary>
    public string? Card { get; init; }
    public double From { get; init; }
    public double To { get; init; }
    /// <summary>Simulated seconds in a second of the film.</summary>
    public double Speed { get; init; } = 1;
    public FleetCamera Camera { get; init; } = FleetCamera.Fleet;
    /// <summary>Id or displayed name of a vehicle.</summary>
    public string? Vehicle { get; init; }
    /// <summary>Metres from the vehicle, or null for the usual distance of the camera.</summary>
    public double? Distance { get; init; }
    public double? Yaw { get; init; }
    public double? Pitch { get; init; }
    /// <summary>Degrees that the camera turns in a second of the film.</summary>
    public double Turn { get; init; }
    /// <summary>A place to look at in place of a vehicle: east, north and height in metres.</summary>
    public double[]? LookAt { get; init; }
    public bool Panels { get; init; } = true;
    public bool Split { get; init; }
    /// <summary>The page beside the live picture: Live, Map, Talk, Network, Energy, Health, Decision, Timeline, Docking, World or Lab.</summary>
    public string? Page { get; init; }
    /// <summary>What is chosen on that page: a vehicle, GROUND, a request or a folder with runs.</summary>
    public string? Choice { get; init; }
    /// <summary>Shows what the vehicles and the station say to each other in place of the charts.</summary>
    public bool Conversation { get; init; }
    public string? Layers { get; init; }
    public string[]? Charts { get; init; }
    public string? Language { get; init; }
    public string? Title { get; init; }
    public string? Subtitle { get; init; }
    /// <summary>Shows the independent evaluation of the finished run.</summary>
    public bool Result { get; init; }

    [JsonIgnore] public FleetLayers? ShownLayers => Layers is null ? null : Enum.Parse<FleetLayers>(Layers);
}

/// <summary>A run that is flown and filmed at the same time. The shots of the job begin at their simulated time.</summary>
/// <param name="Scenario">Id of a map, as "operation_confluence_storm". Null: the first map.</param>
/// <param name="Relief">How the vehicles of a basin work together: Independent, Sharing, Support or Energy.</param>
public sealed record CaptureLive(int Seed = 1, string Twin = "PredictiveAdvisory", string Learning = "Fixed", string Condition = "nominal", double Speed = 1, double? StopAt = null, string? Scenario = null, string? Relief = null);

/// <param name="Film">MP4 file, or null when every shot is a picture.</param>
/// <param name="Scale">Pixels in a unit of the layout. 1.25 makes text larger at the same number of pixels.</param>
public sealed record CaptureJob(CaptureShot[] Shots, string? Film = null, string? Record = null, CaptureLive? Live = null, int Width = 1920, int Height = 1080, int Fps = 30, double Scale = 1);

/// <summary>What Studio has to draw without an operator. Every result is listed in an index beside it, with the run and the time it shows.</summary>
public sealed record CapturePlan(string Output, CaptureJob[] Jobs, string Language = "tr")
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <exception cref="InvalidDataException">The plan cannot be carried out as it is written.</exception>
    public static CapturePlan Load(string file)
    {
        CapturePlan plan;
        try { plan = JsonSerializer.Deserialize<CapturePlan>(System.IO.File.ReadAllText(file), Options) ?? throw new InvalidDataException("The plan is empty"); }
        catch (JsonException e) { throw new InvalidDataException($"The plan cannot be read: {e.Message}", e); }
        if (string.IsNullOrWhiteSpace(plan.Output) || plan.Jobs is not { Length: > 0 }) throw new InvalidDataException("The plan needs an output folder and a job");
        foreach (var job in plan.Jobs)
        {
            if (job.Shots is not { Length: > 0 }) throw new InvalidDataException("A job has no shot");
            if (job.Width % 2 != 0 || job.Height % 2 != 0 || job.Width is < 320 or > 7680 || job.Height is < 180 or > 4320 || job.Scale is < 0.5 or > 4 || job.Fps is < 1 or > 60)
                throw new InvalidDataException("A job has an impossible picture size or rate");
            if (job.Live is not null && job.Film is null) throw new InvalidDataException("A live job needs a film");
            foreach (var shot in job.Shots)
            {
                if (shot.File is null && job.Film is null) throw new InvalidDataException("A shot has neither a file nor a film");
                if (shot.File is null && job.Live is null && !(shot.To > shot.From && shot.Speed > 0)) throw new InvalidDataException("A part of a film needs a time span and a speed");
                if (shot.Card is not null && (shot.File is not null || job.Live is not null)) throw new InvalidDataException("A card belongs into a film that is made from records");
                if (shot.Record is null && job.Record is null && job.Live is null && shot.Card is null) throw new InvalidDataException("A shot has no record");
                if (shot.LookAt is { Length: not 3 }) throw new InvalidDataException("LookAt needs three numbers");
                try { _ = shot.ShownLayers; } catch (ArgumentException e) { throw new InvalidDataException(e.Message, e); }
            }
        }
        return plan;
    }
}

/// <summary>What the command line asks of Studio.</summary>
public sealed record StudioStart(bool BlueHorizon = false, string? Replay = null, string? Capture = null, string? Language = null)
{
    /// <exception cref="ArgumentException">An option is unknown or has no value.</exception>
    public static StudioStart Parse(IReadOnlyList<string> args)
    {
        var start = new StudioStart();
        for (int i = 0; i < args.Count; i++)
        {
            string Value() => ++i < args.Count ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");
            start = args[i] switch
            {
                "--blue-horizon" => start with { BlueHorizon = true },
                "--replay" => start with { BlueHorizon = true, Replay = Value() },
                "--capture" => start with { BlueHorizon = true, Capture = Value() },
                "--language" => start with { Language = Value() },
                _ => throw new ArgumentException($"Unknown option {args[i]}")
            };
        }
        return start;
    }
}
