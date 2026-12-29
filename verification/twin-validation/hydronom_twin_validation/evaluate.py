"""Evaluate PredictiveRolloutEngine forecasts against published SIL records."""

from __future__ import annotations

import csv
import json
import math
import os
import subprocess
import tempfile
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Optional

from .acceptance import decide
from .constants import (
    AC20,
    ADT_MODE_LABEL,
    BASE_SHA,
    CALIBRATION_SEEDS,
    EVALUATION_SEEDS,
    HORIZONS_S,
    LEGACY_STAGE_B,
    ORIGIN_STRIDE_S,
    PACKAGE_ROOT,
    TICK_DT_S,
    V2_PRODUCER_SHA,
    V2_STAGE_B,
)
from .io_campaign import (
    dynamics_override_for_run,
    env_current,
    index_telemetry,
    load_campaign_csv,
    load_json,
    load_raw_ticks,
    load_telemetry,
    profile_dir_for,
)
from .metrics import (
    altitude_m_from_z,
    depth_m_from_z,
    finite,
    heading_error_deg,
    mean,
    missing_reference_ratio,
    position_error_m,
    rmse,
    velocity_error_mps,
)
from .plots import write_reliability_svg, write_rmse_svg
from .reconstruct import finite_difference, horizontal_estimate_valid, yaw_rate_deg_s
from .research import answer_questions
from .uncertainty import empirical_half_width, evaluate_interval


def git_head(repo: Path) -> str:
    try:
        return subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=repo, text=True).strip()
    except Exception:
        return "unknown"


def find_rollout_dll() -> Path:
    candidates = [
        PACKAGE_ROOT / "rollout/bin/Release/net8.0/hydronom-twin-rollout.dll",
        PACKAGE_ROOT / "rollout/bin/Debug/net8.0/hydronom-twin-rollout.dll",
    ]
    for path in candidates:
        if path.is_file():
            return path
    raise FileNotFoundError("Build verification/twin-validation/TwinValidation.sln before evaluation.")


def _nearest_index(times: list[float], target: float, tol: float) -> Optional[int]:
    best_i = None
    best_d = None
    for i, t in enumerate(times):
        d = abs(t - target)
        if best_d is None or d < best_d:
            best_d = d
            best_i = i
    if best_i is None or best_d is None or best_d > tol:
        return None
    return best_i


def _series_from_raw(rows: list[dict]) -> dict:
    return {
        "t": [float(r["simTimeSec"]) for r in rows],
        "est": [(finite(r.get("estX")), finite(r.get("estY")), finite(r.get("estZ"))) for r in rows],
        "truth": [(finite(r.get("posX")), finite(r.get("posY")), finite(r.get("posZ"))) for r in rows],
        "est_yaw": [finite(r.get("estYawDeg")) for r in rows],
        "truth_yaw": [finite(r.get("yawDeg")) for r in rows],
        "fx": [finite(r.get("achievedFx")) for r in rows],
        "fy": [finite(r.get("achievedFy")) for r in rows],
        "fz": [finite(r.get("achievedFz")) for r in rows],
        "tz": [finite(r.get("achievedTz")) for r in rows],
        "energy": [finite(r.get("energyStepWh")) for r in rows],
        "source": "raw_ticks_0.05s",
    }


def _series_from_telemetry(run: dict) -> dict:
    samples = run.get("samples") or []
    est, truth, est_yaw, truth_yaw, fx, fy, fz, tz, energy, times = [], [], [], [], [], [], [], [], [], []
    for s in samples:
        times.append(float(s["simTimeSec"]))
        es = s.get("estimatedState") or {}
        tr = s.get("truth") or {}
        est.append((finite(es.get("x", s.get("estX"))), finite(es.get("y", s.get("estY"))), finite(es.get("z", s.get("estZ")))))
        truth.append((finite(tr.get("x")), finite(tr.get("y")), finite(tr.get("z"))))
        est_yaw.append(finite(es.get("yawDeg")))
        truth_yaw.append(finite(tr.get("yawDeg")))
        vo = s.get("virtualOutput") or s.get("hydroLinkCommand") or {}
        fx.append(finite(vo.get("fx")))
        fy.append(finite(vo.get("fy")))
        fz.append(finite(vo.get("fz")))
        tz.append(finite(vo.get("tz")))
        energy.append(finite(s.get("energyStepWh")))
    return {
        "t": times,
        "est": est,
        "truth": truth,
        "est_yaw": est_yaw,
        "truth_yaw": truth_yaw,
        "fx": fx,
        "fy": fy,
        "fz": fz,
        "tz": tz,
        "energy": energy,
        "truth_vel": [
            (finite((s.get("truth") or {}).get("vx")), finite((s.get("truth") or {}).get("vy")), finite((s.get("truth") or {}).get("vz")))
            for s in samples
        ],
        "source": "telemetry_0.5s",
    }


