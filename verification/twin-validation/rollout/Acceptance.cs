namespace Hydronom.TwinValidation.Rollout;

internal static class Acceptance
{
    public static Dictionary<string, object?> Decide(
        int nSeeds,
        double? evalPositionRmseM,
        double? coverage,
        double? missingReferenceRatio,
        double? forecastValidity,
        bool usedPlaceholderHorizontalEstimate,
        string campaignId)
    {
        var reasons = new List<string>();
        if (nSeeds < 10) reasons.Add("seed_count_below_10");
        if (evalPositionRmseM is null) reasons.Add("position_rmse_unmeasured");
        else if (evalPositionRmseM > 5.0) reasons.Add("position_rmse_physics_above_5m");
        if (coverage is null) reasons.Add("interval_coverage_insufficient_data");
        else if (coverage < 0.80) reasons.Add("interval_coverage_below_0_80");
        if (missingReferenceRatio is null) reasons.Add("missing_reference_unmeasured");
        else if (missingReferenceRatio > 0.50) reasons.Add("missing_reference_ratio_above_0_50");
        if (forecastValidity is null) reasons.Add("forecast_validity_unmeasured");
        else if (forecastValidity < 0.95) reasons.Add("forecast_validity_below_0_95");
        if (usedPlaceholderHorizontalEstimate) reasons.Add("horizontal_estimate_is_placeholder");

        bool hardReject = reasons.Any(r => r is
            "interval_coverage_below_0_80" or
            "forecast_validity_below_0_95" or
            "horizontal_estimate_is_placeholder" or
            "position_rmse_physics_above_5m");

        string status = hardReject ? "REJECT" : reasons.Count > 0 ? "RESEARCH_ONLY" : "ACCEPT_FOR_FURTHER_SIL_ONLY";
        return new Dictionary<string, object?>
        {
            ["campaign_id"] = campaignId,
            ["status"] = status,
            ["reasons"] = reasons,
            ["promotion_to_runtime"] = false,
            ["note"] = "This validator does not promote a twin model into Runtime."
        };
    }
}
