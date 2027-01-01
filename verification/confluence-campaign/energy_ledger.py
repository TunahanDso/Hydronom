"""Energy balance of whole flights: energy_ledger.py <folder with flights> <out.json> [name prefix]

Per vehicle: start + received - used - left = unexplained. A trial may begin with a battery that is not full; the capacity is what the record calls the start, so what is
missing in the first frame is "startBelowFull" and only what goes missing afterwards is unexplained. Per deck: given - arrived = heat. What the boat books as given and what the aircraft books as received
must be what the deck moved, apart from the charger of the pad at home."""
import glob, gzip, json, os, sys
from concurrent.futures import ProcessPoolExecutor

USES = ("PropulsionWh", "SensorsWh", "ComputeWh", "CommsWh", "TwinWh", "LearningWh", "LostWh", "ServoWh")


def flight(d):
    def rest(line):
        r = {}
        for v in json.loads(line)["Vehicles"]:
            e = (v["Detail"] or {}).get("Energy")
            if e: r[v["Id"]] = (e["InitialWh"] + e["ChargedWh"] - sum(e[k] for k in USES) - e["RemainingWh"], e["ChargedWh"])
        return r
    first, line = {}, None
    for line in gzip.open(d + "/frames.jsonl.gz", "rt", encoding="utf-8"):
        if len(first) < 4 and '"Energy"' in line: first = {**rest(line), **first}
    ledger = {i: {"startBelowFull": round(first[i][0], 3), "unexplained": u - first[i][0], "charged": c} for i, (u, c) in rest(line).items()}
    s = json.load(open(d + "/summary.json", encoding="utf-8-sig")); decks = s.get("Decks") or []; pads = s.get("Chargers") or []
    return {"run": os.path.basename(d), "ledger": ledger, "decks": [{"boat": q["Boat"], "aircraft": q["Aircraft"], "from": q["FromWh"], "to": q["ToWh"], "heat": q["HeatWh"]} for q in decks],
            "pads": [{"id": q["Id"], "from": q["FromWh"], "to": q["ToWh"], "heat": q["HeatWh"]} for q in pads]}


def main():
    folder, out = sys.argv[1:3]; prefix = sys.argv[3] if len(sys.argv) > 3 else ""
    runs = sorted(os.path.dirname(p).replace("\\", "/") for p in glob.glob(f"{folder}/{prefix}*/frames.jsonl.gz"))
    with ProcessPoolExecutor(4) as pool: r = list(pool.map(flight, runs))
    d = [q for x in r for q in x["decks"]]; worst = lambda v: round(max([abs(a) for a in v] or [0]), 4)
    made = [x["ledger"][q["boat"]]["charged"] + q["from"] for x in r for q in x["decks"]]
    air = [sum(v["charged"] for v in x["ledger"].values()) + sum(q["from"] - q["to"] for q in x["decks"]) - sum(p["to"] for p in x["pads"]) for x in r]
    total = {"flights": len(r), "worstUnexplainedWh": worst([v["unexplained"] for x in r for v in x["ledger"].values()]), "givenWh": round(sum(q["from"] for q in d), 1), "arrivedWh": round(sum(q["to"] for q in d), 1),
             "heatWh": round(sum(q["heat"] for q in d), 1), "worstDeckRestWh": worst([q["from"] - q["to"] - q["heat"] for q in d]), "worstBoatAgainstDeckWh": worst(made), "worstFleetAgainstSourcesWh": worst(air)}
    json.dump({"total": total, "flights": r}, open(out, "w", encoding="utf-8"), indent=1); print(json.dumps(total))


if __name__ == "__main__": main()
