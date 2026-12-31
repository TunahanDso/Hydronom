"""Fit one observation record and score it on an independent record."""

from __future__ import annotations

import numpy as np


from .design import energy_design, lag_grid, surge_design, yaw_design
from .estimators import (
    decode_energy,
    decode_surge,
    decode_yaw,
    fit_method,
    predict_rmse,
)
from .identifiability import analyze_designs, uncertainty_from_covariance
from .missing import MISSING, absolute_error, as_measured, relative_error


PARAMETER_KEYS = (
    "effective_mass_kg",
    "linear_drag_ns_m",
    "quadratic_drag",
    "yaw_inertia_kgm2",
    "yaw_damping_nms_rad",
    "actuator_lag_s",
    "energy_consumption_coefficient",
)


def _truth_map(params) -> dict:
    if params is None:
        return {key: MISSING for key in PARAMETER_KEYS}
    return {
        "effective_mass_kg": params.effective_mass_kg,
        "linear_drag_ns_m": params.linear_drag_ns_m,
        "quadratic_drag": params.quadratic_drag,
        "yaw_inertia_kgm2": params.yaw_inertia_kgm2,
        "yaw_damping_nms_rad": params.yaw_damping_nms_rad,
        "actuator_lag_s": params.actuator_lag_s,
        "energy_consumption_coefficient": params.energy_force_coeff_w_per_n,
    }


def identify(obs: dict, method: str = "bls", known_force_scale: bool = True) -> dict:
    lag = lag_grid(obs)
    tau = 0.0 if lag["best"] is None else float(lag["best"]["tau_s"])
    surge = surge_design(obs, lag_s=tau)
    yaw = yaw_design(obs, lag_s=tau)
    energy = energy_design(obs, lag_s=tau)
    surge_fit = fit_method(method, surge)
    yaw_fit = fit_method(method, yaw)
    # Energy columns have mixed units. Batch LS is the stable energy fit for
    # every dynamics method; recursive updates are reserved for surge/yaw.
    energy_fit = fit_method("bls", energy)
    surge_dec = decode_surge(surge_fit.get("beta"))
    yaw_dec = decode_yaw(yaw_fit.get("beta"))
    energy_dec = decode_energy(energy_fit.get("beta"))
    ident = analyze_designs(surge, yaw, energy, lag, known_force_scale=known_force_scale)
    estimates = {
        "effective_mass_kg": surge_dec["effective_mass_kg"] if known_force_scale else MISSING,
        "linear_drag_ns_m": surge_dec["linear_drag_ns_m"] if known_force_scale else MISSING,
        "quadratic_drag": surge_dec["quadratic_drag"] if known_force_scale else MISSING,
        "yaw_inertia_kgm2": yaw_dec["yaw_inertia_kgm2"] if known_force_scale else MISSING,
        "yaw_damping_nms_rad": yaw_dec["yaw_damping_nms_rad"] if known_force_scale else MISSING,
        "actuator_lag_s": as_measured(tau if lag["best"] is not None else MISSING),
        "energy_consumption_coefficient": (
            energy_dec.get("energy_consumption_coefficient", MISSING) if known_force_scale else MISSING
        ),
        "hotel_power_w": energy_dec.get("hotel_power_w", MISSING),
        "energy_torque_coeff_w_per_nm": energy_dec.get("energy_torque_coeff_w_per_nm", MISSING),
        "inverse_mass": surge_dec.get("inverse_mass", MISSING),
        "drag_over_mass_linear": surge_dec.get("drag_over_mass_linear", MISSING),
        "drag_over_mass_quadratic": surge_dec.get("drag_over_mass_quadratic", MISSING),
        "inverse_yaw_inertia": yaw_dec.get("inverse_inertia", MISSING),
    }
    quality = _fit_quality(surge, surge_fit, yaw, yaw_fit)
    ident["fit_quality"] = quality
    # If a parameter is structurally unidentifiable, do not publish a unique value.
    published = dict(estimates)
    blocked = {
        "UNIDENTIFIABLE",
        "INSUFFICIENT_EXCITATION",
        "INSUFFICIENT_DATA",
        "SCALE_AMBIGUOUS_WITHOUT_FORCE_REFERENCE",
        "CO_SCALED_OR_COLLINEAR",
        "GRID_BOUNDARY",
        "WEAKLY_IDENTIFIABLE",
        "RESIDUAL_NOT_EXPLAINED",
    }
    if not quality["surge_explained"]:
        for name in ("effective_mass_kg", "linear_drag_ns_m", "quadratic_drag"):
            ident["parameters"][name] = {
                "status": "RESIDUAL_NOT_EXPLAINED",
                "reason": quality["surge_reason"],
            }
    if not quality["yaw_explained"]:
        for name in ("yaw_inertia_kgm2", "yaw_damping_nms_rad"):
            ident["parameters"][name] = {
                "status": "RESIDUAL_NOT_EXPLAINED",
                "reason": quality["yaw_reason"],
            }
    for name in PARAMETER_KEYS:
        status = ident["parameters"][name]["status"]
        if status in blocked:
            published[name] = MISSING
    return {
        "method": method,
        "lag": lag,
        "surge_fit": _compact_fit(surge_fit),
        "yaw_fit": _compact_fit(yaw_fit),
        "energy_fit": _compact_fit(energy_fit),
        "estimates_raw": estimates,
        "estimates_published": published,
        "identifiability": ident,
        "uncertainty": {
            "surge": uncertainty_from_covariance(surge_fit.get("beta"), surge_fit.get("covariance"), "surge"),
            "yaw": uncertainty_from_covariance(yaw_fit.get("beta"), yaw_fit.get("covariance"), "yaw"),
        },
        "n_surge": int(len(surge["y"])),
        "n_yaw": int(len(yaw["y"])),
        "n_energy": int(len(energy["y"])),
        "known_force_scale": known_force_scale,
        "train_surge_rmse": surge_fit.get("residual_rms", MISSING),
        "train_yaw_rmse": yaw_fit.get("residual_rms", MISSING),
        "_beta": {
            "surge": None if surge_fit.get("beta") is None else np.asarray(surge_fit["beta"]).tolist(),
            "yaw": None if yaw_fit.get("beta") is None else np.asarray(yaw_fit["beta"]).tolist(),
            "energy": None if energy_fit.get("beta") is None else np.asarray(energy_fit["beta"]).tolist(),
            "tau": tau,
        },
    }


