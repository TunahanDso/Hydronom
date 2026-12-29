"""Reconstruct kinematics that the published archives do not store.

Raw ticks have pose and achieved wrench, but no body velocity (ATHENA-016 / XA-003).
Velocities used as twin inputs are finite differences and are labeled as reconstructed.
"""

from __future__ import annotations

import math
from typing import Optional

from .metrics import finite, wrap_deg


def finite_difference(prev: Optional[float], cur: Optional[float], dt: float) -> Optional[float]:
    a = finite(prev)
    b = finite(cur)
    if a is None or b is None or dt <= 0.0:
        return None
    return (b - a) / dt


def yaw_rate_deg_s(prev_yaw: Optional[float], cur_yaw: Optional[float], dt: float) -> Optional[float]:
    a = finite(prev_yaw)
    b = finite(cur_yaw)
    if a is None or b is None or dt <= 0.0:
        return None
    return wrap_deg(b - a) / dt


def horizontal_estimate_valid(family: str, est_x: object, est_y: object) -> bool:
    """Derun v2 telemetry stores placeholder XY zeros. Those are not valid horizontal estimates."""
    if family != "Derun_UUV":
        return finite(est_x) is not None and finite(est_y) is not None
    x = finite(est_x)
    y = finite(est_y)
    if x is None or y is None:
        return False
    # A recorded exact 0,0 for every Derun sample is the known placeholder, not a measured origin.
    return not (x == 0.0 and y == 0.0)


def placeholder_horizontal(family: str, samples_xy: list[tuple[float, float]]) -> bool:
    if family != "Derun_UUV" or not samples_xy:
        return False
    return all(x == 0.0 and y == 0.0 for x, y in samples_xy)
