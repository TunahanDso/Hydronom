"""Independent MAVERA-like planar grey-box plant.

This is a research simulator. It does not call Hydronom production physics.
Profile numbers are nominal SIL assumptions, not hardware measurements.
"""

from __future__ import annotations

from dataclasses import asdict, dataclass, replace
from typing import Iterable

import numpy as np


# Profile-derived nominal values from hydronom_usv_mavera_2026.
# massSource=Cad, dragSource=Assumption. Added mass is included in effective mass.
PROFILE_NOMINAL = {
    "mass_kg": 16.5,
    "added_mass_surge_kg": 2.0,
    "linear_drag_ns_m": 6.2,
    "quadratic_drag": 11.8,
    "yaw_inertia_kgm2": 2.25,
    "yaw_damping_nms_rad": 3.4,
    "yaw_quadratic_damping": 6.2,
    "max_forward_thrust_n": 32.0,
}


@dataclass(frozen=True)
class PlantParameters:
    effective_mass_kg: float = 18.5
    linear_drag_ns_m: float = 6.2
    quadratic_drag: float = 11.8
    yaw_inertia_kgm2: float = 2.25
    yaw_damping_nms_rad: float = 3.4
    yaw_quadratic_damping: float = 6.2
    actuator_lag_s: float = 0.12
    energy_force_coeff_w_per_n: float = 3.5
    energy_torque_coeff_w_per_nm: float = 5.0
    hotel_power_w: float = 14.0
    force_scale: float = 1.0

    def as_public_dict(self) -> dict:
        payload = asdict(self)
        payload["effective_mass_note"] = (
            "Synthetic truth uses profile mass plus surge added mass. "
            "These are not hardware measurements."
        )
        return payload

    def with_change(self, **kwargs) -> "PlantParameters":
        return replace(self, **kwargs)


DEFAULT_TRUTH = PlantParameters()


def first_order_lag(command: np.ndarray, dt: float, tau: float, initial: float = 0.0) -> np.ndarray:
    command = np.asarray(command, dtype=float)
    out = np.empty_like(command)
    state = float(initial)
    alpha = 1.0 if tau <= 1e-9 else dt / (tau + dt)
    for i, cmd in enumerate(command):
        state = state + alpha * (float(cmd) - state)
        out[i] = state
    return out


def simulate(
    commands_fx: np.ndarray,
    commands_tz: np.ndarray,
    params: PlantParameters = DEFAULT_TRUTH,
    dt: float = 0.05,
    u0: float = 0.0,
    r0: float = 0.0,
    yaw0: float = 0.0,
    current_body_u: float = 0.0,
) -> dict:
    """Euler integration of surge/yaw with first-order actuators.

    current_body_u is water current along surge. Identification that ignores
    current and uses ground speed is a documented limitation.
    """
    fx_cmd = np.asarray(commands_fx, dtype=float)
    tz_cmd = np.asarray(commands_tz, dtype=float)
    if fx_cmd.shape != tz_cmd.shape:
        raise ValueError("command length mismatch")
    n = len(fx_cmd)
    fx = first_order_lag(params.force_scale * fx_cmd, dt, params.actuator_lag_s)
    tz = first_order_lag(params.force_scale * tz_cmd, dt, params.actuator_lag_s)
    u = np.zeros(n)
    r = np.zeros(n)
    yaw = np.zeros(n)
    x = np.zeros(n)
    y = np.zeros(n)
    energy_wh = np.zeros(n)
    u[0] = float(u0)
    r[0] = float(r0)
    yaw[0] = float(yaw0)
    m = params.effective_mass_kg
    iz = params.yaw_inertia_kgm2
    for k in range(n - 1):
        u_rel = u[k] - current_body_u
        drag = params.linear_drag_ns_m * u_rel + params.quadratic_drag * abs(u_rel) * u_rel
        yaw_damp = (
            params.yaw_damping_nms_rad * r[k]
            + params.yaw_quadratic_damping * abs(r[k]) * r[k]
        )
        u[k + 1] = u[k] + dt * (fx[k] - drag) / m
        r[k + 1] = r[k] + dt * (tz[k] - yaw_damp) / iz
        yaw[k + 1] = yaw[k] + dt * r[k]
        x[k + 1] = x[k] + dt * (u[k] * np.cos(yaw[k]))
        y[k + 1] = y[k] + dt * (u[k] * np.sin(yaw[k]))
        power = (
            params.hotel_power_w
            + params.energy_force_coeff_w_per_n * abs(fx[k])
            + params.energy_torque_coeff_w_per_nm * abs(tz[k])
        )
        energy_wh[k] = power * dt / 3600.0
    if n:
        power = (
            params.hotel_power_w
            + params.energy_force_coeff_w_per_n * abs(fx[-1])
            + params.energy_torque_coeff_w_per_nm * abs(tz[-1])
        )
        energy_wh[-1] = power * dt / 3600.0
    t = np.arange(n) * dt
    return {
        "t": t,
        "u": u,
        "r": r,
        "yaw": yaw,
        "x": x,
        "y": y,
        "fx_cmd": fx_cmd,
        "tz_cmd": tz_cmd,
        "fx_achieved": fx,
        "tz_achieved": tz,
        "energy_wh": energy_wh,
        "dt": dt,
        "params": params,
    }


