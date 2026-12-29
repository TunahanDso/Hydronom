"""Forecast metrics. Unmeasured values stay None; they are never written as zero."""

from __future__ import annotations

import math
from typing import Iterable, Optional, Sequence


def finite(value: object) -> Optional[float]:
    if value is None:
        return None
    try:
        number = float(value)
    except (TypeError, ValueError):
        return None
    if not math.isfinite(number):
        return None
    return number


def wrap_deg(delta: float) -> float:
    return (delta + 180.0) % 360.0 - 180.0


def rmse(errors: Sequence[float]) -> Optional[float]:
    if not errors:
        return None
    return math.sqrt(sum(e * e for e in errors) / len(errors))


def mean(values: Sequence[float]) -> Optional[float]:
    if not values:
        return None
    return sum(values) / len(values)


def position_error_m(pred: Sequence[float], ref: Sequence[float], axes: Iterable[int] = (0, 1, 2)) -> Optional[float]:
    acc = 0.0
    used = 0
    for i in axes:
        p = finite(pred[i])
        r = finite(ref[i])
        if p is None or r is None:
            return None
        acc += (p - r) ** 2
        used += 1
    if used == 0:
        return None
    return math.sqrt(acc)


def velocity_error_mps(pred: Sequence[float], ref: Sequence[float]) -> Optional[float]:
    return position_error_m(pred, ref, (0, 1, 2))


def heading_error_deg(pred_yaw: object, ref_yaw: object) -> Optional[float]:
    p = finite(pred_yaw)
    r = finite(ref_yaw)
    if p is None or r is None:
        return None
    return abs(wrap_deg(p - r))


def signed_bias(pred: object, ref: object) -> Optional[float]:
    p = finite(pred)
    r = finite(ref)
    if p is None or r is None:
        return None
    return p - r


def depth_m_from_z(z: object, family: str) -> Optional[float]:
    """World +Z is up. Underwater depth is reported as -Z when Z is finite."""
    value = finite(z)
    if value is None:
        return None
    if family in {"Derun_UUV"}:
        return -value
    return None


def altitude_m_from_z(z: object, family: str) -> Optional[float]:
    value = finite(z)
    if value is None:
        return None
    if family in {"Demirag_VTOL"}:
        return value
    return None


def missing_reference_ratio(missing: int, total: int) -> Optional[float]:
    if total <= 0:
        return None
    return missing / total


def interval_coverage(abs_errors: Sequence[float], half_width: Optional[float]) -> Optional[float]:
    if half_width is None or not abs_errors:
        return None
    hits = sum(1 for e in abs_errors if e <= half_width)
    return hits / len(abs_errors)


def calibration_error(empirical_coverage: Optional[float], target: float) -> Optional[float]:
    if empirical_coverage is None:
        return None
    return abs(empirical_coverage - target)
