#!/usr/bin/env python3
"""Compares missions flown with and without the vehicles helping each other.

usage: python compare_assistance.py <folder with run folders, or with campaigns of them> <output folder>

Writes runs.csv (one line per mission), pairs.csv (the same map, seed and twin mode with and without help) and comparison.json.
A measure without samples stays empty; it is never written as 0. A mission that was stopped or failed is listed and never counts as a success.
The same seed does not mean the same lost packets: the vehicles say other things at other times, so the radio draws other numbers. A pair shares the
map, the weather, the events and the sensor errors, not each roll of the dice.
"""
import csv, json, math, statistics, sys
from pathlib import Path

SKIP = {"RunId", "Map", "Seed", "Twin", "Assistance", "AuthorizeNext", "Commit", "Independent", "Coordinator", "FailedCriteria"}


def percentile(values, share):
    if not values:
        return None
    values = sorted(values)
    return round(values[min(len(values) - 1, math.ceil(share * len(values)) - 1)], 1)


def lines(path):
    if path.exists():
        with path.open(encoding="utf-8") as f:
            for line in f:
                if line.strip():
                    yield json.loads(line)


def read(folder):
    s = json.loads((folder / "summary.json").read_text(encoding="utf-8"))
    manifest = json.loads((folder / "manifest.json").read_text(encoding="utf-8"))
    settings = manifest.get("Settings") or {}
    # Records from before the manifest named the settings say it only in their run id.
    helps = "assist_off" not in s["RunId"] if "Settings" not in manifest else not any(str(v.get("Fleet:PeerAssistance", "true")).lower() == "false" for v in settings.values())
    e, m = s["Evaluation"], s["Evaluation"]["Metrics"]
    row = {
        "RunId": s["RunId"], "Map": s["ScenarioId"], "Seed": s["Seed"], "Twin": s["DigitalTwinMode"], "Assistance": "on" if helps else "off",
        "AuthorizeNext": bool(s.get("AuthorizeNext")), "Commit": s["GitCommit"][:8], "Independent": e["Result"], "Coordinator": e["Declared"],
        "FailedCriteria": " ".join(e["FailedCriteria"]), "FalseCompletion": int(e["FalseCompletion"]), "Correct": m["CorrectObjectives"], "Required": m["RequiredObjectives"],
        "Missed": m["MissedDetections"], "Unresolved": m["Unresolved"], "FalsePositives": m["FalsePositives"], "Collisions": m["Collisions"], "HardLandings": m["HardLandings"],
        "NearMisses": m["NearMisses"], "MinVehicleSeparationM": s["Fleet"]["MinVehicleSeparationM"], "MinObstacleSeparationM": s["Fleet"]["MinObstacleSeparationM"],
        "Seconds": round(s["SimSeconds"]), "Reassignments": s["Fleet"]["Reassignments"], "Refusals": s["Fleet"]["Refusals"],
    }
    for v in s["Vehicles"]:
        n, energy = v["VehicleId"].removeprefix("bh-"), v["Energy"]
        row[f"{n}.OffTaskS"] = round(s["SimSeconds"] - v["OnTaskS"])
        row[f"{n}.UsedWh"] = round(energy["InitialWh"] - energy["RemainingWh"], 1)
        row[f"{n}.AboveReserveWh"] = round(energy["RemainingWh"] - energy["ReserveWh"], 1)
        row[f"{n}.CommsWh"] = round(energy["CommsWh"], 2)
        row[f"{n}.MeanPositionErrorM"] = v["MeanPositionErrorM"]
        row[f"{n}.MaxPositionErrorM"] = v["MaxPositionErrorM"]
    c = s["Communication"]
    row |= {"Bytes": c["BytesSent"], "Lost": c["Lost"], "QueueDrops": c["QueueDrops"]}
    latency, any_message = {"rf": [], "acoustic": []}, False
    for x in lines(folder / "messages.jsonl"):
        any_message = True
        if x["what"] == "delivered" and x.get("latencyMs") is not None:
            latency[x["Link"]].append(x["latencyMs"])
    for link, values in latency.items():
        for name, share in (("P50", .5), ("P95", .95), ("P99", .99)):
            row[f"{link}.{name}Ms"] = percentile(values, share)
    # Requests between vehicles: one key per request, whatever became of it.
    asked, answered, late, aid, aid_yes, hazards, outages = set(), set(), set(), set(), set(), 0, 0
    for x in lines(folder / "events.jsonl"):
        if x["Kind"] == "event" and x["Source"] == "world" and ("RfOutage" in x["Text"] or "AcousticNoise" in x["Text"]):
            outages += 1
        if "warned by" in x["Text"] and x["Source"] != "world":
            hazards += 1
        t = x.get("Talk")
        if not t:
            continue
        key = t.get("Exchange") or t["MessageId"]
        if t["Type"] == "TrackQuery" and t["State"] == "sent":
            asked.add(key)
        elif t["Type"] == "TrackAnswer" and t["State"] == "accepted":
            answered.add(key)
        elif t["Type"] == "TrackAnswer" and t["State"] in ("expired", "superseded"):
            late.add(key)
        elif t["Type"] == "AidRequest" and t["State"] == "sent":
            aid.add(key)
        elif t["Type"] == "AidAnswer" and t["State"] == "delivered" and str(t.get("Verdict", "")).lower() == "accepted":
            aid_yes.add(key)
    recorded = any_message or None
    row |= {"Outages": outages, "Asked": recorded and len(asked), "Answered": recorded and len(answered), "AskedNotAnsweredInTime": recorded and len(asked - answered),
            "HelpAsked": recorded and len(aid), "HelpGiven": recorded and len(aid_yes), "HazardWarningsTaken": hazards}
    return row


