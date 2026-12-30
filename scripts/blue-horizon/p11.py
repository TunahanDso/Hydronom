"""P11 SIL pilot. Store raw files outside the repository. No physical interface."""
import argparse
import csv
import json
import pathlib
import statistics
import subprocess
import math

Path = pathlib.Path
MAPS = ("blue_horizon", "broken_strait", "lifeline")


def plan(full=False):
    conditions = ("nominal", "hard-environment", "comms-degraded", "sensor-faults", "energy-actuator")
    for name in (("lifeline",) if full else MAPS):
        for condition in (conditions if full else ("native",)):
            for seed in range(1, 11 if full else 6):
                for mode in "ABC":
                    yield name, condition, seed, mode


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def run(sim, out, full):
    scenarios = sim.parent / "Scenarios"
    out.mkdir(parents=True, exist_ok=False)
    for name, condition, seed, mode in plan(full):
        label = f"{name}-{condition}-{seed}-{mode}"
        folder = out / label
        scenario = scenarios / f"operation_{name}_v1.json"
        keys = {v["Id"]: {"Fleet:PeerAssistance": str(mode != "A").lower(),
                          "Fleet:PairedNoise": "true", "Fleet:Advanced": str(mode == "C").lower()}
                for v in read(scenario)["Vehicles"]}
        settings = out / (label + ".json")
        settings.write_text(json.dumps(keys), encoding="utf-8")
        cmd = ["dotnet", str(sim), "run", "--seed", str(seed), "--scenario", str(scenario),
               "--settings", str(settings), "--run-id", label, "--out", str(folder),
               "--learning", "Fixed", "--twin", "Shadow", "--record-hz", "2"]
        if full:
            cmd.extend(["--skip-events", "*", "--events", str(scenarios / "campaign" / (condition + ".json"))])
        with (out / (label + ".log")).open("w", encoding="utf-8") as log:
            subprocess.run(cmd, check=True, stdout=log, stderr=subprocess.STDOUT)
        summary = read(folder / "summary.json")
        if any(v["DecisionTruthReadCount"] or v["PhysicalOutputCount"] for v in summary["Vehicles"]):
            raise RuntimeError("Isolation failed: " + label)


def analyze(out, full):
    rows, pairs = [], {}
    for name, condition, seed, mode in plan(full):
        label = f"{name}-{condition}-{seed}-{mode}"
        folder = out / label
        m, s = read(folder / "manifest.json"), read(folder / "summary.json")
        assert_id = (m["ScenarioId"], m["Seed"], m["RunId"])
        if assert_id != ("operation_" + name + "_v1", seed, label) or s["RunId"] != label or not s["Evaluation"]:
            raise ValueError("Missing or mismatched evidence: " + label)
        if not m["Settings"] or any(k["Fleet:Advanced"] != str(mode == "C").lower()
                or k["Fleet:PeerAssistance"] != str(mode != "A").lower() or k["Fleet:PairedNoise"] != "true"
                for k in m["Settings"].values()):
            raise ValueError("Mode mismatch: " + label)
        key = (name, condition, seed)
        signature = json.dumps([m[k] for k in ("ScenarioSha256", "GitCommit", "Seed", "Events",
                               "StepSeconds", "MissionEvaluator", "DigitalTwinMode", "LearningMode")], sort_keys=True)
        if pairs.setdefault(key, signature) != signature:
            raise ValueError("Unpaired configuration: " + label)
        vehicles = s["Vehicles"]
        if any(v["DecisionTruthReadCount"] or v["PhysicalOutputCount"] for v in vehicles):
            raise ValueError("Isolation failed: " + label)
        rows.append(dict(scenario=name, condition=condition, seed=seed, mode=mode,
                         success=int(s["Evaluation"]["Result"] == "MissionCompleted"),
                         seconds=s["SimSeconds"], bytes=s["Communication"]["BytesSent"],
                         energyWh=sum(v["Energy"]["InitialWh"] - v["Energy"]["RemainingWh"] for v in vehicles),
                         idleS=sum(v["IdleS"] for v in vehicles), near=s["Fleet"]["NearMisses"],
                         collisions=s["Fleet"]["Collisions"], conflicts=s["Fleet"]["DuplicateOwnershipCount"]))
    with (out / "p11.csv").open("w", newline="", encoding="utf-8") as dest:
        writer = csv.DictWriter(dest, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    for name, condition in sorted({(r["scenario"], r["condition"]) for r in rows}):
        group = [r for r in rows if (r["scenario"], r["condition"]) == (name, condition)]
        for base in "AB":
            aligned = [(a, c) for a in group for c in group
                       if a["mode"] == base and c["mode"] == "C" and a["seed"] == c["seed"]]
            for metric in list(rows[0])[4:]:
                diffs = [c[metric] - a[metric] for a, c in aligned]
                print(name, condition, "C-" + base, metric, "n", len(diffs),
                      "mean", statistics.mean(diffs), "SE", statistics.stdev(diffs) / math.sqrt(len(diffs)),
                      "range", min(diffs), max(diffs))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--full", action="store_true", help="Only after pilot review")
    parser.add_argument("--sim", type=Path, help="Release Hydronom.FleetSim.dll")
    parser.add_argument("--out", type=Path, help="Fresh external folder, or existing records without --sim")
    args = parser.parse_args()
    if args.out is None:
        print("Planned only:", len(list(plan(args.full))))
    else:
        if args.sim:
            run(args.sim.resolve(strict=True), args.out.resolve(), args.full)
        analyze(args.out.resolve(), args.full)
