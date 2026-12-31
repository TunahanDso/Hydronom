"""Synthetic and SIL campaigns. Provenance is never mixed."""

from __future__ import annotations

import json
import subprocess
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

from .missing import MISSING
from .observe import apply_observation_model
from .pipeline import evaluate_holdout, identify, public_model, score_against_truth
from .plant import (
    DEFAULT_TRUTH,
    excitation_closed_loop,
    excitation_low,
    excitation_open_loop,
    simulate,
)
from .sil_io import load_mavera_runs, select_run, sil_limitations


def git_commit() -> str | None:
    try:
        out = subprocess.check_output(
            ["git", "rev-parse", "HEAD"],
            cwd=Path(__file__).resolve().parents[3],
            stderr=subprocess.DEVNULL,
            text=True,
        )
        return out.strip()
    except (subprocess.CalledProcessError, FileNotFoundError):
        return None


def _simulate_case(case: str, seed: int, n: int, dt: float, params):
    if case == "closed_loop":
        fx, tz, truth = excitation_closed_loop(n, dt, seed, params=params)
        return truth
    if case == "low_excitation":
        fx, tz = excitation_low(n, dt, seed)
        return simulate(fx, tz, params=params, dt=dt)
    fx, tz = excitation_open_loop(n, dt, seed)
    return simulate(fx, tz, params=params, dt=dt)


def _observe_case(case: str, sim: dict, seed: int, noise: float) -> dict:
    kwargs = dict(seed=seed + 17, speed_noise_std=noise, yaw_rate_noise_std=noise * 0.5)
    known_scale = True
    if case == "missing_measurements":
        kwargs["missing_fraction"] = 0.15
    elif case == "sensor_bias":
        kwargs["speed_bias"] = 0.08
        kwargs["yaw_rate_bias"] = 0.03
    elif case == "command_delay":
        kwargs["delay_steps"] = 2
    elif case == "uncertain_initial_condition":
        kwargs["uncertain_u0"] = 0.25
    elif case == "unknown_force_scale":
        known_scale = False
    obs = apply_observation_model(sim, **kwargs)
    obs["known_force_scale"] = known_scale
    obs["case"] = case
    obs["seed"] = seed
    obs["provenance"] = "SYNTHETIC"
    return obs


def run_synthetic_trial(case: str, method: str, train_seed: int, test_seed: int, noise: float, n: int = 401, dt: float = 0.05) -> dict:
    params = DEFAULT_TRUTH
    if case == "parameter_change":
        params = DEFAULT_TRUTH.with_change(effective_mass_kg=22.0, linear_drag_ns_m=7.4)
    train_sim = _simulate_case("closed_loop" if case == "closed_loop" else ("low_excitation" if case == "low_excitation" else "open_loop_pe"), train_seed, n, dt, params)
    test_case = "closed_loop" if case == "closed_loop" else ("low_excitation" if case == "low_excitation" else "open_loop_pe")
    test_sim = _simulate_case(test_case, test_seed, n, dt, params)
    train_obs = _observe_case(case, train_sim, train_seed, noise)
    test_obs = _observe_case(case, test_sim, test_seed, noise)
    model = identify(train_obs, method=method, known_force_scale=train_obs["known_force_scale"])
    hold = evaluate_holdout(model, test_obs)
    truth = score_against_truth(model, params)
    return {
        "provenance": "SYNTHETIC",
        "case": case,
        "method": method,
        "train_seed": train_seed,
        "test_seed": test_seed,
        "noise_speed_std": noise,
        "n": n,
        "dt": dt,
        "truth": params.as_public_dict(),
        "model": public_model(model),
        "holdout": hold,
        "parameter_scores": truth,
        "failed": not bool(model["surge_fit"]["ok"] and model["yaw_fit"]["ok"]),
    }


