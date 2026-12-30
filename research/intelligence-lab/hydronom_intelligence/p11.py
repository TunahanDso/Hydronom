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


def plan(full=False, smoke=False, group=None):
    if smoke:
        for mode in "ABC":
            yield "lifeline", "native", 1, mode
        return
    conditions = ("nominal", "hard-environment", "comms-degraded", "sensor-faults", "energy-actuator")
    for name in (("lifeline",) if full else MAPS):
        for condition in (conditions if full else ("native",)):
            if group is not None and group != (condition if full else name):
                continue
            for seed in range(1, 11 if full else 6):
                for mode in "ABC":
                    yield name, condition, seed, mode


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def run(sim, out, full, smoke=False, group=None):
    scenarios = sim.parent / "Scenarios"
    out.mkdir(parents=True, exist_ok=False)
    for name, condition, seed, mode in plan(full, smoke, group):
        label = f"{name}-{condition}-{seed}-{mode}"
        folder = out / label
        scenario = scenarios / f"operation_{name}_v1.json"
        keys = {v["Id"]: {"Fleet:Independent": str(mode == "A").lower(), "Fleet:PeerAssistance": str(mode != "A").lower(),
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
            try:
                result = subprocess.run(cmd, check=False, stdout=log, stderr=subprocess.STDOUT, timeout=1800)
                status = str(result.returncode)
            except subprocess.TimeoutExpired:
                status = "process-timeout"
        (out / (label + ".status")).write_text(status, encoding="utf-8")
        if not (folder / "summary.json").is_file():
            print(label, "missing summary.json", status, flush=True)
            continue
        summary = read(folder / "summary.json")
        if status != "0":
            failure = folder / "failure.txt"
            print(label, status, failure.read_text(encoding="utf-8-sig")[-3500:] if failure.exists()
                  else summary.get("Failure"), flush=True)
        if any(v["DecisionTruthReadCount"] or v["PhysicalOutputCount"] for v in summary["Vehicles"]):
            raise RuntimeError("Isolation failed: " + label)


def check_conversations(folder, events):
    """Join Studio's replay stream with local intentions and independent channel outcomes."""
    sent = {(x["Requester"], x["Helper"], x["Sequence"], x["MessageId"])
            for x in events if x["State"] == "Requested"}
    seen, rendered, wire = set(), set(), set()
    with (folder / "events.jsonl").open(encoding="utf-8-sig") as stream:
        for line in stream:
            if '"AidRequest"' not in line and '"AidAnswer"' not in line:
                continue
            talk = json.loads(line).get("Talk")
            if not talk or talk["Type"] not in ("AidRequest", "AidAnswer"):
                continue
            if talk["Type"] == "AidRequest":
                seen.add((talk["From"], talk["To"], talk["Sequence"], talk["MessageId"]))
            if talk["State"] == "delivered":
                rendered.add((talk["MessageId"], talk["At"], talk["Link"], talk["Type"]))
    with (folder / "messages.jsonl").open(encoding="utf-8-sig") as stream:
        for line in stream:
            if '"AidRequest"' not in line and '"AidAnswer"' not in line:
                continue
            msg = json.loads(line)
            if msg["what"] == "delivered" and msg["Type"] in ("AidRequest", "AidAnswer"):
                wire.add((msg["MessageId"], msg["at"], msg["Link"], msg["Type"]))
    return dict(matchedRequests=len(sent & seen), verifiedDeliveries=len(rendered & wire),
                unmatchedRequests=len(sent ^ seen), deliveryMismatch=len(rendered ^ wire))


def analyze(out, full, smoke=False, group=None):
    rows, pairs = [], {}
    for name, condition, seed, mode in plan(full, smoke, group):
        label = f"{name}-{condition}-{seed}-{mode}"
        folder = out / label
        status_file = out / (label + ".status")
        exit_status = status_file.read_text().strip() if status_file.exists() else "unknown"
        base_row = dict(scenario=name, condition=condition, seed=seed, mode=mode, success=0, exit=exit_status)
        if not (folder / "summary.json").exists() or not (folder / "manifest.json").exists():
            rows.append(dict(base_row, terminal="missing-record"))
            continue
        m, s = read(folder / "manifest.json"), read(folder / "summary.json")
        assert_id = (m["ScenarioId"], m["Seed"], m["RunId"])
        if assert_id != ("operation_" + name + "_v1", seed, label) or s["RunId"] != label :
            raise ValueError("Missing or mismatched evidence: " + label)
        if not m["Settings"] or any(k.get("Fleet:Independent") != str(mode == "A").lower() or k["Fleet:Advanced"] != str(mode == "C").lower()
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
        ev = s.get("Evaluation") or {}
        metrics = ev.get("Metrics") or {}
        counts = s.get("RuntimeMessages", {})
        incidents = s.get("ExecutionIncidents", [])
        comm = s["Communication"]
        base_row.update(terminal=s["TerminalStatus"], reason=s.get("Failure") or ev.get("FailedCriteria"),
                        success=int(exit_status == "0" and ev.get("Result") == "MissionCompleted" and not s.get("Failure")),
                        objectives=metrics.get("CorrectObjectives"), seconds=s["SimSeconds"],
                        windowSteps=s.get("WindowedExecutionSteps"), tracks=counts.get("VehicleTrack", 0),
                        marks=counts.get("SharedObservation", 0), aidTransmissions=counts.get("AidRequest", 0),
                        bytes=comm["BytesSent"], losses=comm["Lost"], latency=comm["LatencyMs"],
                        lossShare=comm["LossShare"], queueDrops=comm["QueueDrops"],
                        distanceM=sum(v["DistanceM"] for v in vehicles), idleS=sum(v["IdleS"] for v in vehicles),
                        near=metrics.get("NearMisses"), collisions=metrics.get("Collisions"),
                        separation=s["Fleet"]["MinVehicleSeparationM"],
                        stationSamples=s["Fleet"]["DuplicateOwnershipCount"])
        for kind in ("MultipleVehicles", "MultipleTasks", "PastDeadline", "StaleOnReconnect",
                     "RevisionRegression", "StaleRestart", "GroundMismatch", "Handover"):
            base_row[kind] = sum(x["Kind"] == kind for x in incidents)
        base_row["contacts"] = [x for x in s.get("Contacts", []) if x["Kind"] in ("Collision", "Grounding", "HardLanding")]
        base_row["supportEvents"] = s.get("SupportEvents")
        base_row["sensorOutages"] = s.get("SensorOutages")
        events = s.get("Assistance") or []
        if "Assistance" in s and all((folder / fn).is_file() for fn in ("events.jsonl", "messages.jsonl")):
            base_row.update(check_conversations(folder, events))
        def exchanges(state):
            return {(x["Requester"], x["Helper"], x["Sequence"]) for x in events if x["State"] == state}
        requests = exchanges("Requested")
        accepted = requests & exchanges("Accepted")
        rejected = requests & exchanges("Rejected")
        draws = [x["DrawnWh"] for x in events if x.get("DrawnWh") is not None]
        improved = {(x["Requester"], x["Helper"], x["Sequence"]) for x in events
                    if x["State"] == "FixAccepted" and x.get("BeforeM") is not None
                    and x.get("AfterM") is not None and x["AfterM"] < x["BeforeM"]}
        base_row.update(requests=len(requests), accepted=len(accepted), rejected=len(rejected),
                        acceptance=len(accepted)/len(requests) if requests else None,
                        rejection=len(rejected)/len(requests) if requests else None,
                        improvedDuringAid=len(accepted & improved), helperWh=sum(draws) if draws else None,
                        gapsS=[x["GapS"] for x in incidents if x["Kind"] == "Handover"])
        if vehicles and all(v.get("Energy") for v in vehicles):
            energy = {v["VehicleId"]: v["Energy"]["InitialWh"] - v["Energy"]["RemainingWh"] for v in vehicles}
            base_row.update(perVehicleWh=energy, energyWh=sum(energy.values()))
        base_row["verifiedMode"] = bool(vehicles and all(v["HydRustSucceeded"] > 0 for v in vehicles)
            and base_row["tracks"] > 0 and (base_row["windowSteps"] > 0) == (mode == "C")
            and (any(t["Id"].startswith("inspect:") and t["Id"][8:] in "ABCDEF" for t in s["Tasks"])
                 == (mode == "A") if name == "lifeline" else True)
            and (mode != "A" or not any(counts.get(k) for k in
                 ("AidRequest", "SharedObservation", "NavigationFix", "HazardNotice"))))
        rows.append(base_row)
    with (out / "p11.csv").open("w", newline="", encoding="utf-8") as dest:
        writer = csv.DictWriter(dest, fieldnames=list(dict.fromkeys(k for row in rows for k in row)))
        writer.writeheader()
        writer.writerows(rows)
    print("attempted", len(rows), "completed", sum(r["success"] for r in rows))
    for row in rows:
        print(json.dumps(row, ensure_ascii=False), flush=True)
    if any(not r.get("verifiedMode") or r["exit"] != "0" or r["terminal"] in
           ("RuntimeFailure", "InvalidExperiment", "Unevaluated") for r in rows):
        raise RuntimeError("Technical gate failed. All planned rows retained, inference blocked.")
    if any(r.get("unmatchedRequests") or r.get("deliveryMismatch") for r in rows):
        raise RuntimeError("Assistance evidence mismatch. Compare events, messages and Runtime records.")
    if any(r["mode"] == "C" and any(r[k] for k in
           ("MultipleTasks", "MultipleVehicles", "PastDeadline", "StaleRestart", "RevisionRegression")) for r in rows):
        raise RuntimeError("Advanced execution authority violated. Inspect raw incidents.")
    if smoke:
        return
    for name, condition in sorted({(r["scenario"], r["condition"]) for r in rows}):
        group = [r for r in rows if (r["scenario"], r["condition"]) == (name, condition)]
        for base in "AB":
            aligned = [(a, c) for a in group for c in group
                       if a["mode"] == base and c["mode"] == "C" and a["seed"] == c["seed"]]
            for metric in ("success", "seconds", "bytes", "energyWh", "near", "collisions", "idleS"):
                if any(r.get(metric) is None for r in group):
                    print("INCONCLUSIVE", metric, "missing data")
                    continue
                diffs = [c[metric] - a[metric] for a, c in aligned]
                print(name, condition, "C-" + base, metric, "n", len(diffs),
                      "mean", statistics.mean(diffs), "SE", statistics.stdev(diffs) / math.sqrt(len(diffs)),
                      "range", min(diffs), max(diffs))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--smoke", action="store_true", help="One full Lifeline mission per mode")
    parser.add_argument("--full", action="store_true", help="Only after pilot review")
    parser.add_argument("--group", help="One complete pilot map or extended condition")
    parser.add_argument("--sim", type=Path, help="Release Hydronom.FleetSim.dll")
    parser.add_argument("--out", type=Path, help="Fresh external folder, or existing records without --sim")
    args = parser.parse_args()
    if args.smoke and args.full:
        parser.error("Choose one stage")
    if args.group and (args.smoke or not list(plan(args.full, False, args.group))):
        parser.error("Invalid experiment group")
    if args.out is None:
        print("Planned only:", len(list(plan(args.full, args.smoke, args.group))))
    else:
        if args.sim:
            run(args.sim.resolve(strict=True), args.out.resolve(), args.full, args.smoke, args.group)
        analyze(args.out.resolve(), args.full, args.smoke, args.group)
