"""Structural and data-driven identifiability for the seven-parameter set."""

from __future__ import annotations

import numpy as np

from .missing import MISSING


PARAMETER_UNITS = {
    "effective_mass_kg": "kg",
    "linear_drag_ns_m": "N*s/m",
    "quadratic_drag": "N*s^2/m^2",
    "yaw_inertia_kgm2": "kg*m^2",
    "yaw_damping_nms_rad": "N*m*s/rad",
    "actuator_lag_s": "s",
    "energy_consumption_coefficient": "W/N",
}


def _column_status(x: np.ndarray, names: list[str]) -> dict:
    n, p = x.shape if x.ndim == 2 else (0, 0)
    if n == 0 or p == 0:
        return {
            "rank": 0,
            "condition": MISSING,
            "status": {name: "INSUFFICIENT_DATA" for name in names},
            "n": int(n),
        }
    norms = np.linalg.norm(x, axis=0)
    scaled = x / np.where(norms > 0, norms, 1.0)
    _, singular, vt = np.linalg.svd(scaled, full_matrices=False)
    rank = int(np.linalg.matrix_rank(scaled, tol=1e-8))
    cond = float(singular[0] / singular[-1]) if rank == p and singular[-1] > 0 else MISSING
    status = {}
    gram = scaled.T @ scaled
    for i, name in enumerate(names):
        if n <= p:
            label = "INSUFFICIENT_DATA"
        elif norms[i] < 1e-9:
            label = "INSUFFICIENT_EXCITATION"
        elif rank < p and np.linalg.norm(vt[rank:, i]) > 1e-6:
            label = "UNIDENTIFIABLE"
        elif cond is None or cond > 1e4:
            label = "WEAKLY_IDENTIFIABLE"
        else:
            label = "IDENTIFIABLE"
        status[name] = label
    collinear = []
    for i in range(p):
        for j in range(i + 1, p):
            if abs(gram[i, j]) > 0.995:
                collinear.append((names[i], names[j], float(gram[i, j])))
                status[names[i]] = "CO_SCALED_OR_COLLINEAR"
                status[names[j]] = "CO_SCALED_OR_COLLINEAR"
    return {
        "rank": rank,
        "condition": cond,
        "singular_values": singular.tolist(),
        "column_norms": norms.tolist(),
        "status": status,
        "collinear_pairs": collinear,
        "n": int(n),
        "gram": gram.tolist(),
    }


