"""Batch LS, recursive LS, Huber robust regression, and instrumental variables."""

from __future__ import annotations

import numpy as np

from .missing import MISSING, as_measured


METHODS = ("bls", "rls", "huber", "iv")


def _finite_rows(x: np.ndarray, y: np.ndarray, z: np.ndarray | None = None):
    x = np.asarray(x, dtype=float)
    y = np.asarray(y, dtype=float)
    mask = np.isfinite(y) & np.all(np.isfinite(x), axis=1)
    if z is not None:
        z = np.asarray(z, dtype=float)
        mask = mask & np.all(np.isfinite(z), axis=1)
        return x[mask], y[mask], z[mask]
    return x[mask], y[mask], None


def batch_least_squares(x, y) -> dict:
    x, y, _ = _finite_rows(x, y)
    n, p = x.shape if x.ndim == 2 else (0, 0)
    if n <= p:
        return {"ok": False, "beta": None, "covariance": None, "n": int(n), "reason": "INSUFFICIENT_DATA"}
    beta, residuals, rank, singular = np.linalg.lstsq(x, y, rcond=None)
    err = y - x @ beta
    dof = max(n - p, 1)
    sigma2 = float(err @ err) / dof
    gram = x.T @ x
    try:
        cov = sigma2 * np.linalg.pinv(gram)
    except np.linalg.LinAlgError:
        cov = None
    return {
        "ok": True,
        "beta": beta,
        "covariance": cov,
        "n": int(n),
        "rank": int(rank),
        "singular_values": np.asarray(singular, dtype=float),
        "residual_rms": float(np.sqrt(np.mean(err ** 2))),
        "sigma2": sigma2,
        "method": "bls",
    }


def recursive_least_squares(x, y, forget: float = 1.0, delta: float = 1e3) -> dict:
    x, y, _ = _finite_rows(x, y)
    n, p = x.shape if x.ndim == 2 else (0, 0)
    if n == 0:
        return {"ok": False, "beta": None, "covariance": None, "n": 0, "reason": "INSUFFICIENT_DATA"}
    beta = np.zeros(p)
    cov = np.eye(p) * float(delta)
    history = []
    for row, target in zip(x, y):
        px = cov @ row
        gain = px / (forget + row @ px)
        beta = beta + gain * (target - row @ beta)
        cov = (cov - np.outer(gain, px)) / forget
        cov = 0.5 * (cov + cov.T)
        history.append(beta.copy())
    err = y - x @ beta
    return {
        "ok": n > p,
        "beta": beta,
        "covariance": cov,
        "n": int(n),
        "residual_rms": float(np.sqrt(np.mean(err ** 2))) if n else MISSING,
        "history_tail": [h.tolist() for h in history[-5:]],
        "method": "rls",
        "reason": None if n > p else "INSUFFICIENT_DATA",
    }


def huber_regression(x, y, c: float = 1.345, iterations: int = 25) -> dict:
    x, y, _ = _finite_rows(x, y)
    n, p = x.shape if x.ndim == 2 else (0, 0)
    if n <= p:
        return {"ok": False, "beta": None, "covariance": None, "n": int(n), "reason": "INSUFFICIENT_DATA"}
    fit = batch_least_squares(x, y)
    beta = np.array(fit["beta"], dtype=float)
    weights = np.ones(n)
    for _ in range(iterations):
        resid = y - x @ beta
        scale = np.median(np.abs(resid - np.median(resid))) / 0.67449
        scale = max(float(scale), 1e-9)
        u = resid / scale
        weights = np.where(np.abs(u) <= c, 1.0, c / np.maximum(np.abs(u), 1e-12))
        wsqrt = np.sqrt(weights)
        beta, *_ = np.linalg.lstsq(x * wsqrt[:, None], y * wsqrt, rcond=None)
    err = y - x @ beta
    return {
        "ok": True,
        "beta": beta,
        "covariance": None,
        "n": int(n),
        "residual_rms": float(np.sqrt(np.mean(err ** 2))),
        "method": "huber",
        "mean_weight": float(np.mean(weights)),
    }


