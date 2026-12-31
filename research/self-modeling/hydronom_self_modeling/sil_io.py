"""Load real Hydronom SIL ticks. Truth pose fields are never used as observations."""

from __future__ import annotations

import gzip
import json
from collections import defaultdict
from pathlib import Path

import numpy as np

from .missing import MISSING, as_measured


FORBIDDEN_TRUTH = ("posX", "posY", "posZ", "yawDeg")
OBSERVATION_POSE = ("estX", "estY", "estYawDeg")


def repo_root() -> Path:
    return Path(__file__).resolve().parents[3]


def default_archive() -> Path:
    return repo_root() / "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/raw_ticks_all_runs.jsonl.gz"


def default_telemetry() -> Path:
    return repo_root() / "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/telemetry_runs_v1.json"


def _unwrap_deg(values: np.ndarray) -> np.ndarray:
    rad = np.deg2rad(values)
    return np.unwrap(rad)


def _moving_average(values: np.ndarray, window: int) -> np.ndarray:
    if window <= 1:
        return np.asarray(values, dtype=float)
    kernel = np.ones(window, dtype=float) / window
    pad = window // 2
    padded = np.pad(np.asarray(values, dtype=float), (pad, pad), mode="edge")
    return np.convolve(padded, kernel, mode="valid")[: len(values)]


def ticks_to_observation(ticks: list[dict], run_meta: dict | None = None, smooth_window: int = 5) -> dict:
    if len(ticks) < 3:
        raise ValueError("short SIL record")
    ticks = sorted(ticks, key=lambda row: row["tick"])
    t = np.array([row["simTimeSec"] for row in ticks], dtype=float)
    dt = float(np.median(np.diff(t)))
    est_x_raw = np.array([row["estX"] for row in ticks], dtype=float)
    est_y_raw = np.array([row["estY"] for row in ticks], dtype=float)
    yaw_raw = _unwrap_deg(np.array([row["estYawDeg"] for row in ticks], dtype=float))
    # Estimated pose is noisy. A documented moving-average is applied before
    # differentiation. Raw finite differences remain available as a diagnostic.
    est_x = _moving_average(est_x_raw, smooth_window)
    est_y = _moving_average(est_y_raw, smooth_window)
    yaw = _moving_average(yaw_raw, smooth_window)
    vx = np.gradient(est_x, t)
    vy = np.gradient(est_y, t)
    surge = vx * np.cos(yaw) + vy * np.sin(yaw)
    yaw_rate = np.gradient(yaw, t)
    vx_raw = np.gradient(est_x_raw, t)
    vy_raw = np.gradient(est_y_raw, t)
    surge_raw = vx_raw * np.cos(yaw_raw) + vy_raw * np.sin(yaw_raw)
    fx_cmd = np.array([row["desiredFx"] for row in ticks], dtype=float)
    tz_cmd = np.array([row["desiredTz"] for row in ticks], dtype=float)
    energy = np.array([row["energyStepWh"] for row in ticks], dtype=float)
    # Achieved wrench is a SIL channel, stored separately and not used in the
    # primary command+motion identification path.
    fx_ach = np.array([row.get("achievedFx", np.nan) for row in ticks], dtype=float)
    tz_ach = np.array([row.get("achievedTz", np.nan) for row in ticks], dtype=float)
    truth_present = all(field in ticks[0] for field in FORBIDDEN_TRUTH)
    return {
        "t": t,
        "u": surge,
        "r": yaw_rate,
        "yaw": yaw,
        "x": est_x,
        "y": est_y,
        "u_unsmoothed": surge_raw,
        "smooth_window": smooth_window,
        "fx_cmd": fx_cmd,
        "tz_cmd": tz_cmd,
        "energy_wh": energy,
        "fx_achieved": None,
        "tz_achieved": None,
        "fx_achieved_secondary": fx_ach,
        "tz_achieved_secondary": tz_ach,
        "dt": dt,
        "valid": np.ones(len(ticks), dtype=bool),
        "wrench_observed": False,
        "provenance": "HYDRONOM_SIL",
        "run_id": ticks[0]["run_id"],
        "truth_fields_present_but_unused": truth_present,
        "observation_pose_fields": list(OBSERVATION_POSE),
        "forbidden_truth_fields": list(FORBIDDEN_TRUTH),
        "run_meta": run_meta or {},
        "body_rates_source": "smoothed_finite_difference_of_estimated_pose",
        "current_measured_in_ticks": False,
    }


def load_mavera_runs(
    archive: Path | None = None,
    telemetry: Path | None = None,
    family_token: str = "Mavera_USV",
) -> dict:
    archive = Path(archive) if archive else default_archive()
    telemetry = Path(telemetry) if telemetry else default_telemetry()
    if not archive.is_file():
        return {
            "available": False,
            "reason": "SIL_ARCHIVE_MISSING",
            "archive": str(archive),
            "runs": {},
        }
    grouped: dict[str, list] = defaultdict(list)
    with gzip.open(archive, "rt", encoding="utf-8") as stream:
        for line in stream:
            row = json.loads(line)
            if family_token in row.get("run_id", ""):
                grouped[row["run_id"]].append(row)
    meta_by_id = {}
    if telemetry.is_file():
        records = json.loads(telemetry.read_text(encoding="utf-8"))
        for rec in records:
            if rec.get("family") == family_token:
                meta_by_id[rec["run_id"]] = {
                    "seed": rec.get("seed"),
                    "learning_arm": rec.get("learning_arm"),
                    "adt_mode": rec.get("adt_mode"),
                    "scenario_id": rec.get("scenario_id"),
                    "git_commit_sha": rec.get("git_commit_sha"),
                    "provenance": rec.get("provenance"),
                    "environment": rec.get("environment"),
                    "profile_digest": rec.get("profile_digest"),
                    "split": rec.get("split"),
                    "energy_wh": rec.get("energy_wh"),
                    "missionCompleted": rec.get("missionCompleted"),
                }
    runs = {}
    for run_id, ticks in grouped.items():
        runs[run_id] = ticks_to_observation(ticks, meta_by_id.get(run_id))
    return {
        "available": True,
        "archive": str(archive),
        "n_runs": len(runs),
        "n_ticks": int(sum(len(v["t"]) for v in runs.values())),
        "runs": runs,
        "telemetry_available": telemetry.is_file(),
    }


def select_run(bundle: dict, seed: int, arm: str = "Fixed", mode: str = "Disabled") -> dict | None:
    for obs in bundle.get("runs", {}).values():
        meta = obs.get("run_meta") or {}
        if meta.get("seed") == seed and meta.get("learning_arm") == arm and meta.get("adt_mode") == mode:
            return obs
    return None


def sil_limitations(obs: dict) -> dict:
    env = (obs.get("run_meta") or {}).get("environment") or {}
    return {
        "closed_loop": True,
        "body_rates_directly_logged": False,
        "body_rates_source": obs.get("body_rates_source"),
        "truth_pose_used": False,
        "current_east_mps": as_measured(env.get("CurrentEastMps")),
        "current_north_mps": as_measured(env.get("CurrentNorthMps")),
        "current_in_tick_observations": False,
        "independent_force_reference": False,
        "command_units_assumed_newton": True,
        "energy_is_runtime_accounting": True,
        "producer_commit": (obs.get("run_meta") or {}).get("git_commit_sha"),
        "missing_surge_mps_in_exporter": True,
        "note": (
            "P05 recorded that Intelligence Lab exporters omit surge_mps and yaw_rad_s. "
            "This prototype reconstructs rates from estimated pose finite differences."
        ),
    }
