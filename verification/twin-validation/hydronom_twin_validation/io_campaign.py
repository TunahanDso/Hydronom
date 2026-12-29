"""Load published campaign records. Missing archives stay missing."""

from __future__ import annotations

import csv
import gzip
import json
from collections import defaultdict
from pathlib import Path
from typing import Any, Optional

from .constants import FAMILY_PROFILE_DIR, PROFILE_ROOT
from .metrics import finite


def load_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def load_campaign_csv(path: Path) -> list[dict]:
    with path.open(encoding="utf-8-sig", newline="") as handle:
        return list(csv.DictReader(handle))


def load_telemetry(path: Path) -> list[dict]:
    return load_json(path)


def load_raw_ticks(path: Path) -> dict[str, list[dict]]:
    by_run: dict[str, list[dict]] = defaultdict(list)
    with gzip.open(path, "rt", encoding="utf-8-sig") as handle:
        for line in handle:
            row = json.loads(line)
            by_run[row["run_id"]].append(row)
    for rows in by_run.values():
        rows.sort(key=lambda r: (r["tick"], r["simTimeSec"]))
    return dict(by_run)


def index_telemetry(runs: list[dict]) -> dict[str, dict]:
    return {run["run_id"]: run for run in runs}


def profile_dir_for(family: str) -> Path:
    name = FAMILY_PROFILE_DIR[family]
    return PROFILE_ROOT / name


def load_model_artifact(directory: Path, model_hash: str) -> Optional[dict]:
    if not model_hash or not directory.is_dir():
        return None
    matches = list(directory.glob(f"*_{model_hash[:12]}.json"))
    if not matches:
        # Some hashes are stored in full inside the file.
        for path in directory.glob("*.json"):
            data = load_json(path)
            if str(data.get("ModelHashSha256", "")).startswith(model_hash[:12]):
                return data
        return None
    return load_json(matches[0])


def nominal_dynamics_from_profile_json(profile_dir: Path) -> dict:
    physical = load_json(profile_dir / "physical.json")
    hydro_path = profile_dir / "hydrodynamics.json"
    hydro = load_json(hydro_path) if hydro_path.is_file() else physical.get("hydrodynamics") or {}
    mass = physical["mass"]
    inertia = mass["inertiaKgM2"]
    enabled = bool(hydro.get("enabled", False))
    def vec(name: str) -> dict:
        raw = hydro.get(name) or {}
        if not enabled:
            return {"x": 0.0, "y": 0.0, "z": 0.0}
        return {"x": float(raw.get("x", 0.0)), "y": float(raw.get("y", 0.0)), "z": float(raw.get("z", 0.0))}
    lin = vec("linearDrag")
    quad = vec("quadraticDrag")
    ang = vec("angularLinearDrag")
    angq = vec("angularQuadraticDrag")
    return {
        "massKg": float(mass["massKg"]),
        "inertiaX": float(inertia["x"]),
        "inertiaY": float(inertia["y"]),
        "inertiaZ": float(inertia["z"]),
        "linearDragX": lin["x"],
        "linearDragY": lin["y"],
        "linearDragZ": lin["z"],
        "quadraticDragX": quad["x"],
        "quadraticDragY": quad["y"],
        "quadraticDragZ": quad["z"],
        "angularLinearDragX": ang["x"],
        "angularLinearDragY": ang["y"],
        "angularLinearDragZ": ang["z"],
        "angularQuadraticDragX": angq["x"],
        "angularQuadraticDragY": angq["y"],
        "angularQuadraticDragZ": angq["z"],
        "sailDriveEfficiencyScale": 1.0,
        "rudderYawEffectivenessScale": 1.0,
    }


def dynamics_override_for_run(run_meta: dict, artifact_dir: Path) -> Optional[dict]:
    arm = run_meta["learning_arm"]
    if arm == "Fixed":
        return None
    artifact = load_model_artifact(artifact_dir, run_meta.get("model_hash", ""))
    if artifact is None:
        return None
    profile_dir = profile_dir_for(run_meta["family"])
    nom = nominal_dynamics_from_profile_json(profile_dir)
    params = artifact.get("Parameters") or {}
    identity = load_json(profile_dir / "identity.json")
    nom.update(
        {
            "modelHashSha256": artifact.get("ModelHashSha256", run_meta.get("model_hash", "")),
            "modelVersion": artifact.get("ModelVersion", f"{arm}_v22"),
            "learningArm": arm,
            "vehicleId": artifact.get("VehicleId", identity.get("vehicleId", "")),
            "profileId": run_meta["profile_id"],
            "massKg": float(params.get("mass_kg", nom["massKg"])),
            "inertiaZ": float(params.get("inertia_zz_kgm2", nom["inertiaZ"])),
            "linearDragX": float(params.get("linear_drag_x_ns_m", nom["linearDragX"])),
            "linearDragZ": float(params.get("linear_drag_z_ns_m", nom["linearDragZ"])),
            "angularLinearDragZ": float(params.get("angular_linear_drag_z_nms_rad", nom["angularLinearDragZ"])),
            "sailDriveEfficiencyScale": float(params.get("sail_drive_efficiency_scale", 1.0)),
            "rudderYawEffectivenessScale": float(params.get("rudder_yaw_effectiveness_scale", 1.0)),
        }
    )
    return nom


def env_current(run_meta: dict) -> tuple[float, float]:
    env = run_meta.get("environment") or {}
    east = finite(env.get("CurrentEastMps")) or 0.0
    north = finite(env.get("CurrentNorthMps")) or 0.0
    return east, north
