"""Builds 15_PUBLICATION_ASSETS: a small package from which something can be published later. Nothing is published here.

  python publish.py <publish.json>

publish.json: root, commit, images (list of picture files under 04_SCREENSHOTS), clips (files under 05_VIDEOS), figures (names), stories (folders), claims [{tr,en,evidence}], avoid [{tr,en,why}], defects [[tr,en]], summary {tr,en}, logos (files), trailer (file under 06_FILMS).
Every file gets a line in 07_DATA_INDEX that names its run, its version and the claim it supports.
"""
import csv, html, json, pathlib, shutil, sys
from PIL import Image


def main():
    sys.stdout.reconfigure(encoding="utf-8"); c = json.load(open(sys.argv[1], encoding="utf-8")); root = pathlib.Path(c["root"]); out = root / "15_PUBLICATION_ASSETS"; index = []
    names = "01_BEST_IMAGES 02_BEST_CLIPS 03_KEY_GRAPHS 04_STORY 05_VERIFIED_CLAIMS 06_LIMITATIONS 07_DATA_INDEX 08_LOGO_AND_BRANDING 09_SUBTITLES 10_PUBLICATION_PREVIEW".split()
    for n in names: shutil.rmtree(out / n, ignore_errors=True); (out / n).mkdir(parents=True)
    shots = {s["file"]: s for s in json.load(open(root / "04_SCREENSHOTS/manifest.json", encoding="utf-8"))}; clips = {s["file"]: s for s in json.load(open(root / "05_VIDEOS/index.json", encoding="utf-8"))}; films = {s["file"]: s for s in json.load(open(root / "06_FILMS/index.json", encoding="utf-8"))}; figs = {f["file"].split("_", 1)[1]: f for f in json.load(open(root / "08_GRAPHS/index.json", encoding="utf-8"))}
    def note(p, kind, runs, commit, source, tr): index.append(dict(file=p.relative_to(out).as_posix(), kind=kind, runs=runs, commit=commit, source=source, shows=tr))
    cards = []
    for i, f in enumerate(c["images"], 1):
        s = shots[f]; p = out / names[0] / f"{i:02d}_{pathlib.Path(f).stem}.jpg"
        with Image.open(root / "04_SCREENSHOTS" / f) as im: im.convert("RGB").save(p, quality=90, optimize=True)
        note(p, "picture", s["run"], s["commit"], "04_SCREENSHOTS/" + f, s["tr"]); cards.append((p, s["tr"], s["en"], "img"))
    for i, f in enumerate(c["clips"], 1):
        s = clips[f]; p = out / names[1] / f"{i:02d}_{pathlib.Path(f).stem[3:]}.mp4"; shutil.copy2(root / "05_VIDEOS" / f, p); note(p, "clip", " ".join(s["runs"]), c["commit"], "05_VIDEOS/" + f, s["tr"]); cards.append((p, s["tr"], s["en"], "video"))
        for l in ("tr", "en"):
            q = root / "05_VIDEOS" / f"{pathlib.Path(f).stem}.{l}.srt"
            if q.exists(): shutil.copy2(q, out / names[8] / f"{p.stem}.{l}.srt")
    t = c["trailer"]; shutil.copy2(root / "06_FILMS" / t, out / t); note(out / t, "trailer", " ".join(films[t]["runs"]), c["commit"], "06_FILMS/" + t, films[t]["tr"])
    for l in ("tr", "en"): q = root / "06_FILMS" / f"{pathlib.Path(t).stem}.{l}.srt"; q.exists() and shutil.copy2(q, out / names[8] / q.name)
    for n in c["figures"]:
        f = figs[n]
        for e in (".png", ".svg"): p = out / names[2] / (f["file"] + e); shutil.copy2(root / "08_GRAPHS" / (f["file"] + e), p)
        note(out / names[2] / (f["file"] + ".png"), "graph", f.get("source", ""), f["commit"], "08_GRAPHS/" + f["file"], f["title"]); cards.append((out / names[2] / (f["file"] + ".png"), f["title"], c.get("figuresEn", {}).get(n, f["title"]), "img"))
    for s in c["stories"]: p = out / names[3] / pathlib.Path(s).name; p.mkdir(); [shutil.copy2(f, p / f.name) for f in pathlib.Path(s).glob("*.md")]
    md = lambda head, rows: "\n".join([f"# {head}", "", *rows]) + "\n"
    (out / names[4] / "CLAIMS.md").write_text(md("Kullanılabilecek iddialar / Claims that may be used", ["Her cümle yalnız benzetim için geçerlidir ve yanındaki kaynakla doğrulanır.\n", *[f"{i}. {x['tr']}\n   {x['en']}\n   Kaynak / evidence: `{x['evidence']}`\n" for i, x in enumerate(c["claims"], 1)], "\n## Kullanılmaması gerekenler / Claims not to use\n", *[f"- **{x['tr']}** Neden: {x['why']}\n  {x['en']}" for x in c["avoid"]]]), encoding="utf-8")
    (out / names[5] / "LIMITATIONS.md").write_text(md("Sınırlar ve açık kusurlar / Limits and open defects", [f"- {a}\n  {b}" for a, b in c["defects"]]), encoding="utf-8")
    (out / "SUMMARY.md").write_text(f"# Özet\n\n{c['summary']['tr']}\n\n# Summary\n\n{c['summary']['en']}\n", encoding="utf-8")
    for f in c["logos"]: shutil.copy2(f, out / names[7] / pathlib.Path(f).name)
    (out / names[7] / "README.md").write_text("Resmî YTÜ CORE marka kitinden. Renkler: turuncu #FE5D02, krem #FEFAEE, siyah #000000.\n\nFrom the official brand kit of YTÜ CORE.\n", encoding="utf-8")
    with open(out / names[6] / "index.csv", "w", newline="", encoding="utf-8-sig") as f: w = csv.DictWriter(f, list(index[0])); w.writeheader(); w.writerows(index)
    E = lambda s: html.escape(str(s), quote=True); item = lambda p, a, b, k: f'<figure>{f"<video controls preload=metadata src={chr(34)}../{p.relative_to(out).as_posix()}{chr(34)}></video>" if k == "video" else f"<img loading=lazy alt={chr(34)}{E(a)}{chr(34)} src={chr(34)}../{p.relative_to(out).as_posix()}{chr(34)}>"}<figcaption>{E(a)}<br><i>{E(b)}</i></figcaption></figure>'
    (out / names[9] / "index.html").write_text(f"""<!DOCTYPE html><html lang="tr"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Birleşen Nehirler, önizleme</title><style>body{{margin:0;background:#0d1117;color:#e8edf3;font:16px/1.6 "Segoe UI",sans-serif}}main{{max-width:1100px;margin:auto;padding:40px 24px}}h1{{font-size:40px;margin:0}}b{{color:#fe5d02}}video,img{{width:100%;border-radius:8px;background:#000}}div{{display:grid;grid-template-columns:repeat(auto-fill,minmax(320px,1fr));gap:16px}}figure{{margin:0}}figcaption{{color:#9aa7b5;font-size:14px}}</style><main><p><b>YALNIZ BENZETİM · SIMULATION ONLY</b></p><h1>Birleşen Nehirler</h1><p>{E(c['summary']['tr'])}</p><p><i>{E(c['summary']['en'])}</i></p><p>Yayımlanmadı; yalnız yerel önizleme.</p><video controls src="../{t}"></video><h2>Görüntüler, klipler, grafikler</h2><div>{"".join(item(*x) for x in cards)}</div></main></html>""", encoding="utf-8")
    size = sum(p.stat().st_size for p in out.rglob("*") if p.is_file()); print(len(index), "files with a source,", round(size / 1e6, 1), "MB")


if __name__ == "__main__":
    main()
