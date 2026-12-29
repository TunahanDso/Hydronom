"""Empirical uncertainty from a calibration split. No fixed confidence without data."""

from __future__ import annotations

import math
from typing import Optional, Sequence

from .constants import MIN_CALIBRATION_SAMPLES, TARGET_COVERAGE
from .metrics import calibration_error, interval_coverage, mean


def empirical_half_width(abs_errors: Sequence[float], target: float = TARGET_COVERAGE) -> dict:
    """Return a split-conformal-style half-width, or insufficient_data."""
    n = len(abs_errors)
    if n < MIN_CALIBRATION_SAMPLES:
        return {
            "status": "insufficient_data",
            "n": n,
            "min_required": MIN_CALIBRATION_SAMPLES,
            "half_width": None,
            "target_coverage": target,
            "reason": "calibration residual count is below the pre-registered minimum",
        }
    ordered = sorted(abs_errors)
    # Finite-sample split conformal rank: ceil((n+1)*target) clipped to n.
    rank = min(n, max(1, math.ceil((n + 1) * target)))
    half = ordered[rank - 1]
    return {
        "status": "estimated",
        "n": n,
        "min_required": MIN_CALIBRATION_SAMPLES,
        "half_width": half,
        "target_coverage": target,
        "reason": "empirical absolute-residual quantile on the calibration split only",
    }


def evaluate_interval(eval_abs_errors: Sequence[float], calibration: dict, target: float = TARGET_COVERAGE) -> dict:
    half = calibration.get("half_width")
    if calibration.get("status") != "estimated" or half is None:
        return {
            "status": "insufficient_data",
            "coverage": None,
            "calibration_error": None,
            "half_width": None,
            "n_eval": len(eval_abs_errors),
            "reason": calibration.get("reason", "calibration unavailable"),
        }
    if not eval_abs_errors:
        return {
            "status": "insufficient_data",
            "coverage": None,
            "calibration_error": None,
            "half_width": half,
            "n_eval": 0,
            "reason": "evaluation split has no scored residuals",
        }
    coverage = interval_coverage(eval_abs_errors, half)
    return {
        "status": "estimated",
        "coverage": coverage,
        "calibration_error": calibration_error(coverage, target),
        "half_width": half,
        "n_eval": len(eval_abs_errors),
        "mean_abs_error": mean(list(eval_abs_errors)),
        "reason": "coverage measured on the evaluation split with a calibration-only width",
    }


def residual_std(values: Sequence[float]) -> Optional[float]:
    if len(values) < MIN_CALIBRATION_SAMPLES:
        return None
    mu = sum(values) / len(values)
    var = sum((v - mu) ** 2 for v in values) / (len(values) - 1)
    return math.sqrt(var)
