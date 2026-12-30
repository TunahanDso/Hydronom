namespace Hydronom.Contracts;

/// <summary>Local operational evidence. Never transported as a peer acknowledgement.</summary>
public sealed record FleetAidV1(string Kind, string Requester, string Helper, long Sequence, double AtS,
    string State, string Reason, string? TaskId, string? MessageId = null, double? ValidUntilS = null,
    double? ForecastWithReturnWh = null, double? EtaS = null, double? ElapsedS = null,
    double? DrawnWh = null, double? BeforeM = null, double? AfterM = null)
{
    // Unavailable estimates (e.g. rejected fixes) must not look like zero uncertainty.
    // Required clock and identity fields remain strict.
    public FleetAidV1 WithFiniteEstimates()
    {
        static double? Known(double? value) => value is { } x && double.IsFinite(x) ? x : null;
        return this with
        {
            ValidUntilS = Known(ValidUntilS), ForecastWithReturnWh = Known(ForecastWithReturnWh),
            EtaS = Known(EtaS), ElapsedS = Known(ElapsedS), DrawnWh = Known(DrawnWh),
            BeforeM = Known(BeforeM), AfterM = Known(AfterM)
        };
    }
}