def run_sil_trial(bundle: dict, method: str, train_seed: int, test_seed: int, arm: str, mode: str) -> dict:
    train = select_run(bundle, train_seed, arm, mode)
    test = select_run(bundle, test_seed, arm, mode)
    if train is None or test is None:
        return {
            "provenance": "HYDRONOM_SIL",
            "available": False,
            "reason": "REQUESTED_SIL_RUN_MISSING",
            "train_seed": train_seed,
            "test_seed": test_seed,
            "method": method,
            "estimates_published": {k: MISSING for k in (
                "effective_mass_kg", "linear_drag_ns_m", "quadratic_drag",
                "yaw_inertia_kgm2", "yaw_damping_nms_rad", "actuator_lag_s",
                "energy_consumption_coefficient",
            )},
        }
    model = identify(train, method=method, known_force_scale=True)
    hold = evaluate_holdout(model, test)
    unsmoothed = dict(train)
    unsmoothed["u"] = train["u_unsmoothed"]
    unsmoothed_model = identify(unsmoothed, method=method, known_force_scale=True)
    return {
        "provenance": "HYDRONOM_SIL",
        "available": True,
        "method": method,
        "train_run_id": train["run_id"],
        "test_run_id": test["run_id"],
        "train_seed": train_seed,
        "test_seed": test_seed,
        "learning_arm": arm,
        "adt_mode": mode,
        "limitations": sil_limitations(train),
        "model": public_model(model),
        "holdout": hold,
        "unsmoothed_diagnostic": {
            "note": "Raw finite differences of estimated pose. Not used for published SIL estimates.",
            "estimates_raw": unsmoothed_model["estimates_raw"],
            "estimates_published": unsmoothed_model["estimates_published"],
            "train_surge_rmse": unsmoothed_model["train_surge_rmse"],
            "fit_quality": unsmoothed_model["identifiability"]["fit_quality"],
        },
        "parameter_truth": {
            "effective_mass_kg": MISSING,
            "linear_drag_ns_m": MISSING,
            "quadratic_drag": MISSING,
            "yaw_inertia_kgm2": MISSING,
            "yaw_damping_nms_rad": MISSING,
            "actuator_lag_s": MISSING,
            "energy_consumption_coefficient": MISSING,
            "note": "SIL profile values are assumptions, not measured parameter truth.",
        },
        "profile_nominal_not_truth": {
            "mass_kg": 16.5,
            "added_mass_surge_kg": 2.0,
            "linear_drag_ns_m": 6.2,
            "quadratic_drag": 11.8,
            "yaw_inertia_kgm2": 2.25,
            "yaw_damping_nms_rad": 3.4,
            "dragSource": "Assumption",
            "massSource": "Cad",
        },
    }


def _median(values):
    clean = [v for v in values if v is not None]
    if not clean:
        return MISSING
    return float(np.median(clean))


def summarize_synthetic(trials: list[dict]) -> dict:
    by_method = {}
    for trial in trials:
        by_method.setdefault(trial["method"], []).append(trial)
    summary = {}
    for method, rows in by_method.items():
        published_mass = [
            row["parameter_scores"]["effective_mass_kg"]["relative_error"] for row in rows
        ]
        summary[method] = {
            "n": len(rows),
            "failed": sum(1 for row in rows if row["failed"]),
            "median_heldout_surge_rmse": _median([row["holdout"]["heldout_surge_accel_rmse"] for row in rows]),
            "mass_published": sum(v is not None for v in published_mass),
            "median_mass_rel_error": _median(published_mass),
        }
    return summary


def run_campaign(config: dict, output: Path, include_sil: bool = True) -> dict:
    output = Path(output)
    output.mkdir(parents=True, exist_ok=True)
    synth_cfg = config["synthetic"]
    trials = []
    failures = []
    for case in synth_cfg["cases"]:
        for noise in synth_cfg["noise_speed_std"]:
            # Keep expensive factorial smaller for non-baseline cases.
            methods = synth_cfg["methods"] if case in {"open_loop_pe", "closed_loop"} else ["bls", "huber"]
            seeds = list(zip(synth_cfg["train_seeds"], synth_cfg["test_seeds"]))
            if case not in {"open_loop_pe", "closed_loop"}:
                seeds = seeds[:3]
                if noise not in {0.0, 0.03}:
                    continue
            for method in methods:
                for train_seed, test_seed in seeds:
                    trial = run_synthetic_trial(case, method, train_seed, test_seed, float(noise))
                    trials.append(trial)
                    if trial["failed"]:
                        failures.append({
                            "provenance": "SYNTHETIC",
                            "case": case,
                            "method": method,
                            "train_seed": train_seed,
                            "reason": "FIT_FAILED",
                        })
    sil_results = []
    sil_bundle = {"available": False, "reason": "SIL_SKIPPED"}
    if include_sil:
        sil_cfg = config["sil"]
        archive = Path(__file__).resolve().parents[3] / sil_cfg["archive"]
        telemetry = Path(__file__).resolve().parents[3] / sil_cfg["telemetry"]
        sil_bundle = load_mavera_runs(archive, telemetry, sil_cfg["family_token"])
        if sil_bundle.get("available"):
            for method in synth_cfg["methods"]:
                result = run_sil_trial(
                    sil_bundle,
                    method,
                    sil_cfg["train_seed"],
                    sil_cfg["test_seed"],
                    sil_cfg["learning_arm"],
                    sil_cfg["adt_mode"],
                )
                sil_results.append(result)
                if not result.get("available") or not result["model"]["surge_fit"]["ok"]:
                    failures.append({
                        "provenance": "HYDRONOM_SIL",
                        "method": method,
                        "reason": result.get("reason", "FIT_FAILED"),
                    })
        else:
            failures.append({"provenance": "HYDRONOM_SIL", "reason": sil_bundle.get("reason")})

    report = {
        "package": "PROMETHEUS",
        "question": (
            "Which MAVERA dynamic parameters can be identified from known control "
            "inputs and measured motion observations?"
        ),
        "generated_utc": datetime.now(timezone.utc).isoformat(),
        "git_commit": git_commit(),
        "config": config,
        "synthetic": {
            "provenance": "SYNTHETIC",
            "n_trials": len(trials),
            "summary": summarize_synthetic(trials),
            "trials": trials,
        },
        "sil": {
            "provenance": "HYDRONOM_SIL",
            "available": bool(sil_bundle.get("available")),
            "n_runs": sil_bundle.get("n_runs"),
            "n_ticks": sil_bundle.get("n_ticks"),
            "reason": sil_bundle.get("reason"),
            "results": sil_results,
        },
        "failures": failures,
        "separation": "Synthetic trials and SIL results are stored in different objects.",
    }
    (output / "campaign.json").write_text(json.dumps(report, indent=2, default=_json_default), encoding="utf-8")
    _write_tables(report, output)
    compact = {
        "package": report["package"],
        "git_commit": report["git_commit"],
        "generated_utc": report["generated_utc"],
        "synthetic_summary": report["synthetic"]["summary"],
        "synthetic_n_trials": report["synthetic"]["n_trials"],
        "sil_available": report["sil"]["available"],
        "sil_n_runs": report["sil"]["n_runs"],
        "sil_n_ticks": report["sil"]["n_ticks"],
        "sil_published": [
            {
                "method": row.get("method"),
                "available": row.get("available"),
                "published": None if not row.get("available") else row["model"]["estimates_published"],
                "identifiability": None if not row.get("available") else {
                    k: v["status"] for k, v in row["model"]["identifiability"]["parameters"].items()
                },
                "holdout": row.get("holdout"),
            }
            for row in report["sil"]["results"]
        ],
        "failures": report["failures"],
        "separation": report["separation"],
    }
    (output / "summary.json").write_text(json.dumps(compact, indent=2, default=_json_default), encoding="utf-8")
    return report


