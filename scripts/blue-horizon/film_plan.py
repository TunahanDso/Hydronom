#!/usr/bin/env python3
"""Writes a plan for a film of about a minute from finished missions. Every time comes from the recorded events; nothing is staged.

usage: python film_plan.py <Broken Strait run folder> <folder of missions, one of which holds a granted request for help> <output folder> <plan.json>
then:  Hydronom.Studio --capture <plan.json>
"""
import json, sys
from pathlib import Path


def events(folder):
    with (folder / "events.jsonl").open(encoding="utf-8-sig") as f:
        return [e for e in map(json.loads, f) if e["Kind"] != "message"]


def first(found, text, kind=None, after=0, source=None):
    return next((e["T"] for e in found if e["T"] >= after and text in e["Text"] and (kind is None or e["Kind"] == kind) and (source is None or e["Source"] == source)), None)


def main():
    if len(sys.argv) != 5:
        sys.exit(__doc__)
    main_run, others, output, plan = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), Path(sys.argv[3]).resolve(), Path(sys.argv[4])
    found = events(main_run)
    shots = []

    def shot(start, seconds, speed, title, subtitle, **more):
        if start is None:
            print("not in this record:", title)
            return
        start = max(0, start)
        shots.append({"From": round(start, 2), "To": round(start + seconds * speed, 2), "Speed": speed, "Title": title, "Subtitle": subtitle} | more)

    shot(20, 6, 6, "Operasyon Kırık Boğaz", "Üç otonom araç, tek ortak görev. Yalnız benzetim")
    warned = first(found, "warned by")
    shot(warned and warned - 9, 8, 2, "Mavera haritada olmayan bir engel görüyor", "Derun'u uyarıyor", Conversation=True)
    out = next((e["T"] for e in found if e["Kind"] == "event" and "RfOutage" in e["Text"]), None)
    back = first(found, "is heard again", "reconnected", out or 0)
    shot(out and out - 5, 11, max(2, round((back - out + 15) / 11)) if out and back else 6, "Radyo kesiliyor", "Araçlar işini sürdürüyor, bağlantı dönünce sonuçlarını bildiriyor", Conversation=True)
    for run in sorted(p.parent for p in others.glob("*/summary.json")):
        help_at = first(events(run), "goes to help")
        if help_at:
            shot(help_at - 6, 11, 5, "Derun konumundan emin değil, yardım istiyor", "Mavera boş ve yanına gidiyor", Conversation=True, Record=run.as_posix())
            break
    fix = first(found, "on the chart: accepted", after=back or 0)
    shot(fix and fix - 14, 8, 3, "Derun yerini haritadaki kayadan buluyor", "Sonar yankısı haritayla karşılaştırılıyor", Camera="Underwater", Vehicle="bh-derun", Layers="Default,Estimates")
    done = first(found, "ended: Completed CONFIRMED", after=(fix or 0) + 60, source="bh-derun")
    shot(done and done - 26, 8, 3, "Derun nesneyi inceliyor", "Sonucu görmeden görev bitmiş sayılmıyor", Camera="Underwater", Vehicle="bh-derun", Charts=["Energy", "Speed", "Height", "EstimateError"])
    end = found[-1]["T"]
    result = json.loads((main_run / "evaluation.json").read_text(encoding="utf-8-sig"))
    m = result["Metrics"]
    shot(end - 14, 7, 2, f'Bağımsız değerlendirme: {m["CorrectObjectives"]}/{m["RequiredObjectives"]} hedef', "Görev tamamlandı" if result["Result"] == "MissionCompleted" else "Görev kısmen tamamlandı, istasyon da böyle bildirdi", Result=True)
    plan.write_text(json.dumps({"Output": output.as_posix(), "Language": "tr", "Jobs": [{"Record": main_run.as_posix(), "Film": "11_kirik_bogaz.mp4", "Shots": shots}]}, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{len(shots)} shots, {sum((s['To'] - s['From']) / s['Speed'] for s in shots):.0f} s")


if __name__ == "__main__":
    main()