def _vel_at(series: dict, i: int, key: str) -> tuple[Optional[float], Optional[float], Optional[float]]:
    if i <= 0:
        return None, None, None
    dt = series["t"][i] - series["t"][i - 1]
    prev = series[key][i - 1]
    cur = series[key][i]
    return (
        finite_difference(prev[0], cur[0], dt),
        finite_difference(prev[1], cur[1], dt),
        finite_difference(prev[2], cur[2], dt),
    )


def build_requests(
    campaign_id: str,
    run_meta: dict,
    series: dict,
    artifact_dir: Path,
    angular_unit_mode: str,
) -> tuple[list[dict], list[dict]]:
    family = run_meta["family"]
    times = series["t"]
    if len(times) < 3:
        return [], []
    t0 = times[0]
    t_end = times[-1]
    east, north = env_current(run_meta)
    profile_dir = str(profile_dir_for(family))
    dynamics = dynamics_override_for_run(run_meta, artifact_dir)
    requests = []
    origins = []
    origin_t = math.ceil(t0 / ORIGIN_STRIDE_S) * ORIGIN_STRIDE_S
    tol = 0.5 * (times[1] - times[0] if len(times) > 1 else TICK_DT_S) + 1e-6
    while origin_t <= t_end + 1e-9:
        i = _nearest_index(times, origin_t, tol)
        origin_t += ORIGIN_STRIDE_S
        if i is None or i == 0:
            continue
        est = series["est"][i]
        yaw = series["est_yaw"][i]
        vx, vy, vz = _vel_at(series, i, "est")
        yaw_rate = yaw_rate_deg_s(series["est_yaw"][i - 1], series["est_yaw"][i], times[i] - times[i - 1])
        fx, fy, fz, tz = series["fx"][i], series["fy"][i], series["fz"][i], series["tz"][i]
        if None in est or yaw is None or None in (vx, vy, vz, yaw_rate, fx, fy, fz, tz):
            continue
        horiz_ok = horizontal_estimate_valid(family, est[0], est[1])
        # Twin input uses recorded estimates. Derun placeholder XY is kept as recorded
        # and later excluded from estimate-referenced horizontal metrics.
        for horizon in HORIZONS_S:
            future_t = times[i] + horizon
            j = _nearest_index(times, future_t, tol)
            origin = {
                "campaign_id": campaign_id,
                "run_id": run_meta["run_id"],
                "family": family,
                "seed": int(run_meta["seed"]),
                "learning_arm": run_meta["learning_arm"],
                "adt_mode": run_meta["adt_mode"],
                "adt_mode_label": ADT_MODE_LABEL.get(run_meta["adt_mode"], run_meta["adt_mode"]),
                "horizon_s": horizon,
                "origin_time_s": times[i],
                "origin_index": i,
                "future_index": j,
                "has_future_reference": j is not None,
                "horizontal_estimate_valid": horiz_ok,
                "split": "calibration" if int(run_meta["seed"]) in CALIBRATION_SEEDS else "evaluation",
                "series_source": series["source"],
            }
            origins.append(origin)
            if j is None:
                continue
            req_id = f"{run_meta['run_id']}|{times[i]:.3f}|{horizon:.1f}|{angular_unit_mode}"
            origin["request_id"] = req_id
            req = {
                "id": req_id,
                "profileDir": profile_dir,
                "seed": int(run_meta["seed"]),
                "horizonSeconds": horizon,
                "angularUnitMode": angular_unit_mode,
                "x": est[0],
                "y": est[1],
                "z": est[2],
                "yawDeg": yaw,
                "vx": vx,
                "vy": vy,
                "vz": vz,
                "yawRateDegPerSec": yaw_rate,
                "fx": fx,
                "fy": fy,
                "fz": fz,
                "tz": tz,
                "currentEastMps": east,
                "currentNorthMps": north,
            }
            if dynamics is not None:
                req["dynamics"] = dynamics
            requests.append(req)
    return requests, origins


