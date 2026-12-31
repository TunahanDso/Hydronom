using Hydronom.Core.Fusion.Models;
using Hydronom.Core.State.Authority;

namespace Hydronom.Runtime.StateRuntime;

/// <summary>
/// Fusion/External/Replay kaynaklarından gelen StateUpdateCandidate modellerini
/// StateAuthorityManager'a geçirir ve sonucu VehicleStateStore'a uygular.
/// </summary>
public sealed class StateUpdatePipeline
{
    private readonly StateAuthorityManager _authorityManager;
    private readonly VehicleStateStore _store;

    public StateUpdatePipeline(
        StateAuthorityManager authorityManager,
        VehicleStateStore store)
    {
        _authorityManager = authorityManager ?? throw new ArgumentNullException(nameof(authorityManager));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public StateUpdateResult Submit(
        StateUpdateCandidate candidate,
        DateTime? utcNow = null)
    {
        var result = _store.EvaluateAndApply(_authorityManager, candidate, utcNow);
        // A place that cannot be true must not take the height and the attitude with it. Without them an aircraft shuts its drives off and falls.
        if (result.Decision is StateUpdateDecision.RejectedTeleportDetected or StateUpdateDecision.RejectedPhysicallyImpossible
            && candidate.TemporalEvidence is { } e && e.HorizontalPosition.Mode != FusionComponentMode.Unavailable)
        {
            var rest = _store.EvaluateAndApply(_authorityManager, candidate with { HorizontalRefused = true, TemporalEvidence = e with { HorizontalPosition = default } }, utcNow);
            if (rest.Accepted) return rest;
        }
        return result;
    }
}