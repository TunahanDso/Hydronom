"""Statistics of the Confluence campaign.

  python analyze.py <campaign folder with operations.csv> [--faults <folder of group E>] [--causes causes.csv] --out <folder>

Groups A, B, C and D fly the same basin, seed and events, so every comparison is paired by (variant, seed). The unit of analysis is one operation.
The three weathers of a seed share one basin, so they are no independent samples: ci95Seeds draws whole seeds and is the interval to believe. Group E is D with more faults and has its own family.
Nothing is filled in: a value that the record does not hold is left out, and the number of pairs says how many were left.
Writes statistics.json, groups.csv, pairs.csv and STATISTICS.md. The bootstrap has a fixed seed, so the same records give the same numbers.
"""
import argparse, collections, csv, json, math, pathlib, sys
import numpy as np
from scipy import stats

GROUPS = "ABCDE"
CORE = "ABCD"
PAIRS = [("A", "B"), ("B", "C"), ("C", "D"), ("A", "D")]
# name, unit, higher is better
METRICS = [("Served", "people of 6", True), ("Located", "people of 6", True), ("MeanResponseS", "s, people served only", False), ("UsedWh", "Wh, all four vehicles", False),
           ("LeastAboveReserveWh", "Wh", True), ("NearMisses", "per operation", False), ("Reassignments", "per operation", False), ("FalseCallsClosed", "of 2", True),
           ("RfP95Ms", "ms", False), ("LossShare", "share", False), ("StepP95Ms", "ms of computing per 50 ms step", False), ("SimS", "s", False)]
DRAWS = 10000


def number(text):
    try:
        v = float(text)
        return v if math.isfinite(v) else None
    except (TypeError, ValueError):
        return None


def wilson(k, n, z=1.959964):
    if n == 0:
        return None
    p, d = k / n, 1 + z * z / n
    c, h = (p + z * z / (2 * n)) / d, z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / d
    return [max(0.0, c - h), min(1.0, c + h)]


def boot(values, rng):
    v = np.asarray(values, float)
    if len(v) < 2:
        return None
    m = v[rng.integers(0, len(v), (DRAWS, len(v)))].mean(axis=1)
    return [float(np.percentile(m, 2.5)), float(np.percentile(m, 97.5))]


def boot_seeds(keys, values, rng):
    """Interval of the mean when whole seeds are drawn, each with all of its weathers."""
    of = collections.defaultdict(list)
    for (_, seed), v in zip(keys, values):
        of[seed].append(v)
    if len(of) < 3:
        return None
    total = np.array([sum(v) for v in of.values()], float); count = np.array([len(v) for v in of.values()], float)
    i = rng.integers(0, len(total), (DRAWS, len(total)))
    m = total[i].sum(axis=1) / count[i].sum(axis=1)
    return [float(np.percentile(m, 2.5)), float(np.percentile(m, 97.5))]


def spread(values, rng):
    v = np.asarray(values, float)
    if len(v) == 0:
        return {"n": 0}
    q = np.percentile(v, [50, 95, 99])
    return {"n": len(v), "mean": float(v.mean()), "ci95": boot(v, rng), "p50": float(q[0]), "p95": float(q[1]), "p99": float(q[2]), "min": float(v.min()), "max": float(v.max())}


def holm(rows):
    """Holm's correction over all comparisons of one family; rows without a test keep None."""
    tested = sorted((r for r in rows if r["p"] is not None), key=lambda r: r["p"])
    last = 0.0
    for i, r in enumerate(tested):
        last = max(last, min(1.0, r["p"] * (len(tested) - i)))
        r["pHolm"] = last