def run_engine(requests: list[dict], workdir: Path) -> dict[str, dict]:
    if not requests:
        return {}
    inp = workdir / "requests.jsonl"
    out = workdir / "predictions.jsonl"
    with inp.open("w", encoding="utf-8") as handle:
        for req in requests:
            handle.write(json.dumps(req, ensure_ascii=True) + "\n")
    dll = find_rollout_dll()
    env = os.environ.copy()
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    subprocess.check_call(["dotnet", str(dll), "--input", str(inp), "--output", str(out)], env=env)
    preds = {}
    with out.open(encoding="utf-8") as handle:
        for line in handle:
            row = json.loads(line)
            preds[row["id"]] = row
    return preds


def _energy_over_horizon(series: dict, i: int, j: int) -> Optional[float]:
    vals = series["energy"][i + 1 : j + 1]
    if not vals or any(v is None for v in vals):
        return None
    return sum(vals)  # type: ignore[arg-type]


def score_origins(origins: list[dict], preds: dict[str, dict], series_by_run: dict[str, dict]) -> list[dict]:
    scored = []
    for origin in origins:
        series = series_by_run[origin["run_id"]]
        row = dict(origin)
        if not origin["has_future_reference"]:
            row["scored"] = False
            row["skip_reason"] = "insufficient_future_reference"
            scored.append(row)
            continue
        pred = preds.get(origin.get("request_id", ""))
        if pred is None:
            row["scored"] = False
            row["skip_reason"] = "missing_engine_output"
            scored.append(row)
            continue
        row["predictor"] = pred.get("predictor", "PredictiveRolloutEngine")
        row["forecast_valid"] = bool(pred.get("forecastValid"))
        row["engine_status"] = pred.get("engineStatus")
        row["candidate_status"] = pred.get("candidateStatus")
        row["engine_reason"] = pred.get("reason")
        if not row["forecast_valid"]:
            row["scored"] = False
            row["skip_reason"] = "forecast_invalid"
            scored.append(row)
            continue
        i = origin["origin_index"]
        j = origin["future_index"]
        pred_pos = (pred.get("predX"), pred.get("predY"), pred.get("predZ"))
        pred_vel = (pred.get("predVx"), pred.get("predVy"), pred.get("predVz"))
        est_pos = series["est"][j]
        truth_pos = series["truth"][j]
        family = origin["family"]
        axes_est = (2,) if not origin["horizontal_estimate_valid"] else (0, 1, 2)
        row["position_error_estimate_m"] = position_error_m(pred_pos, est_pos, axes_est)
        row["position_error_physics_m"] = position_error_m(pred_pos, truth_pos, (0, 1, 2))
        row["position_reference_estimate"] = "vertical_only_placeholder_xy" if axes_est == (2,) else "estimate"
        row["position_reference_physics"] = "physics_truth"
        est_vel = _vel_at(series, j, "est")
        truth_vel = series.get("truth_vel")[j] if series.get("truth_vel") else _vel_at(series, j, "truth")
        row["velocity_error_estimate_mps"] = None if None in est_vel else velocity_error_mps(pred_vel, est_vel)
        row["velocity_error_physics_mps"] = None if None in truth_vel else velocity_error_mps(pred_vel, truth_vel)
        row["velocity_reference_note"] = "reconstructed_finite_difference; archive has no body velocity"
        row["heading_error_estimate_deg"] = heading_error_deg(pred.get("predYawDeg"), series["est_yaw"][j])
        row["heading_error_physics_deg"] = heading_error_deg(pred.get("predYawDeg"), series["truth_yaw"][j])
        depth_pred = depth_m_from_z(pred.get("predZ"), family)
        depth_truth = depth_m_from_z(truth_pos[2], family)
        depth_est = depth_m_from_z(est_pos[2], family)
        row["depth_error_physics_m"] = None if depth_pred is None or depth_truth is None else abs(depth_pred - depth_truth)
        row["depth_error_estimate_m"] = None if depth_pred is None or depth_est is None else abs(depth_pred - depth_est)
        alt_pred = altitude_m_from_z(pred.get("predZ"), family)
        alt_truth = altitude_m_from_z(truth_pos[2], family)
        alt_est = altitude_m_from_z(est_pos[2], family)
        row["altitude_error_physics_m"] = None if alt_pred is None or alt_truth is None else abs(alt_pred - alt_truth)
        row["altitude_error_estimate_m"] = None if alt_pred is None or alt_est is None else abs(alt_pred - alt_est)
        ref_energy = _energy_over_horizon(series, i, j)
        pred_energy = finite(pred.get("predictedEnergyWh"))
        row["energy_error_wh"] = None if pred_energy is None or ref_energy is None else pred_energy - ref_energy
        row["energy_reference"] = "sum_of_recorded_energyStepWh"
        row["pred_x"] = pred.get("predX")
        row["ref_est_x"] = est_pos[0]
        row["ref_truth_x"] = truth_pos[0]
        row["scored"] = row["position_error_physics_m"] is not None
        row["skip_reason"] = None if row["scored"] else "nonfinite_reference"
        scored.append(row)
    return scored


