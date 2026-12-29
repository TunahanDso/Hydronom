"""Observation channel: noise, bias, delay, gaps, uncertain initial conditions."""

from __future__ import annotations

import numpy as np

from .missing import MISSING


def _copy_truth(sim: dict) -> dict:
    obs = {key: np.array(sim[key], copy=True) for key in (
        "t", "u", "r", "yaw", "x", "y", "fx_cmd", "tz_cmd", "energy_wh"
    )}
    obs["dt"] = sim["dt"]
    obs["fx_achieved"] = np.array(sim["fx_achieved"], copy=True)
    obs["tz_achieved"] = np.array(sim["tz_achieved"], copy=True)
    return obs


def apply_observation_model(
    sim: dict,
    seed: int,
    speed_noise_std: float = 0.0,
    yaw_rate_noise_std: float = 0.0,
    speed_bias: float = 0.0,
    yaw_rate_bias: float = 0.0,
    delay_steps: int = 0,
    missing_fraction: float = 0.0,
    uncertain_u0: float = 0.0,
    hide_achieved_wrench: bool = True,
) -> dict:
    rng = np.random.default_rng(seed)
    obs = _copy_truth(sim)
    n = len(obs["t"])
    obs["u"] = obs["u"] + speed_bias + rng.normal(0.0, speed_noise_std, size=n)
    obs["r"] = obs["r"] + yaw_rate_bias + rng.normal(0.0, yaw_rate_noise_std, size=n)
    if uncertain_u0:
        obs["u"][0] = obs["u"][0] + float(uncertain_u0)
    if delay_steps > 0:
        delay_steps = int(delay_steps)
        delayed_u = np.concatenate([np.full(delay_steps, obs["u"][0]), obs["u"][:-delay_steps]])
        delayed_r = np.concatenate([np.full(delay_steps, obs["r"][0]), obs["r"][:-delay_steps]])
        obs["u"] = delayed_u
        obs["r"] = delayed_r
    valid = np.ones(n, dtype=bool)
    if missing_fraction > 0:
        drop = rng.random(n) < float(missing_fraction)
        drop[0] = False
        drop[-1] = False
        valid = ~drop
        obs["u"] = obs["u"].astype(object)
        obs["r"] = obs["r"].astype(object)
        for i in np.where(drop)[0]:
            obs["u"][i] = MISSING
            obs["r"][i] = MISSING
    obs["valid"] = valid
    obs["speed_noise_std"] = speed_noise_std
    obs["speed_bias"] = speed_bias
    obs["delay_steps"] = delay_steps
    obs["missing_fraction"] = missing_fraction
    obs["uncertain_u0"] = uncertain_u0
    if hide_achieved_wrench:
        obs["fx_achieved"] = None
        obs["tz_achieved"] = None
        obs["wrench_observed"] = False
    else:
        obs["wrench_observed"] = True
    return obs


def numeric_series(values) -> tuple[np.ndarray, np.ndarray]:
    arr = np.asarray(values, dtype=object)
    valid = np.array([v is not None and np.isfinite(float(v)) for v in arr], dtype=bool)
    numeric = np.array([float(v) if ok else np.nan for v, ok in zip(arr, valid)], dtype=float)
    return numeric, valid


def finite_difference(values, dt: float, valid: np.ndarray | None = None) -> tuple[np.ndarray, np.ndarray]:
    numeric, series_valid = numeric_series(values)
    if valid is not None:
        series_valid = series_valid & np.asarray(valid, dtype=bool)
    n = len(numeric)
    deriv = np.full(n - 1, np.nan)
    ok = np.zeros(n - 1, dtype=bool)
    for i in range(n - 1):
        if series_valid[i] and series_valid[i + 1]:
            deriv[i] = (numeric[i + 1] - numeric[i]) / dt
            ok[i] = True
    return deriv, ok