def _json_default(value):
    if isinstance(value, (np.floating, np.integer)):
        return value.item()
    if isinstance(value, np.ndarray):
        return value.tolist()
    raise TypeError(type(value))


def _write_tables(report: dict, output: Path) -> None:
    synth_lines = [
        "provenance,case,method,train_seed,test_seed,noise,mass_est,mass_rel_error,lag_est,heldout_surge_rmse,failed"
    ]
    for trial in report["synthetic"]["trials"]:
        scores = trial["parameter_scores"]
        pub = trial["model"]["estimates_published"]
        synth_lines.append(",".join([
            "SYNTHETIC",
            trial["case"],
            trial["method"],
            str(trial["train_seed"]),
            str(trial["test_seed"]),
            str(trial["noise_speed_std"]),
            _csv(pub.get("effective_mass_kg")),
            _csv(scores["effective_mass_kg"]["relative_error"]),
            _csv(pub.get("actuator_lag_s")),
            _csv(trial["holdout"]["heldout_surge_accel_rmse"]),
            str(trial["failed"]),
        ]))
    (output / "synthetic_trials.csv").write_text("\n".join(synth_lines) + "\n", encoding="utf-8")
    sil_lines = [
        "provenance,method,train_run_id,test_run_id,mass_est,linear_drag_est,quad_drag_est,yaw_inertia_est,yaw_damping_est,lag_est,energy_coeff_est,heldout_surge_rmse"
    ]
    for row in report["sil"]["results"]:
        if not row.get("available"):
            sil_lines.append(",".join(["HYDRONOM_SIL", row["method"], "", "", "", "", "", "", "", "", "", ""]))
            continue
        pub = row["model"]["estimates_published"]
        sil_lines.append(",".join([
            "HYDRONOM_SIL",
            row["method"],
            row["train_run_id"],
            row["test_run_id"],
            _csv(pub.get("effective_mass_kg")),
            _csv(pub.get("linear_drag_ns_m")),
            _csv(pub.get("quadratic_drag")),
            _csv(pub.get("yaw_inertia_kgm2")),
            _csv(pub.get("yaw_damping_nms_rad")),
            _csv(pub.get("actuator_lag_s")),
            _csv(pub.get("energy_consumption_coefficient")),
            _csv(row["holdout"]["heldout_surge_accel_rmse"]),
        ]))
    (output / "sil_trials.csv").write_text("\n".join(sil_lines) + "\n", encoding="utf-8")
    (output / "failures.json").write_text(json.dumps(report["failures"], indent=2), encoding="utf-8")


def _csv(value) -> str:
    if value is None:
        return ""
    return str(value)
