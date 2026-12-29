"""CLI for the PROMETHEUS self-modeling prototype."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

from .experiments import git_commit, run_campaign, run_sil_trial, run_synthetic_trial
from .sil_io import load_mavera_runs


ROOT = Path(__file__).resolve().parents[1]


def _load_config(path: Path | None) -> dict:
    cfg_path = path or (ROOT / "configs" / "campaign.json")
    return json.loads(cfg_path.read_text(encoding="utf-8"))


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="PROMETHEUS MAVERA self-modeling prototype")
    sub = parser.add_subparsers(dest="cmd", required=True)

    synth = sub.add_parser("synth", help="Run one synthetic identification trial")
    synth.add_argument("--case", default="open_loop_pe")
    synth.add_argument("--method", default="bls")
    synth.add_argument("--train-seed", type=int, default=11)
    synth.add_argument("--test-seed", type=int, default=111)
    synth.add_argument("--noise", type=float, default=0.0)
    synth.add_argument("--output", type=Path)

    sil = sub.add_parser("sil", help="Identify from archived MAVERA SIL ticks")
    sil.add_argument("--method", default="bls")
    sil.add_argument("--output", type=Path)

    camp = sub.add_parser("campaign", help="Run the configured synthetic and SIL campaign")
    camp.add_argument("--config", type=Path)
    camp.add_argument("--output", type=Path, default=ROOT / "results")
    camp.add_argument("--skip-sil", action="store_true")

    sub.add_parser("commit", help="Print the git commit used by this checkout")

    args = parser.parse_args(argv)
    if args.cmd == "commit":
        print(git_commit() or "")
        return 0
    if args.cmd == "synth":
        result = run_synthetic_trial(args.case, args.method, args.train_seed, args.test_seed, args.noise)
        text = json.dumps(result, indent=2, default=str)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(text, encoding="utf-8")
        else:
            print(text)
        return 0
    if args.cmd == "sil":
        cfg = _load_config(None)
        bundle = load_mavera_runs()
        result = run_sil_trial(
            bundle,
            args.method,
            cfg["sil"]["train_seed"],
            cfg["sil"]["test_seed"],
            cfg["sil"]["learning_arm"],
            cfg["sil"]["adt_mode"],
        )
        text = json.dumps(result, indent=2, default=str)
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(text, encoding="utf-8")
        else:
            print(text)
        return 0 if result.get("available") else 2
    config = _load_config(args.config)
    report = run_campaign(config, args.output, include_sil=not args.skip_sil)
    print(json.dumps({
        "git_commit": report["git_commit"],
        "synthetic_trials": report["synthetic"]["n_trials"],
        "sil_available": report["sil"]["available"],
        "failures": len(report["failures"]),
        "output": str(args.output),
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
