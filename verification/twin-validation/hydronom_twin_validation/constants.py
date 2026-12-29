"""Shared constants for twin validation. Campaigns stay separate."""

from pathlib import Path

PACKAGE_ROOT = Path(__file__).resolve().parents[1]
REPO_ROOT = PACKAGE_ROOT.parents[1]

HORIZONS_S = (0.5, 1.0, 2.0, 4.0, 8.0, 15.0, 30.0)
ORIGIN_STRIDE_S = 0.5
TICK_DT_S = 0.05
TELEMETRY_DT_S = 0.5

LEARNING_ARMS = ("Fixed", "Passive", "Active")
# Campaign Disabled is reported as OFF. Shadow and PredictiveAdvisory stay distinct.
ADT_MODES = ("Disabled", "Shadow", "PredictiveAdvisory")
ADT_MODE_LABEL = {
    "Disabled": "OFF",
    "Shadow": "SHADOW",
    "PredictiveAdvisory": "PREDICTIVE",
}

CALIBRATION_SEEDS = (9101, 9238)
EVALUATION_SEEDS = (9375,)
MIN_CALIBRATION_SAMPLES = 30
TARGET_COVERAGE = 0.90

FAMILY_PROFILE_DIR = {
    "Mavera_USV": "hydronom_usv_mavera_2026",
    "Derun_UUV": "hydronom_uuv_main_2026",
    "Arazi_UGV": "hydronom_ugv_arazi_ref",
    "Demirag_VTOL": "hydronom_vtol_demirag_2026",
    "Yelkin_Sailboat": "hydronom_sailboat_yelkin_2026",
}

UNDERWATER_FAMILIES = {"Derun_UUV"}
AERIAL_FAMILIES = {"Demirag_VTOL"}

V2_STAGE_B = REPO_ROOT / "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135"
LEGACY_STAGE_B = REPO_ROOT / "docs/architecture/roadmap-v2/evidence/autonomy_pkg03_stage_b_135"
AC20 = REPO_ROOT / "docs/architecture/roadmap-v2/evidence/ac20_450run_campaign"
PROFILE_ROOT = REPO_ROOT / "src/Hydronom.Runtime/Vehicles/Profiles"

BASE_SHA = "44c663533402305c7f611c56434aad2d34491bf5"
V2_PRODUCER_SHA = "bc49c9b650a93cb827d64d924f0e8324c1e7307c"
