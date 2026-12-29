"""CLI for ATHENA twin validation."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

from .constants import AC20, BASE_SHA, LEGACY_STAGE_B, PACKAGE_ROOT, V2_STAGE_B
from .evaluate import evaluate_campaign, git_head, inventory_ac20, inventory_legacy
from .io_campaign import load_campaign_csv, load_json, load_telemetry
from .research import answer_questions


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Hydronom digital twin validation and uncertainty")
    sub = parser.add_subparsers(dest="cmd", required=True)

    ev = sub.add_parser("evaluate", help="Run the real PredictiveRolloutEngine on published campaigns")
    ev.add_argument("--output", type=Path, default=PACKAGE_ROOT / "results")
    ev.add_argument("--skip-legacy-rollout", action="store_true")

    inv = sub.add_parser("inventory", help="Print campaign inventories without forecasting")

    args = parser.parse_args(argv)
    if args.cmd == "inventory":
        print(json.dumps({"v2": str(V2_STAGE_B), "legacy": inventory_legacy(), "ac20": inventory_ac20()}, indent=2))
        return 0

    out = args.output
    out.mkdir(parents=True, exist_ok=True)
    v2 = evaluate_campaign("v2_stage_b_135", V2_STAGE_B, out / "v2_stage_b_135", use_raw_ticks=True)
    legacy_summary = None
    if not args.skip_legacy_rollout:
        legacy_summary = evaluate_campaign(
            "legacy_stage_b_135",
            LEGACY_STAGE_B,
            out / "legacy_stage_b_135",
            use_raw_ticks=False,
        )
    ac20 = inventory_ac20()
    legacy_inv = inventory_legacy()
    (out / "ac20_450").mkdir(parents=True, exist_ok=True)
    (out / "ac20_450" / "inventory.json").write_text(json.dumps(ac20, indent=2) + "\n", encoding="utf-8")
    (out / "legacy_stage_b_135").mkdir(parents=True, exist_ok=True)
    (out / "legacy_stage_b_135" / "inventory.json").write_text(json.dumps(legacy_inv, indent=2) + "\n", encoding="utf-8")

    rows = load_campaign_csv(V2_STAGE_B / "campaign_runs.csv")
    ledger = load_json(V2_STAGE_B / "campaign_summary.json").get("decomposed_energy_accounting", {})
    telemetry = load_telemetry(V2_STAGE_B / "telemetry_runs_v1.json")
    changed = 0
    evaluated = 0
    samples = 0
    for run in telemetry:
        for sample in run.get("samples") or []:
            samples += 1
            pred = sample.get("prediction") or {}
            if pred.get("changed"):
                changed += 1
            if pred.get("evaluated"):
                evaluated += 1
    v2["decision_observability"] = {
        "telemetry_samples": samples,
        "prediction_evaluated_true": evaluated,
        "prediction_changed_true": changed,
        "note": "v2 telemetry records almost no decision changes, so horizon error cannot be paired with a measured decision impact.",
    }
    questions = answer_questions(rows, v2, ledger, blue_horizon_accessible=False)
    report = {
        "agent": "ATHENA",
        "package": "Digital Twin Validation and Uncertainty",
        "evaluation_commit": git_head(PACKAGE_ROOT.parents[1]),
        "base_sha": BASE_SHA,
        "blue_horizon": {
            "accessible_on_this_branch": False,
            "note": "Blue Horizon records are not present on development/grok-athena-twin-validation / main. They were not synthesized.",
        },
        "campaigns_kept_separate": ["v2_stage_b_135", "legacy_stage_b_135", "ac20_450"],
        "v2_stage_b_135": v2,
        "legacy_stage_b_135": legacy_summary,
        "legacy_inventory": legacy_inv,
        "ac20_450": ac20,
        "research_questions": questions,
        "pr39_inspected_readonly": {
            "pr": 39,
            "head": "937188a8841b11be74faf2e54079f44f4dc54056",
            "note": "P05 validates paired mission energy and held-out RMSE. It does not publish horizon forecasts. Intelligence Lab source was not modified.",
        },
    }
    (out / "ATHENA_EVALUATION.json").write_text(json.dumps(report, indent=2, ensure_ascii=True) + "\n", encoding="utf-8")
    (out / "research_questions.json").write_text(json.dumps(questions, indent=2, ensure_ascii=True) + "\n", encoding="utf-8")
    print(json.dumps({"wrote": str(out / "ATHENA_EVALUATION.json"), "v2_acceptance": v2["acceptance"]}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