def instrumental_variables(x, y, z) -> dict:
    x, y, z = _finite_rows(x, y, z)
    n, p = x.shape if x.ndim == 2 else (0, 0)
    if n <= p:
        return {"ok": False, "beta": None, "covariance": None, "n": int(n), "reason": "INSUFFICIENT_DATA"}
    # Two-stage least squares: project regressors onto instruments.
    try:
        pz, *_ = np.linalg.lstsq(z, x, rcond=None)
        xhat = z @ pz
        beta, *_ = np.linalg.lstsq(xhat, y, rcond=None)
    except np.linalg.LinAlgError:
        return {"ok": False, "beta": None, "covariance": None, "n": int(n), "reason": "IV_FAILED"}
    err = y - x @ beta
    return {
        "ok": True,
        "beta": beta,
        "covariance": None,
        "n": int(n),
        "residual_rms": float(np.sqrt(np.mean(err ** 2))),
        "method": "iv",
    }


def fit_method(method: str, design: dict) -> dict:
    if method not in METHODS:
        raise ValueError(f"unknown method {method}")
    x, y = design["x"], design["y"]
    if method == "bls":
        return batch_least_squares(x, y)
    if method == "rls":
        return recursive_least_squares(x, y)
    if method == "huber":
        return huber_regression(x, y)
    return instrumental_variables(x, y, design.get("z", x))


def decode_surge(beta) -> dict:
    if beta is None:
        return {
            "inverse_mass": MISSING,
            "effective_mass_kg": MISSING,
            "linear_drag_ns_m": MISSING,
            "quadratic_drag": MISSING,
            "physical_ok": False,
        }
    a, b, c = [float(v) for v in beta]
    mass = 1.0 / a if abs(a) > 1e-12 else MISSING
    linear = b / a if mass is not None else MISSING
    quad = c / a if mass is not None else MISSING
    physical = bool(mass is not None and mass > 0 and linear is not None and quad is not None)
    return {
        "inverse_mass": a,
        "drag_over_mass_linear": b,
        "drag_over_mass_quadratic": c,
        "effective_mass_kg": as_measured(mass),
        "linear_drag_ns_m": as_measured(linear),
        "quadratic_drag": as_measured(quad),
        "physical_ok": physical and mass > 0,
    }


def decode_yaw(beta) -> dict:
    if beta is None:
        return {
            "inverse_inertia": MISSING,
            "yaw_inertia_kgm2": MISSING,
            "yaw_damping_nms_rad": MISSING,
            "yaw_quadratic_damping": MISSING,
            "physical_ok": False,
        }
    a, b, c = [float(v) for v in beta]
    inertia = 1.0 / a if abs(a) > 1e-12 else MISSING
    damp = b / a if inertia is not None else MISSING
    quad = c / a if inertia is not None else MISSING
    return {
        "inverse_inertia": a,
        "yaw_inertia_kgm2": as_measured(inertia),
        "yaw_damping_nms_rad": as_measured(damp),
        "yaw_quadratic_damping": as_measured(quad),
        "physical_ok": bool(inertia is not None and inertia > 0),
    }


def decode_energy(beta) -> dict:
    if beta is None:
        return {
            "hotel_power_w": MISSING,
            "energy_force_coeff_w_per_n": MISSING,
            "energy_torque_coeff_w_per_nm": MISSING,
        }
    hotel, force, torque = [float(v) for v in beta]
    return {
        "hotel_power_w": hotel,
        "energy_force_coeff_w_per_n": force,
        "energy_torque_coeff_w_per_nm": torque,
        "energy_consumption_coefficient": force,
    }


def predict_rmse(design: dict, beta) -> float | None:
    if beta is None or len(design["y"]) == 0:
        return MISSING
    err = design["y"] - design["x"] @ np.asarray(beta, dtype=float)
    return float(np.sqrt(np.mean(err ** 2)))