def _group_metric(rows: list[dict], key: str) -> Optional[float]:
    vals = [r[key] for r in rows if r.get("scored") and r.get(key) is not None]
    if key.endswith("_deg") or "error" in key or key.endswith("_m") or key.endswith("_mps") or key.endswith("_wh"):
        if "bias" in key:
            return mean(vals)
        if key.startswith("energy_error"):
            return rmse(vals) if vals else None
        return rmse([abs(v) for v in vals]) if vals and key.startswith("heading") else (rmse(vals) if vals else None)
    return mean(vals) if vals else None


def summarize(scored: list[dict], campaign_id: str) -> dict:
    origins = len(scored)
    missing = sum(1 for r in scored if r.get("skip_reason") == "insufficient_future_reference")
    invalid = sum(1 for r in scored if r.get("skip_reason") == "forecast_invalid")
    attempted = origins - missing
    valid = sum(1 for r in scored if r.get("forecast_valid"))
    by_horizon = {}
    for horizon in HORIZONS_S:
        subset = [r for r in scored if r["horizon_s"] == horizon]
        scored_h = [r for r in subset if r.get("scored")]
        miss_h = sum(1 for r in subset if r.get("skip_reason") == "insufficient_future_reference")
        cal = [r["position_error_physics_m"] for r in scored_h if r["split"] == "calibration" and r.get("position_error_physics_m") is not None]
        ev = [r["position_error_physics_m"] for r in scored_h if r["split"] == "evaluation" and r.get("position_error_physics_m") is not None]
        interval = empirical_half_width(cal)
        coverage = evaluate_interval(ev, interval)
        by_horizon[str(horizon)] = {
            "n_origins": len(subset),
            "n_scored": len(scored_h),
            "missing_reference_ratio": missing_reference_ratio(miss_h, len(subset) if subset else 0),
            "forecast_validity": None if (len(subset) - miss_h) == 0 else sum(1 for r in subset if r.get("forecast_valid")) / (len(subset) - miss_h),
            "position_rmse_physics_m": rmse([r["position_error_physics_m"] for r in scored_h if r.get("position_error_physics_m") is not None]),
            "position_rmse_estimate_m": rmse([r["position_error_estimate_m"] for r in scored_h if r.get("position_error_estimate_m") is not None]),
            "velocity_rmse_physics_mps": rmse([r["velocity_error_physics_mps"] for r in scored_h if r.get("velocity_error_physics_mps") is not None]),
            "velocity_rmse_estimate_mps": rmse([r["velocity_error_estimate_mps"] for r in scored_h if r.get("velocity_error_estimate_mps") is not None]),
            "heading_rmse_physics_deg": rmse([r["heading_error_physics_deg"] for r in scored_h if r.get("heading_error_physics_deg") is not None]),
            "heading_rmse_estimate_deg": rmse([r["heading_error_estimate_deg"] for r in scored_h if r.get("heading_error_estimate_deg") is not None]),
            "depth_rmse_physics_m": rmse([r["depth_error_physics_m"] for r in scored_h if r.get("depth_error_physics_m") is not None]),
            "altitude_rmse_physics_m": rmse([r["altitude_error_physics_m"] for r in scored_h if r.get("altitude_error_physics_m") is not None]),
            "energy_rmse_wh": rmse([r["energy_error_wh"] for r in scored_h if r.get("energy_error_wh") is not None]),
            "position_bias_physics_x_m": mean([r["pred_x"] - r["ref_truth_x"] for r in scored_h if r.get("pred_x") is not None and r.get("ref_truth_x") is not None]),
            "uncertainty": coverage,
            "calibration_n": len(cal),
            "evaluation_n": len(ev),
        }

    slices = {}
    for arm in ("Fixed", "Passive", "Active"):
        for mode in ("Disabled", "Shadow", "PredictiveAdvisory"):
            key = f"{arm}|{ADT_MODE_LABEL[mode]}"
            subset = [r for r in scored if r.get("scored") and r["learning_arm"] == arm and r["adt_mode"] == mode and r["horizon_s"] == 4.0]
            slices[key] = {
                "learning_arm": arm,
                "adt_mode": mode,
                "adt_mode_label": ADT_MODE_LABEL[mode],
                "n": len(subset),
                "position_rmse_physics_m": rmse([r["position_error_physics_m"] for r in subset if r.get("position_error_physics_m") is not None]),
                "position_rmse_estimate_m": rmse([r["position_error_estimate_m"] for r in subset if r.get("position_error_estimate_m") is not None]),
            }

    family_4s = {}
    family_by_horizon = {}
    family_acceptance = {}
    for family in sorted({r["family"] for r in scored}):
        family_by_horizon[family] = {}
        for horizon in HORIZONS_S:
            subset = [r for r in scored if r.get("scored") and r["family"] == family and r["horizon_s"] == horizon]
            family_by_horizon[family][str(horizon)] = {
                "n": len(subset),
                "position_rmse_physics_m": rmse([r["position_error_physics_m"] for r in subset if r.get("position_error_physics_m") is not None]),
                "position_rmse_estimate_m": rmse([r["position_error_estimate_m"] for r in subset if r.get("position_error_estimate_m") is not None]),
                "heading_rmse_physics_deg": rmse([r["heading_error_physics_deg"] for r in subset if r.get("heading_error_physics_deg") is not None]),
            }
        subset4 = [r for r in scored if r.get("scored") and r["family"] == family and r["horizon_s"] == 4.0]
        family_4s[family] = rmse([r["position_error_physics_m"] for r in subset4 if r.get("position_error_physics_m") is not None])
        eval4 = [r for r in subset4 if r["split"] == "evaluation"]
        eval_rmse = rmse([r["position_error_physics_m"] for r in eval4 if r.get("position_error_physics_m") is not None])
        reasons = ["seed_count_below_10"]
        status = "RESEARCH_ONLY"
        if eval_rmse is None:
            reasons.append("position_rmse_unmeasured")
        elif eval_rmse > 5.0:
            reasons.append("position_rmse_physics_above_5m")
            status = "REJECT"
        family_acceptance[family] = {
            "campaign_id": f"{campaign_id}:{family}",
            "status": status,
            "reasons": reasons,
            "evaluation_position_rmse_physics_m": eval_rmse,
            "promotion_to_runtime": False,
        }

    eval_4s = by_horizon["4.0"]
    acceptance = decide(
        n_seeds=3,
        eval_position_rmse_m=eval_4s["position_rmse_physics_m"],
        coverage=eval_4s["uncertainty"].get("coverage"),
        missing_reference_ratio=eval_4s["missing_reference_ratio"],
        forecast_validity=eval_4s["forecast_validity"],
        used_placeholder_horizontal_estimate=False,
        campaign_id=campaign_id,
    )
    return {
        "campaign_id": campaign_id,
        "n_origin_horizon_rows": origins,
        "missing_reference_ratio": missing_reference_ratio(missing, origins),
        "forecast_validity": None if attempted == 0 else valid / attempted,
        "invalid_forecasts": invalid,
        "by_horizon": by_horizon,
        "learning_x_twin_mode_4s": slices,
        "family_position_rmse_physics_4s": family_4s,
        "family_by_horizon": family_by_horizon,
        "family_acceptance": family_acceptance,
        "acceptance": acceptance,
        "pooled_rmse_note": "Pooled RMSE mixes families. Demirag runs are short, so 15 s and 30 s pooled scores drop the aerial family. Read family_by_horizon before using a pooled number.",
        "references": {
            "estimate": "recorded estimated pose; Derun horizontal estimate excluded when placeholder zeros",
            "physics_truth": "recorded posX/posY/posZ and yawDeg",
            "velocity": "finite difference of recorded pose; body velocity is not archived",
            "energy": "sum of recorded energyStepWh versus PredictiveRolloutEngine PredictedEnergyWh",
        },
    }