def evaluate_holdout(model: dict, obs_test: dict) -> dict:
    tau = model["_beta"]["tau"]
    surge = surge_design(obs_test, lag_s=tau)
    yaw = yaw_design(obs_test, lag_s=tau)
    energy = energy_design(obs_test, lag_s=tau)
    return {
        "heldout_surge_accel_rmse": predict_rmse(surge, model["_beta"]["surge"]),
        "heldout_yaw_accel_rmse": predict_rmse(yaw, model["_beta"]["yaw"]),
        "heldout_energy_rmse_wh": predict_rmse(energy, model["_beta"]["energy"]),
        "n_surge": int(len(surge["y"])),
        "n_yaw": int(len(yaw["y"])),
        "n_energy": int(len(energy["y"])),
    }


def score_against_truth(model: dict, truth_params) -> dict:
    truth = _truth_map(truth_params)
    published = model["estimates_published"]
    rows = {}
    for key in PARAMETER_KEYS:
        rows[key] = {
            "truth": truth[key],
            "estimate": published.get(key, MISSING),
            "absolute_error": absolute_error(published.get(key), truth[key]),
            "relative_error": relative_error(published.get(key), truth[key]),
            "status": model["identifiability"]["parameters"][key]["status"],
        }
    return rows


def _fit_quality(surge: dict, surge_fit: dict, yaw: dict, yaw_fit: dict) -> dict:
    def explained(design, fit, label):
        y = design.get("y")
        rms = fit.get("residual_rms")
        if y is None or len(y) < 8 or rms is None:
            return False, f"{label} residual unavailable", MISSING
        target = float(np.sqrt(np.mean(np.asarray(y, dtype=float) ** 2)))
        ratio = float(rms) / max(target, 1e-12)
        # Finite-difference noise sets a residual floor. Require the model to
        # explain most of the target energy without demanding noiseless residuals.
        ok = bool(fit.get("ok")) and ratio < 0.85
        reason = (
            f"{label} residual RMS {float(rms):.4g} explains the target"
            if ok
            else f"{label} residual RMS {float(rms):.4g} is large versus target RMS {target:.4g}"
        )
        return ok, reason, ratio

    surge_ok, surge_reason, surge_ratio = explained(surge, surge_fit, "surge")
    yaw_ok, yaw_reason, yaw_ratio = explained(yaw, yaw_fit, "yaw")
    return {
        "surge_explained": surge_ok,
        "yaw_explained": yaw_ok,
        "surge_reason": surge_reason,
        "yaw_reason": yaw_reason,
        "surge_residual_to_target": surge_ratio,
        "yaw_residual_to_target": yaw_ratio,
    }


def _compact_fit(fit: dict) -> dict:
    beta = fit.get("beta")
    return {
        "ok": fit.get("ok"),
        "method": fit.get("method"),
        "n": fit.get("n"),
        "reason": fit.get("reason"),
        "residual_rms": fit.get("residual_rms", MISSING),
        "beta": None if beta is None else [float(v) for v in beta],
        "rank": fit.get("rank"),
    }


def public_model(model: dict) -> dict:
    payload = dict(model)
    payload.pop("_beta", None)
    return payload
