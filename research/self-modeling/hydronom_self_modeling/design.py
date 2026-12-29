"""Regressor construction from commands and motion observations."""

from __future__ import annotations

import numpy as np

from .observe import finite_difference, numeric_series
from .plant import first_order_lag


def _aligned_force(obs: dict, lag_s: float, axis: str) -> np.ndarray:
    cmd = np.asarray(obs["fx_cmd"] if axis == "surge" else obs["tz_cmd"], dtype=float)
    return first_order_lag(cmd, obs["dt"], lag_s)


def surge_design(obs: dict, lag_s: float = 0.0) -> dict:
    u, valid_u = numeric_series(obs["u"])
    acc, ok_acc = finite_difference(obs["u"], obs["dt"], obs.get("valid"))
    force = _aligned_force(obs, lag_s, "surge")
    rows = []
    target = []
    instruments = []
    index = []
    cmd = np.asarray(obs["fx_cmd"], dtype=float)
    for i, good in enumerate(ok_acc):
        if not good or not valid_u[i]:
            continue
        ui = float(u[i])
        rows.append([force[i], -ui, -abs(ui) * ui])
        target.append(acc[i])
        inst_force = cmd[i - 1] if i > 0 else cmd[i]
        instruments.append([inst_force, -ui, -abs(ui) * ui])
        index.append(i)
    return {
        "x": np.asarray(rows, dtype=float) if rows else np.zeros((0, 3)),
        "y": np.asarray(target, dtype=float) if target else np.zeros(0),
        "z": np.asarray(instruments, dtype=float) if instruments else np.zeros((0, 3)),
        "index": np.asarray(index, dtype=int),
        "lag_s": lag_s,
        "axis": "surge",
    }


def yaw_design(obs: dict, lag_s: float = 0.0) -> dict:
    r, valid_r = numeric_series(obs["r"])
    acc, ok_acc = finite_difference(obs["r"], obs["dt"], obs.get("valid"))
    torque = _aligned_force(obs, lag_s, "yaw")
    rows = []
    target = []
    instruments = []
    cmd = np.asarray(obs["tz_cmd"], dtype=float)
    for i, good in enumerate(ok_acc):
        if not good or not valid_r[i]:
            continue
        ri = float(r[i])
        rows.append([torque[i], -ri, -abs(ri) * ri])
        target.append(acc[i])
        inst = cmd[i - 1] if i > 0 else cmd[i]
        instruments.append([inst, -ri, -abs(ri) * ri])
    return {
        "x": np.asarray(rows, dtype=float) if rows else np.zeros((0, 3)),
        "y": np.asarray(target, dtype=float) if target else np.zeros(0),
        "z": np.asarray(instruments, dtype=float) if instruments else np.zeros((0, 3)),
        "lag_s": lag_s,
        "axis": "yaw",
    }


def energy_design(obs: dict, lag_s: float = 0.0) -> dict:
    energy = np.asarray(obs["energy_wh"], dtype=float)
    fx = np.asarray(obs["fx_cmd"], dtype=float)
    tz = np.asarray(obs["tz_cmd"], dtype=float)
    dt = float(obs["dt"])
    # Primary path sees commands only. Lag-filter commands so the energy
    # regressor tracks the same actuator state used by the dynamics fit.
    if obs.get("fx_achieved") is not None:
        fx_use = np.asarray(obs["fx_achieved"], dtype=float)
        tz_use = np.asarray(obs["tz_achieved"], dtype=float)
        wrench_basis = "achieved"
    else:
        fx_use = first_order_lag(fx, dt, lag_s)
        tz_use = first_order_lag(tz, dt, lag_s)
        wrench_basis = "lagged_command"
    rows = []
    target = []
    for i in range(len(energy)):
        if not np.isfinite(energy[i]):
            continue
        rows.append([dt / 3600.0, abs(fx_use[i]) * dt / 3600.0, abs(tz_use[i]) * dt / 3600.0])
        target.append(energy[i])
    return {
        "x": np.asarray(rows, dtype=float) if rows else np.zeros((0, 3)),
        "y": np.asarray(target, dtype=float) if target else np.zeros(0),
        "wrench_basis": wrench_basis,
        "lag_s": lag_s,
        "axis": "energy",
    }


def lag_grid(obs: dict, taus: np.ndarray | None = None) -> dict:
    if taus is None:
        taus = np.linspace(0.0, 0.40, 21)
    best = None
    scored = []
    for tau in taus:
        design = surge_design(obs, lag_s=float(tau))
        if len(design["y"]) < 8:
            scored.append({"tau_s": float(tau), "residual_rms": None, "n": int(len(design["y"]))})
            continue
        beta, *_ = np.linalg.lstsq(design["x"], design["y"], rcond=None)
        resid = design["y"] - design["x"] @ beta
        rms = float(np.sqrt(np.mean(resid ** 2)))
        scored.append({"tau_s": float(tau), "residual_rms": rms, "n": int(len(design["y"]))})
        if best is None or rms < best["residual_rms"]:
            best = {"tau_s": float(tau), "residual_rms": rms, "beta": beta}
    return {"best": best, "grid": scored}