def evaluate_campaign(
    campaign_id: str,
    evidence_dir: Path,
    output_dir: Path,
    use_raw_ticks: bool,
    angular_unit_mode: str = "production_main_deg_as_rad",
) -> dict:
    csv_rows = load_campaign_csv(evidence_dir / "campaign_runs.csv")
    telemetry = load_telemetry(evidence_dir / "telemetry_runs_v1.json")
    meta = index_telemetry(telemetry)
    raw = load_raw_ticks(evidence_dir / "raw_ticks_all_runs.jsonl.gz") if use_raw_ticks else {}
    artifact_dir = evidence_dir / "model_artifacts"

    series_by_run = {}
    all_requests = []
    all_origins = []
    for row in csv_rows:
        run_id = row["run_id"]
        run_meta = meta.get(run_id)
        if run_meta is None:
            continue
        if use_raw_ticks:
            if run_id not in raw:
                continue
            series = _series_from_raw(raw[run_id])
        else:
            series = _series_from_telemetry(run_meta)
        series_by_run[run_id] = series
        reqs, origins = build_requests(campaign_id, run_meta, series, artifact_dir, angular_unit_mode)
        all_requests.extend(reqs)
        all_origins.extend(origins)

    output_dir.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="athena-twin-") as tmp:
        preds = run_engine(all_requests, Path(tmp))
    scored = score_origins(all_origins, preds, series_by_run)
    summary = summarize(scored, campaign_id)
    summary["provenance"] = {
        "evaluation_commit": git_head(PACKAGE_ROOT.parents[1]),
        "base_sha": BASE_SHA,
        "producer_sha": V2_PRODUCER_SHA if campaign_id.startswith("v2") else None,
        "predictor": "PredictiveRolloutEngine",
        "force_input": "recorded achieved wrench held constant over the horizon",
        "force_input_note": "Production SilReserve uses a desired-speed heuristic. Desired speed is not archived, so this evaluation drives the real engine with recorded achieved forces and labels that contract.",
        "initial_velocity": "finite difference of recorded estimates",
        "angular_unit_mode": angular_unit_mode,
        "origin_stride_s": ORIGIN_STRIDE_S,
        "calibration_seeds": list(CALIBRATION_SEEDS),
        "evaluation_seeds": list(EVALUATION_SEEDS),
        "horizons_s": list(HORIZONS_S),
        "n_requests": len(all_requests),
        "generated_utc": datetime.now(timezone.utc).isoformat(),
    }

    # Compact tables only. Per-sample scores stay out of the repository.
    (output_dir / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=True) + "\n", encoding="utf-8")
    _write_horizon_csv(output_dir / "metrics_by_horizon.csv", summary)
    _write_slice_csv(output_dir / "metrics_by_arm_mode_4s.csv", summary)
    _write_family_csv(output_dir / "metrics_by_family_horizon.csv", summary)
    horizons = list(HORIZONS_S)
    write_reliability_svg(
        output_dir / "calibration_coverage.svg",
        f"{campaign_id} 90% interval coverage (evaluation split)",
        horizons,
        [summary["by_horizon"][str(h)]["uncertainty"].get("coverage") for h in horizons],
        0.90,
    )
    write_rmse_svg(
        output_dir / "position_rmse_by_horizon.svg",
        f"{campaign_id} position RMSE",
        horizons,
        {
            "physics truth": [summary["by_horizon"][str(h)]["position_rmse_physics_m"] for h in horizons],
            "estimate": [summary["by_horizon"][str(h)]["position_rmse_estimate_m"] for h in horizons],
        },
    )
    return summary