def analyze_designs(surge: dict, yaw: dict, energy: dict, lag_report: dict, known_force_scale: bool) -> dict:
    surge_names = ["inverse_mass", "linear_drag_over_mass", "quadratic_drag_over_mass"]
    yaw_names = ["inverse_yaw_inertia", "yaw_damping_over_inertia", "yaw_quadratic_over_inertia"]
    energy_names = ["hotel_power_w", "energy_force_coeff_w_per_n", "energy_torque_coeff_w_per_nm"]
    surge_info = _column_status(surge["x"], surge_names)
    yaw_info = _column_status(yaw["x"], yaw_names)
    energy_info = _column_status(energy["x"], energy_names)

    parameters = {}
    # Absolute mass requires a known force scale. Ratios can still be identified.
    mass_status = surge_info["status"]["inverse_mass"]
    if not known_force_scale:
        mass_status = "SCALE_AMBIGUOUS_WITHOUT_FORCE_REFERENCE"
        parameters["linear_drag_ns_m"] = {
            "status": "RATIO_ONLY",
            "reason": "Absolute drag needs force scale; drag/mass may still be identified.",
        }
        parameters["quadratic_drag"] = {
            "status": "RATIO_ONLY",
            "reason": "Absolute quadratic drag needs force scale.",
        }
    else:
        parameters["linear_drag_ns_m"] = {
            "status": surge_info["status"]["linear_drag_over_mass"],
            "reason": "Mapped from drag/mass after mass recovery.",
        }
        parameters["quadratic_drag"] = {
            "status": surge_info["status"]["quadratic_drag_over_mass"],
            "reason": "Needs speed diversity so |u|u is not collinear with u.",
        }
    parameters["effective_mass_kg"] = {
        "status": mass_status,
        "reason": (
            "Force commands are treated as newtons."
            if known_force_scale
            else "Unknown command-to-force gain scales mass, drag and inertia together."
        ),
    }
    parameters["yaw_inertia_kgm2"] = {
        "status": (
            "SCALE_AMBIGUOUS_WITHOUT_FORCE_REFERENCE"
            if not known_force_scale
            else yaw_info["status"]["inverse_yaw_inertia"]
        ),
        "reason": "Requires yaw excitation and a known torque scale.",
    }
    parameters["yaw_damping_nms_rad"] = {
        "status": yaw_info["status"]["yaw_damping_over_inertia"],
        "reason": "Requires yaw-rate variation.",
    }

    lag_best = lag_report.get("best")
    grid = [row for row in lag_report.get("grid", []) if row.get("residual_rms") is not None]
    if not grid or lag_best is None:
        lag_status = "INSUFFICIENT_DATA"
        lag_reason = "Lag grid could not be scored."
    else:
        residuals = np.array([row["residual_rms"] for row in grid], dtype=float)
        spread = float(np.max(residuals) - np.min(residuals))
        taus = [row["tau_s"] for row in grid]
        best_tau = float(lag_best["tau_s"])
        at_boundary = best_tau <= min(taus) + 1e-12 or best_tau >= max(taus) - 1e-12
        relative_spread = spread / max(float(np.min(residuals)), 1e-12)
        if at_boundary:
            lag_status = "GRID_BOUNDARY"
            lag_reason = "Best lag lies on the edge of the search grid."
        elif spread < 1e-4 or relative_spread < 0.02:
            lag_status = "WEAKLY_IDENTIFIABLE"
            lag_reason = "Residual surface is flat across the lag grid."
        else:
            lag_status = "IDENTIFIABLE"
            lag_reason = "Lag selected by residual minimum on a discrete grid."
    parameters["actuator_lag_s"] = {"status": lag_status, "reason": lag_reason}

    energy_status = energy_info["status"]["energy_force_coeff_w_per_n"]
    if not known_force_scale:
        energy_status = "SCALE_AMBIGUOUS_WITHOUT_FORCE_REFERENCE"
    parameters["energy_consumption_coefficient"] = {
        "status": energy_status,
        "reason": (
            "Identified from energy increments versus |force| and |torque| plus hotel load."
            if known_force_scale
            else "Energy versus |command| is not an energy-versus-newton coefficient without a force scale."
        ),
    }

    inseparable = []
    if not known_force_scale:
        inseparable.append({
            "set": ["effective_mass_kg", "linear_drag_ns_m", "quadratic_drag", "yaw_inertia_kgm2", "force_scale"],
            "reason": "Without an independent force or mass reference, only ratios are unique.",
        })
    if surge_info["status"].get("linear_drag_over_mass") == "CO_SCALED_OR_COLLINEAR":
        inseparable.append({
            "set": ["linear_drag_ns_m", "quadratic_drag"],
            "reason": "Speed support does not separate linear and quadratic drag.",
        })
    if yaw_info["status"].get("inverse_yaw_inertia") in {"INSUFFICIENT_EXCITATION", "UNIDENTIFIABLE"}:
        inseparable.append({
            "set": ["yaw_inertia_kgm2", "yaw_damping_nms_rad"],
            "reason": "Yaw channel was not excited.",
        })

    identifiable = [
        name for name, info in parameters.items() if info["status"] == "IDENTIFIABLE"
    ]
    return {
        "parameters": parameters,
        "identifiable": identifiable,
        "inseparable_sets": inseparable,
        "surge_design": surge_info,
        "yaw_design": yaw_info,
        "energy_design": energy_info,
        "known_force_scale": known_force_scale,
        "units": PARAMETER_UNITS,
    }


def uncertainty_from_covariance(beta, covariance, decode: str) -> dict:
    if beta is None or covariance is None:
        return {"available": False, "reason": "COVARIANCE_UNAVAILABLE"}
    cov = np.asarray(covariance, dtype=float)
    se = np.sqrt(np.maximum(np.diag(cov), 0.0))
    payload = {"available": True, "coefficient_se": se.tolist()}
    if decode == "surge" and abs(beta[0]) > 1e-12:
        # Delta method for mass = 1/a.
        payload["effective_mass_se"] = float(se[0] / (beta[0] ** 2))
    if decode == "yaw" and abs(beta[0]) > 1e-12:
        payload["yaw_inertia_se"] = float(se[0] / (beta[0] ** 2))
    return payload