def write(path, rows):
    names = list(dict.fromkeys(k for r in rows for k in r))
    with path.open("w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, names, restval="")
        w.writeheader()
        w.writerows({k: "" if v is None else v for k, v in r.items()} for r in rows)


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    source, output = Path(sys.argv[1]), Path(sys.argv[2])
    output.mkdir(parents=True, exist_ok=True)
    rows, broken = [], []
    for folder in sorted(p.parent for p in [*source.glob("*/manifest.json"), *source.glob("*/*/manifest.json")]):
        if (folder / "summary.json").exists():
            rows.append(read(folder))
        else:
            broken.append(folder.name)
    write(output / "runs.csv", rows)
    by = {}
    for r in rows:
        two = by.setdefault((r["Map"], r["Seed"], r["Twin"], r["AuthorizeNext"]), {})
        if r["Assistance"] in two:
            sys.exit(f'{r["RunId"]} and {two[r["Assistance"]]["RunId"]} are the same case: compare one group of events at a time')
        two[r["Assistance"]] = r
    pairs = []
    for key, two in sorted(by.items()):
        if len(two) != 2:
            continue
        pair = {"Map": key[0], "Seed": key[1], "Twin": key[2], "IndependentOff": two["off"]["Independent"], "IndependentOn": two["on"]["Independent"]}
        for name in two["on"]:
            a, b = two["off"].get(name), two["on"].get(name)
            if name not in SKIP and isinstance(a, (int, float)) and isinstance(b, (int, float)):
                pair[name] = round(b - a, 3)
        pairs.append(pair)
    if pairs:
        write(output / "pairs.csv", pairs)
    numbers = [k for k in dict.fromkeys(k for p in pairs for k in p) if k not in SKIP and k not in ("IndependentOff", "IndependentOn")]
    difference = {}
    for name in numbers:
        d = [p[name] for p in pairs if name in p]
        difference[name] = {"Pairs": len(d), "MeanOnMinusOff": round(statistics.fmean(d), 3), "MedianOnMinusOff": round(statistics.median(d), 3),
                            "Lower": sum(x < 0 for x in d), "Same": sum(x == 0 for x in d), "Higher": sum(x > 0 for x in d)}
    results = {}
    for r in rows:
        group = results.setdefault(f'{r["Map"]} assistance {r["Assistance"]}', {})
        group[r["Independent"]] = group.get(r["Independent"], 0) + 1
    (output / "comparison.json").write_text(json.dumps({"Runs": len(rows), "WithoutSummary": broken, "Pairs": len(pairs), "Results": results, "Difference": difference}, indent=2), encoding="utf-8")
    for name, count in results.items():
        print(name, count)
    for name, d in difference.items():
        print(f'{name:32} mean {d["MeanOnMinusOff"]:>12} median {d["MedianOnMinusOff"]:>12}  lower {d["Lower"]} same {d["Same"]} higher {d["Higher"]}')
    if broken:
        print("without a summary:", ", ".join(broken))


if __name__ == "__main__":
    main()