def _write_horizon_csv(path: Path, summary: dict) -> None:
    fields = [
        "horizon_s",
        "n_origins",
        "n_scored",
        "missing_reference_ratio",
        "forecast_validity",
        "position_rmse_physics_m",
        "position_rmse_estimate_m",
        "velocity_rmse_physics_mps",
        "velocity_rmse_estimate_mps",
        "heading_rmse_physics_deg",
        "heading_rmse_estimate_deg",
        "depth_rmse_physics_m",
        "altitude_rmse_physics_m",
        "energy_rmse_wh",
        "position_bias_physics_x_m",
        "coverage",
        "calibration_error",
        "half_width_m",
        "uncertainty_status",
    ]
    with path.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=fields)
        writer.writeheader()
        for horizon, row in summary["by_horizon"].items():
            unc = row["uncertainty"]
            writer.writerow(
                {
                    "horizon_s": horizon,
                    "n_origins": row["n_origins"],
                    "n_scored": row["n_scored"],
                    "missing_reference_ratio": row["missing_reference_ratio"],
                    "forecast_validity": row["forecast_validity"],
                    "position_rmse_physics_m": row["position_rmse_physics_m"],
                    "position_rmse_estimate_m": row["position_rmse_estimate_m"],
                    "velocity_rmse_physics_mps": row["velocity_rmse_physics_mps"],
                    "velocity_rmse_estimate_mps": row["velocity_rmse_estimate_mps"],
                    "heading_rmse_physics_deg": row["heading_rmse_physics_deg"],
                    "heading_rmse_estimate_deg": row["heading_rmse_estimate_deg"],
                    "depth_rmse_physics_m": row["depth_rmse_physics_m"],
                    "altitude_rmse_physics_m": row["altitude_rmse_physics_m"],
                    "energy_rmse_wh": row["energy_rmse_wh"],
                    "position_bias_physics_x_m": row["position_bias_physics_x_m"],
                    "coverage": unc.get("coverage"),
                    "calibration_error": unc.get("calibration_error"),
                    "half_width_m": unc.get("half_width"),
                    "uncertainty_status": unc.get("status"),
                }
            )


