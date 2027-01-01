"""Compares the same operation flown at two speeds: event order, decisions, positions, energy, results, sensing, messages, collisions.

  python speeds.py <real-time run> <accelerated run> <out folder>

Nothing is smoothed away: the first step at which the two records differ is named, with the quantity that differed first.
"""
import csv, gzip, json, math, pathlib, sys
from collections import Counter


def lines(run, name):
    p = pathlib.Path(run) / name; z = pathlib.Path(str(p) + ".gz"); f = gzip.open(z, "rt", encoding="utf-8") if z.exists() else open(p, encoding="utf-8-sig")
    with f:
        for l in f:
            if l.strip(): yield json.loads(l)


def energy(v): return ((v.get("Detail") or {}).get("Energy") or {}).get("RemainingWh")


def main():
    sys.stdout.reconfigure(encoding="utf-8"); a, b, out = sys.argv[1:4]; out = pathlib.Path(out); out.mkdir(parents=True, exist_ok=True)
    sa, sb = (json.load(open(pathlib.Path(x) / "summary.json", encoding="utf-8")) for x in (a, b)); ma, mb = (json.load(open(pathlib.Path(x) / "manifest.json", encoding="utf-8-sig")) for x in (a, b)); r = {"runs": [sa["RunId"], sb["RunId"]], "commit": [sa["GitCommit"], sb["GitCommit"]], "seed": [sa["Seed"], sb["Seed"]], "scenario": [sa["ScenarioId"], sb["ScenarioId"]]}
    if r["seed"][0] != r["seed"][1] or ma["ScenarioSha256"] != mb["ScenarioSha256"]: raise SystemExit("not the same operation")
    fa = {round(f["T"], 2): f for f in lines(a, "frames.jsonl")}; fb = {round(f["T"], 2): f for f in lines(b, "frames.jsonl")}; common = sorted(set(fa) & set(fb)); rows, first, worst = [], None, {}
    for t in common:
        va, vb = ({v["Id"]: v for v in f[t]["Vehicles"]} for f in (fa, fb))
        for k in va:
            p, q = va[k]["Position"], vb[k]["Position"]; d = math.dist((p["X"], p["Y"], p["Z"]), (q["X"], q["Y"], q["Z"])); ea, eb = energy(va[k]), energy(vb[k]); same = (va[k].get("Detail") or {}).get("Activity") == (vb[k].get("Detail") or {}).get("Activity")
            rows.append((t, k, d, ea, eb, same)); w = worst.setdefault(k, [0, 0, 0, 0]); w[0] = max(w[0], d); w[1] += d; w[2] += 1; w[3] += not same
            if first is None and (d > 1e-9 or not same): first = dict(atS=t, vehicle=k, distanceM=d, sameActivity=same)
    r["frames"] = dict(realTime=len(fa), accelerated=len(fb), common=len(common)); r["firstDifference"] = first; r["position"] = {k: dict(maxM=w[0], meanM=w[1] / w[2], otherActivityShare=w[3] / w[2]) for k, w in worst.items()}
    ea, eb = ([(round(e["T"], 2), e["Source"], e["Kind"], e["Subject"], e["Text"]) for e in lines(x, "events.jsonl")] for x in (a, b)); n = next((i for i, (x, y) in enumerate(zip(ea, eb)) if x != y), None)
    r["events"] = dict(realTime=len(ea), accelerated=len(eb), identical=ea == eb, sameUntil=n if n is not None else min(len(ea), len(eb)), firstOther=None if n is None else [ea[n], eb[n]], onlyRealTime=dict((Counter(x[2] for x in ea) - Counter(x[2] for x in eb)).most_common(8)), onlyAccelerated=dict((Counter(x[2] for x in eb) - Counter(x[2] for x in ea)).most_common(8)))
    key = lambda s: [(q["Call"]["CallId"], q["Helper"], q["State"]) for q in sorted(s["Supports"], key=lambda q: q["Call"]["CallId"])]; r["decisions"] = dict(same=key(sa) == key(sb), other=[list(x) for x in set(key(sa)) ^ set(key(sb))])
    score = lambda s: dict(outcome=s["OperationOutcome"], referee=s["Relieved"]["Result"], served=s["Relieved"]["Served"], persons=s["Relieved"]["Persons"], collisions=s["Relieved"]["Collisions"], groundings=s["Relieved"]["Groundings"], simS=s["SimSeconds"], wallS=s["WallSeconds"], realTimeFactor=s["Performance"]["RealTimeFactor"], stepP95Ms=s["Performance"]["StepWallP95Ms"], stepP99Ms=s["Performance"]["StepWallP99Ms"], stepMaxMs=s["Performance"]["StepWallMaxMs"], sent=s["Communication"]["Transmitted"], delivered=s["Communication"]["Delivered"], lost=s["Communication"]["Lost"], remainingWh={v["VehicleId"]: v["Energy"]["RemainingWh"] for v in s["Vehicles"]}, positionErrorM={v["VehicleId"]: v["MeanPositionErrorM"] for v in s["Vehicles"]}); r["realTime"], r["accelerated"] = score(sa), score(sb)
    with open(out / "positions.csv", "w", newline="", encoding="utf-8") as f: w = csv.writer(f); w.writerow(["T", "Vehicle", "DistanceM", "RealTimeWh", "AcceleratedWh", "SameActivity"]); w.writerows(rows)
    json.dump(r, open(out / "speeds.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    print(json.dumps({k: r[k] for k in ("frames", "firstDifference", "position", "decisions")}, ensure_ascii=False)[:1800]); print({k: v for k, v in r["events"].items() if k != "firstOther"}, r["events"]["firstOther"]); print(r["realTime"], "\n", r["accelerated"])


if __name__ == "__main__":
    main()
