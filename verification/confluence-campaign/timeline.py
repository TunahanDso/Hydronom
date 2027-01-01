"""Where each moment of a run can be seen: reads the plans of the pictures, clips and films and writes media.json for story.py.

  python timeline.py <shots-manifest.json> <media.json> <plan.json> ...

A plan is the list of shots Studio drew. Cards take time in a film but show no run.
"""
import json, pathlib, sys


def main():
    rows = [dict(file="04_SCREENSHOTS/" + s["file"], run=s["run"], **{"from": s["atS"], "to": s["atS"]}) for s in json.load(open(sys.argv[1], encoding="utf-8")) if s["run"]]
    for p in sys.argv[3:]:
        for job in json.load(open(p, encoding="utf-8"))["Jobs"]:
            at = 0.0; folder = "05_VIDEOS/" if job["Film"][0].isdigit() else "06_FILMS/"
            for s in job["Shots"]:
                if "Record" in s:
                    k = s.get("Speed", 1); rows.append(dict(file=folder + job["Film"], run=pathlib.PurePath(s["Record"]).name, **{"from": s["From"], "to": s["To"]}, at=round(at, 1), speed=k)); at += (s["To"] - s["From"]) / k
                else: at += s["To"] - s["From"]
    json.dump(rows, open(sys.argv[2], "w", encoding="utf-8"), ensure_ascii=False); print(len(rows), "places")


if __name__ == "__main__":
    main()
