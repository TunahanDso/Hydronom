namespace Hydronom.Contracts;

/// <summary>
/// State of a joint operation for operators, one JSON line each. It holds what the vehicles and the coordinator report themselves.
/// True positions, contacts and the content of the sites belong to the simulator and never go this way.
/// </summary>
public sealed record FleetStatusV1(string RunId, string ScenarioId, double SimS, string Phase, string Declared, FleetVehicleStatusV1[] Vehicles, FleetTaskV1[] Tasks, FleetCandidateV1[] Candidates, FleetLinkFrameV1 Links)
{
    public const string Path = "/api/v1/fleet";
    public const int MaxLineBytes = 1 << 20;
}

/// <summary>One vehicle with the last report of its own Runtime. Null when it has not reported.</summary>
public sealed record FleetVehicleStatusV1(string Id, string Name, string Medium, bool Online, FleetNodeDetailV1? Detail);

/// <summary>Answer of the Gateway. The status stays after a lost connection; its age says how old it is.</summary>
public sealed record FleetStatusViewV1(DateTimeOffset ObservedUtc, bool Connected, DateTimeOffset? ReceivedUtc, long ReceivedLines, long RejectedLines, FleetStatusV1? Status);
