"""Puts pictures, clips, films, figures and stories of the lab archive into the delivery folder, as hard links, each with an index.

  python assemble.py <assemble.json>

assemble.json: root, media (folder with shots, clips, films, work/index.json, *-check.json), figures (folder), stories (folder).
A clip or film that does not exist or that failed the independent decoding is left out and named in the output; it is never listed as delivered.
"""
import json, os, pathlib, sys
import cv2

C = json.load(open(sys.argv[1], encoding="utf-8")); R = pathlib.Path(C["root"]); M = pathlib.Path(C["media"])
load = lambda p, d=None: json.load(open(p, encoding="utf-8")) if pathlib.Path(p).exists() else d


def link(a, b):
    a, b = pathlib.Path(a), pathlib.Path(b); b.parent.mkdir(parents=True, exist_ok=True)
    if b.exists(): b.unlink()
    os.link(a, b)


def write(p, x): p.parent.mkdir(parents=True, exist_ok=True); p.write_text(json.dumps(x, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")


def poster(film, to, at):
    v = cv2.VideoCapture(str(film)); v.set(cv2.CAP_PROP_POS_MSEC, at * 1000); ok, im = v.read(); v.release()
    if ok: cv2.imencode(".jpg", cv2.resize(im, (1280, 720), interpolation=cv2.INTER_AREA), [cv2.IMWRITE_JPEG_QUALITY, 84])[1].tofile(str(to))
    return ok


def main():
    sys.stdout.reconfigure(encoding="utf-8"); shots = load(M / "shots-manifest.json", []); left = []
    for s in shots: link(M / "shots" / s["file"], R / "04_SCREENSHOTS" / s["file"])
    write(R / "04_SCREENSHOTS/manifest.json", shots); print(len(shots), "pictures")
    every = load(M / "work/index.json", []) + load(M / "work/extra.json", [])
    for name, folder in (("clips", "05_VIDEOS"), ("films", "06_FILMS")):
        check = load(M / f"{name}-check.json", {}); rows = []
        for x in sorted((x for x in every if x["set"] == name), key=lambda x: x["file"]):
            f = M / name / x["file"]; k = check.get(x["file"])
            if not f.exists(): left.append(f"{x['file']}: not rendered"); continue
            if not k or k["undecoded"] or k["codec"] != "h264" or abs(k["seconds"] - k["expectedSeconds"]) > 0.2: left.append(f"{x['file']}: not checked or faulty"); continue
            link(f, R / folder / f.name); [link(q, R / folder / q.name) for q in (M / name).glob(f.stem + ".*.srt")]; p = R / folder / "posters" / (f.stem + ".jpg"); p.parent.mkdir(parents=True, exist_ok=True)
            rows.append(dict(file=f.name, tr=x["tr"], en=x["en"], seconds=round(k["seconds"], 1), length=f"{int(k['seconds'] // 60)}:{int(k['seconds'] % 60):02d}", runs=x["runs"], codec=k["codec"], width=k["width"], height=k["height"], fps=k["fps"], megabytes=k["megabytes"], poster="posters/" + p.name if poster(f, p, min(k["seconds"] * 0.45, 60)) else None))
        write(R / folder / "index.json", rows); print(len(rows), name)
    for f in sorted(pathlib.Path(C["figures"]).iterdir()): link(f, R / "08_GRAPHS" / f.name)
    for f in sorted(pathlib.Path(C["stories"]).rglob("*")):
        if f.is_file(): link(f, R / "11_MISSION_STORY" / f.relative_to(C["stories"]))
    print("left out:", left or "nothing")


if __name__ == "__main__":
    main()
