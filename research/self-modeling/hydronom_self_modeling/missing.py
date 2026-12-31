"""Missing-value helpers. Unmeasured quantities stay null, never zero."""

from __future__ import annotations

import math
from typing import Any


MISSING = None


def is_missing(value: Any) -> bool:
    if value is None:
        return True
    if isinstance(value, float) and not math.isfinite(value):
        return True
    return False


def as_measured(value: Any) -> float | None:
    """Return a finite float, or None when the quantity was not measured."""
    if is_missing(value):
        return MISSING
    try:
        number = float(value)
    except (TypeError, ValueError):
        return MISSING
    if not math.isfinite(number):
        return MISSING
    return number


def json_number(value: Any) -> float | None:
    return as_measured(value)


def relative_error(estimate: Any, truth: Any) -> float | None:
    est = as_measured(estimate)
    ref = as_measured(truth)
    if est is None or ref is None:
        return MISSING
    if abs(ref) < 1e-15:
        return MISSING
    return abs(est - ref) / abs(ref)


def absolute_error(estimate: Any, truth: Any) -> float | None:
    est = as_measured(estimate)
    ref = as_measured(truth)
    if est is None or ref is None:
        return MISSING
    return abs(est - ref)
