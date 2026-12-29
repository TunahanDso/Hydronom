namespace Hydronom.TwinValidation.Rollout;

internal static class Paths
{
    public static readonly double[] HorizonsS = [0.5, 1.0, 2.0, 4.0, 8.0, 15.0, 30.0];
    public const double OriginStrideS = 0.5;
    public const double TickDtS = 0.05;
    public const string BaseSha = "44c663533402305c7f611c56434aad2d34491bf5";
    public const string V2ProducerSha = "bc49c9b650a93cb827d64d924f0e8324c1e7307c";
    public static readonly int[] CalibrationSeeds = [9101, 9238];
    public static readonly int[] EvaluationSeeds = [9375];

    public static readonly Dictionary<string, string> FamilyProfileDir = new()
    {
        ["Mavera_USV"] = "hydronom_usv_mavera_2026",
        ["Derun_UUV"] = "hydronom_uuv_main_2026",
        ["Arazi_UGV"] = "hydronom_ugv_arazi_ref",
        ["Demirag_VTOL"] = "hydronom_vtol_demirag_2026",
        ["Yelkin_Sailboat"] = "hydronom_sailboat_yelkin_2026",
    };

    public static readonly Dictionary<string, string> AdtModeLabel = new()
    {
        ["Disabled"] = "OFF",
        ["Shadow"] = "SHADOW",
        ["PredictiveAdvisory"] = "PREDICTIVE",
    };

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root containing Hydronom.sln.");
    }

    public static string PackageRoot() => Path.Combine(RepoRoot(), "verification", "twin-validation");
    public static string V2StageB() => Path.Combine(RepoRoot(), "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135");
    public static string LegacyStageB() => Path.Combine(RepoRoot(), "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_stage_b_135");
    public static string Ac20() => Path.Combine(RepoRoot(), "docs/architecture/roadmap-v2/evidence/ac20_450run_campaign");
    public static string ProfileRoot() => Path.Combine(RepoRoot(), "src/Hydronom.Runtime/Vehicles/Profiles");
}
