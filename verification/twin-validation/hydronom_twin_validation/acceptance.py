"""Model acceptance and rejection. n=3 cannot promote a model."""

from __future__ import annotations

from typing import Optional


def decide(
    *,
    n_seeds: int,
    eval_position_rmse_m: Optional[float],
    coverage: Optional[float],
    missing_reference_ratio: Optional[float],
    forecast_validity: Optional[float],
    used_placeholder_horizontal_estimate: bool,
    campaign_id: str,
) -> dict:
    reasons = []
    if n_seeds < 10:
        reasons.append("seed_count_below_10")
    if eval_position_rmse_m is None:
        reasons.append("position_rmse_unmeasured")
    if coverage is None:
        reasons.append("interval_coverage_insufficient_data")
    elif coverage < 0.80:
        reasons.append("interval_coverage_below_0_80")
    if missing_reference_ratio is None:
        reasons.append("missing_reference_unmeasured")
    elif missing_reference_ratio > 0.50:
        reasons.append("missing_reference_ratio_above_0_50")
    if forecast_validity is None:
        reasons.append("forecast_validity_unmeasured")
    elif forecast_validity < 0.95:
        reasons.append("forecast_validity_below_0_95")
    if used_placeholder_horizontal_estimate:
        reasons.append("horizontal_estimate_is_placeholder")
    if eval_position_rmse_m is not None and eval_position_rmse_m > 5.0:
        reasons.append("position_rmse_physics_above_5m")

    hard_reject = any(
        r in reasons
        for r in (
            "interval_coverage_below_0_80",
            "forecast_validity_below_0_95",
            "horizontal_estimate_is_placeholder",
            "position_rmse_physics_above_5m",
        )
    )
    if hard_reject:
        status = "REJECT"
    elif reasons:
        status = "RESEARCH_ONLY"
    else:
        status = "ACCEPT_FOR_FURTHER_SIL_ONLY"
    return {
        "campaign_id": campaign_id,
        "status": status,
        "reasons": reasons,
        "promotion_to_runtime": False,
        "note": "This validator does not promote a twin model into Runtime.",
    }
