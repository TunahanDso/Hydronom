namespace Hydronom.Core.Cognition.Models;

public enum CognitiveExpertRole
{
    Unknown, MotionPrediction, PerceptionPrediction, PhysicsCalibration,
    DynamicsResidual, MissionPolicy, OperatorIntent
}

public enum CognitiveModelKind { Unknown, DeterministicBaseline, DataFittedAlgorithm, TrainedArtifact }

/// <summary>Identity, not authorization. A trained artifact requires independent dataset and validation evidence.</summary>
public readonly record struct CognitiveModelIdentity(
    string Id, string Version, CognitiveExpertRole Role, CognitiveModelKind Kind,
    int InputSchemaVersion, int OutputSchemaVersion,
    string? ArtifactSha256 = null, string? DatasetSha256 = null, string? EvaluationSha256 = null)
{
    public bool IsValid =>
        ValidToken(Id) && ValidToken(Version) && Enum.IsDefined(Role) && Role != CognitiveExpertRole.Unknown &&
        Enum.IsDefined(Kind) && Kind != CognitiveModelKind.Unknown &&
        InputSchemaVersion > 0 && OutputSchemaVersion > 0 &&
        (Kind == CognitiveModelKind.TrainedArtifact
            ? IsSha256(ArtifactSha256) && IsSha256(DatasetSha256) && IsSha256(EvaluationSha256)
            : ArtifactSha256 is null && DatasetSha256 is null && EvaluationSha256 is null);

    private static bool ValidToken(string? text) => text is { Length: > 0 and <= 128 } &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static bool IsSha256(string? hash) => hash is { Length: 64 } &&
        hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
