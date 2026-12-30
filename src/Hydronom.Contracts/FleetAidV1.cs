namespace Hydronom.Contracts;

/// <summary>Local operational evidence. Never transported as a peer acknowledgement.</summary>
public sealed record FleetAidV1(string Kind, string Requester, string Helper, long Sequence, double AtS,
    string State, string Reason, string? TaskId, string? MessageId = null, double? ValidUntilS = null,
    double? ForecastWithReturnWh = null, double? EtaS = null, double? ElapsedS = null,
    double? DrawnWh = null, double? BeforeM = null, double? AfterM = null);