def compare(runs, metric, a, b, rng, variant=None):
    found = [(key, x, y) for key, g in runs.items() if (variant is None or key[0] == variant) and a in g and b in g and (x := number(g[a].get(metric))) is not None and (y := number(g[b].get(metric))) is not None]
    pairs = [(x, y) for _, x, y in found]
    d = np.asarray([y - x for x, y in pairs], float)
    row = {"metric": metric, "from": a, "to": b, "variant": variant or "all", "n": len(d), "meanFrom": None, "meanTo": None, "difference": None, "ci95": None, "ci95Seeds": None, "p": None, "pHolm": None, "dz": None, "rankBiserial": None, "better": None, "worse": None, "same": None}
    if len(d) == 0:
        return row
    row.update(meanFrom=float(np.mean([x for x, _ in pairs])), meanTo=float(np.mean([y for _, y in pairs])), difference=float(d.mean()), ci95=boot(d, rng), ci95Seeds=boot_seeds([k for k, _, _ in found], d, rng), better=int((d > 0).sum()), worse=int((d < 0).sum()), same=int((d == 0).sum()))
    nonzero = d[d != 0]
    if len(nonzero) >= 6:
        row["p"] = float(stats.wilcoxon(d, zero_method="wilcox").pvalue)
        r = stats.rankdata(np.abs(nonzero))
        row["rankBiserial"] = float((r[nonzero > 0].sum() - r[nonzero < 0].sum()) / r.sum())
    if len(d) > 1 and d.std(ddof=1) > 0:
        row["dz"] = float(d.mean() / d.std(ddof=1))
    return row


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("folder"); ap.add_argument("--faults"); ap.add_argument("--causes"); ap.add_argument("--out", required=True)
    o = ap.parse_args()
    rows = list(csv.DictReader(open(pathlib.Path(o.folder) / "operations.csv", encoding="utf-8-sig")))
    if o.faults:
        rows += list(csv.DictReader(open(pathlib.Path(o.faults) / "operations.csv", encoding="utf-8-sig")))
    out = pathlib.Path(o.out); out.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(20270101)
    flown = [r for r in rows if r["Result"] != "NOT_FLOWN"]
    runs = collections.defaultdict(dict)
    for r in flown:
        runs[(r["Variant"], int(r["Seed"]))][r["Group"]] = r
    variants = [v for v in ("normal", "storm", "torrent") if any(k[0] == v for k in runs)]
    groups = {}
    for g in GROUPS:
        for v in ["all", *variants]:
            x = [r for r in flown if r["Group"] == g and v in ("all", r["Variant"])]
            if not x:
                continue
            n = len(x)
            count = lambda test: sum(1 for r in x if test(r))
            rate = lambda k: {"k": k, "n": n, "share": k / n, "ci95": wilson(k, n)}
            groups[f"{g}/{v}"] = {"operations": n,
                "completed": rate(count(lambda r: r["Result"] == "MissionCompleted")), "safetyFailure": rate(count(lambda r: r["Result"] == "SafetyFailure")),
                "falseCompletion": rate(count(lambda r: number(r["FalseCompletion"]) not in (0, None) or r["FalseCompletion"] == "True")),
                "withCollision": rate(count(lambda r: (number(r["Collisions"]) or 0) > 0)), "withGrounding": rate(count(lambda r: (number(r["Groundings"]) or 0) > 0)),
                "belowReserve": rate(count(lambda r: (number(r["LeastAboveReserveWh"]) or 0) < 0)), "served": sum(int(r["Served"]) for r in x), "persons": sum(int(r["Persons"]) for r in x),
                "deckChargingUsed": rate(count(lambda r: (number(r["DeckTakenWh"]) or 0) > 0)),
                "metrics": {m: spread([w for r in x if (w := number(r.get(m))) is not None], rng) for m, _, _ in METRICS}}
    pairs = [compare(runs, m, a, b, rng) for m, _, _ in METRICS for a, b in PAIRS]
    # The question of the campaign is the number of people who were served. It has its own family of tests; the other measures are told for orientation.
    holm([p for p in pairs if p["metric"] == "Served"]); holm([p for p in pairs if p["metric"] != "Served"])
    by_variant = [compare(runs, "Served", a, b, rng, v) for v in variants for a, b in PAIRS]
    holm(by_variant)
    faults = [compare(runs, m, "D", "E", rng) for m, _, _ in METRICS] if o.faults else []
    holm(faults)
    # Does energy from the deck help? Only the pairs in which the aircraft really took some can tell.
    used = {k: g for k, g in runs.items() if "C" in g and "D" in g and (number(g["D"]["DeckTakenWh"]) or 0) > 0}
    unused = {k: g for k, g in runs.items() if k not in used}
    deck = {"pairsWithEnergy": len(used), "pairsWithout": len(unused), "servedWithEnergy": compare(used, "Served", "C", "D", rng), "servedWithout": compare(unused, "Served", "C", "D", rng),
            "gain": [{"variant": k[0], "seed": k[1], "takenWh": number(g["D"]["DeckTakenWh"]), "servedC": int(g["C"]["Served"]), "servedD": int(g["D"]["Served"])} for k, g in sorted(used.items())]}
    causes = None
    if o.causes:
        causes = collections.defaultdict(collections.Counter)
        for r in csv.DictReader(open(o.causes, encoding="utf-8-sig")):
            causes[r.get("Group") or r["Run"][0]][r["Cause"]] += 1
        causes = {k: dict(v.most_common()) for k, v in sorted(causes.items())}
    commits = sorted({r["Commit"] for r in flown})
    result = {"commits": commits, "rows": len(rows), "flown": len(flown), "pairsComplete": sum(all(g in x for g in CORE) for x in runs.values()), "bootstrapDraws": DRAWS, "groups": groups, "pairs": pairs, "servedByVariant": by_variant, "faults": faults, "deckEnergy": deck, "causes": causes}
    json.dump(result, open(out / "statistics.json", "w", encoding="utf-8"), indent=1)
    with open(out / "pairs.csv", "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(pairs[0])); w.writeheader(); w.writerows(pairs + by_variant + faults)
    with open(out / "groups.csv", "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f); w.writerow(["Group", "Variant", "Operations", "Completed", "SafetyFailure", "WithCollision", "WithGrounding", "BelowReserve", "Served", "Persons", "ServedMean", "ServedLow", "ServedHigh"])
        for k, g in groups.items():
            s = g["metrics"]["Served"]; c = s.get("ci95") or ["", ""]
            w.writerow([*k.split("/"), g["operations"], g["completed"]["k"], g["safetyFailure"]["k"], g["withCollision"]["k"], g["withGrounding"]["k"], g["belowReserve"]["k"], g["served"], g["persons"], round(s["mean"], 3), *[round(x, 3) if x != "" else "" for x in c]])
    f2 = lambda v, d=2: "—" if v is None else f"{v:.{d}f}"
    md = ["# Campaign statistics", "", f"Commit: {', '.join(commits)}. {len(flown)} of {len(rows)} operations flown, {result['pairsComplete']} complete sets of A–D.", "", "| Group | Variant | n | Completed | Served (mean, 95 % CI) | Collision | Grounding | Below reserve |", "|---|---|---|---|---|---|---|---|"]
    for k, g in groups.items():
        s = g["metrics"]["Served"]; c = s.get("ci95") or [None, None]
        md.append(f"| {k.split('/')[0]} | {k.split('/')[1]} | {g['operations']} | {g['completed']['k']} | {f2(s['mean'])} ({f2(c[0])}–{f2(c[1])}) | {g['withCollision']['k']} | {g['withGrounding']['k']} | {g['belowReserve']['k']} |")
    md += ["", "| Measure | Comparison | Variant | Pairs | Difference (95 % CI, whole seeds) | More / fewer / same | p (Wilcoxon) | p (Holm) | Rank-biserial |", "|---|---|---|---|---|---|---|---|---|"]
    for p in pairs + by_variant + faults:
        c = p["ci95Seeds"] or p["ci95"] or [None, None]
        md.append(f"| {p['metric']} | {p['from']} → {p['to']} | {p['variant']} | {p['n']} | {f2(p['difference'])} ({f2(c[0])} … {f2(c[1])}) | {p['better']} / {p['worse']} / {p['same']} | {f2(p['p'], 4)} | {f2(p['pHolm'], 4)} | {f2(p['rankBiserial'])} |")
    (out / "STATISTICS.md").write_text("\n".join(md) + "\n", encoding="utf-8")
    print("\n".join(md[:30]))


if __name__ == "__main__":
    main()