def _write_slice_csv(path: Path, summary: dict) -> None:
    fields = ["learning_arm", "adt_mode", "adt_mode_label", "n", "position_rmse_physics_m", "position_rmse_estimate_m"]
    with path.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=fields)
        writer.writeheader()
        for row in summary["learning_x_twin_mode_4s"].values():
            writer.writerow(row)


def _write_family_csv(path: Path, summary: dict) -> None:
    fields = ["family", "horizon_s", "n", "position_rmse_physics_m", "position_rmse_estimate_m", "heading_rmse_physics_deg"]
    with path.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=fields)
        writer.writeheader()
        for family, horizons in summary.get("family_by_horizon", {}).items():
            for horizon, row in horizons.items():
                writer.writerow({"family": family, "horizon_s": horizon, **row})


def inventory_ac20() -> dict:
    rows = load_campaign_csv(AC20 / "ac20_campaign_cells.csv")
    completed = sum(1 for r in rows if r["mission_completed"] == "True")
    return {
        "campaign_id": "ac20_450",
        "n": len(rows),
        "mission_completed_true": completed,
        "note": "AC20 is a 45-tick identification window. It is not mixed with the 135-run campaigns. No raw tick archive is published, so horizon forecasts are not reconstructed from AC20.",
        "heldout_pos_rmse_mean_by_arm": {
            arm: mean([float(r["pos_rmse_m"]) for r in rows if r["learning_arm"] == arm])
            for arm in ("Fixed", "Passive", "Active")
        },
        "reference": "campaign-recorded pos_rmse_m; ATHENA Phase 1 states held-out RMSE is relative to estimates",
    }


def inventory_legacy() -> dict:
    rows = load_campaign_csv(LEGACY_STAGE_B / "campaign_runs.csv")
    completed = sum(1 for r in rows if r["mission_completed"] == "True")
    timeout = sum(1 for r in rows if r["terminal_status"] == "MissionTimeout")
    return {
        "campaign_id": "legacy_stage_b_135",
        "n": len(rows),
        "mission_completed": completed,
        "mission_timeout": timeout,
        "raw_ticks_present": (LEGACY_STAGE_B / "raw_ticks_all_runs.jsonl.gz").is_file(),
        "note": "Kept separate from v2 Stage B. Timeout rows remain in the denominator.",
    }