def excitation_open_loop(n: int, dt: float, seed: int) -> tuple[np.ndarray, np.ndarray]:
    rng = np.random.default_rng(seed)
    t = np.arange(n) * dt
    phase = rng.uniform(0.0, 2.0 * np.pi, size=4)
    fx = (
        10.0 * np.sin(0.7 * t + phase[0])
        + 6.0 * np.sin(1.9 * t + phase[1])
        + 4.0 * np.sin(3.3 * t + phase[2])
    )
    tz = 1.1 * np.sin(0.9 * t + phase[3]) + 0.6 * np.sin(2.4 * t + phase[0])
    # Step segments improve lag and coast-down observability.
    fx[n // 5 : n // 5 + 8] = 18.0
    fx[n // 2 : n // 2 + 10] = -8.0
    tz[2 * n // 3 : 2 * n // 3 + 8] = 1.4
    return fx, tz


def excitation_low(n: int, dt: float, seed: int) -> tuple[np.ndarray, np.ndarray]:
    rng = np.random.default_rng(seed)
    fx = np.full(n, 6.0 + 0.05 * rng.normal())
    tz = np.zeros(n)
    return fx, tz


def excitation_closed_loop(
    n: int,
    dt: float,
    seed: int,
    params: PlantParameters = DEFAULT_TRUTH,
) -> tuple[np.ndarray, np.ndarray, dict]:
    """Speed and yaw-rate tracking. Commands become correlated with state."""
    rng = np.random.default_rng(seed)
    t = np.arange(n) * dt
    u_ref = 0.7 + 0.35 * np.sin(0.35 * t + rng.uniform(0, 6.28))
    r_ref = 0.25 * np.sin(0.55 * t + rng.uniform(0, 6.28))
    fx = np.zeros(n)
    tz = np.zeros(n)
    # Precompute a crude command using nominal inverse drag, then resimulate.
    for k in range(n):
        u_hat = u_ref[k]
        drag = params.linear_drag_ns_m * u_hat + params.quadratic_drag * abs(u_hat) * u_hat
        fx[k] = drag + 8.0 * (u_ref[k] - 0.0)
        tz[k] = params.yaw_damping_nms_rad * r_ref[k] + 1.6 * r_ref[k]
    truth = simulate(fx, tz, params=params, dt=dt)
    # Second pass: feedback on simulated motion.
    fx2 = np.zeros(n)
    tz2 = np.zeros(n)
    for k in range(n):
        fx2[k] = np.clip(fx[k] + 14.0 * (u_ref[k] - truth["u"][k]), -18.0, 24.0)
        tz2[k] = np.clip(tz[k] + 2.2 * (r_ref[k] - truth["r"][k]), -1.8, 1.8)
    truth = simulate(fx2, tz2, params=params, dt=dt)
    return fx2, tz2, truth


def stack_records(records: Iterable[dict]) -> dict:
    keys = ["t", "u", "r", "yaw", "x", "y", "fx_cmd", "tz_cmd", "fx_achieved", "tz_achieved", "energy_wh"]
    out = {key: np.concatenate([np.asarray(rec[key]) for rec in records]) for key in keys}
    return out
