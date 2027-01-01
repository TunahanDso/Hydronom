"""Cards, subtitles and checks for the films of the operation.

Studio draws every picture of a vehicle or the world from a record. This file makes only what stands between them: title cards with the official logo, cards with a number or a figure, subtitle files, and an independent look at each finished film.
"""
import json, math, pathlib, sys
from PIL import Image, ImageDraw, ImageFont

W, H = 1920, 1080
BACK, INK, MUTED, ACCENT = "#0D1117", "#FEFAEE", "#9AA7B5", "#FE5D02"
FONT = {"bold": "C:/Windows/Fonts/seguisb.ttf", "text": "C:/Windows/Fonts/segoeui.ttf"}
SIM = "YALNIZ BENZETİM"


def font(size, kind="text"):
    return ImageFont.truetype(FONT[kind], size)


def wrap(draw, text, f, width):
    out = []
    for part in text.split("\n"):
        line = ""
        for w in part.split(" "):
            if draw.textlength((line + " " + w).strip(), font=f) > width and line: out.append(line); line = w
            else: line = (line + " " + w).strip()
        out.append(line)
    return out


def base(logo=None, sim=SIM):
    im = Image.new("RGB", (W, H), BACK); d = ImageDraw.Draw(im); d.rectangle((0, H - 8, W, H), fill=ACCENT)
    if logo:
        g = Image.open(logo).convert("RGBA"); g.thumbnail((420, 70)); im.paste(g, (110, 84), g)
    if sim: f = font(24, "bold"); n = d.textlength(sim, font=f); d.rounded_rectangle((W - 110 - n - 36, 92, W - 110, 140), 6, outline=ACCENT, width=2); d.text((W - 110 - n - 18, 98), sim, font=f, fill=ACCENT)
    return im, d


def title(file, head, sub="", logo=None, small=""):
    im, d = base(logo); f = font(104, "bold"); lines = wrap(d, head, f, W - 260); y = 400 - 58 * (len(lines) - 1)
    for l in lines: d.text((110, y), l, font=f, fill=INK); y += 120
    y += 24
    for l in wrap(d, sub, font(42), W - 420): d.text((110, y), l, font=font(42), fill=MUTED); y += 58
    if small: d.text((110, H - 100), small, font=font(26), fill=MUTED)
    im.save(file); return str(file)


def number(file, value, text, logo=None, small=""):
    """One measured number, what it counts and where it comes from."""
    im, d = base(logo); d.text((104, 300), value, font=font(240, "bold"), fill=ACCENT); y = 620
    for l in wrap(d, text, font(50), W - 420): d.text((110, y), l, font=font(50), fill=INK); y += 68
    if small: d.text((110, H - 100), small, font=font(26), fill=MUTED)
    im.save(file); return str(file)


def figure(file, picture, head="", small=""):
    im, d = base(None, None); top = 60
    if head: d.text((90, 44), head, font=font(46, "bold"), fill=INK); top = 130
    g = Image.open(picture).convert("RGB"); k = min((W - 180) / g.width, (H - top - 70) / g.height); g = g.resize((round(g.width * k), round(g.height * k)), Image.LANCZOS); im.paste(g, ((W - g.width) // 2, top))
    if small: d.text((90, H - 52), small, font=font(24), fill=MUTED)
    im.save(file); return str(file)


def words(file, lines, head="", logo=None, small=""):
    """Short statements below each other."""
    im, d = base(logo); y = 250
    if head: d.text((110, y), head, font=font(64, "bold"), fill=INK); y += 120
    for l in lines:
        d.rectangle((110, y + 14, 118, y + 46), fill=ACCENT)
        for q in wrap(d, l, font(44), W - 400): d.text((150, y), q, font=font(44), fill=INK); y += 60
        y += 26
    if small: d.text((110, H - 100), small, font=font(26), fill=MUTED)
    im.save(file); return str(file)


def stamp(t):
    return f"{int(t // 3600):02d}:{int(t % 3600 // 60):02d}:{int(t % 60):02d},{int(round(t * 1000)) % 1000:03d}"


def subtitles(shots, folder, stem):
    """Writes stem.tr.srt and stem.en.srt. Shots carry tr and en; their length is (To - From) / Speed."""
    for lang in ("tr", "en"):
        t, n, out = 0.0, 0, []
        for s in shots:
            length = (s["To"] - s["From"]) / (1 if s.get("Card") else s.get("Speed", 1)); text = s.get("say_" + lang) or s.get(lang)
            if text:
                parts = text if isinstance(text, list) else [text]; each = length / len(parts)
                for i, p in enumerate(parts): n += 1; out.append(f"{n}\n{stamp(t + i * each + 0.1)} --> {stamp(t + (i + 1) * each - 0.1)}\n{p}\n")
            t += length
        (pathlib.Path(folder) / f"{stem}.{lang}.srt").write_text("\n".join(out), encoding="utf-8-sig")
    return t


def check(path, expect=None):
    """Decodes the whole film with OpenCV, not with the writer, and looks for what a viewer would see: no picture, black, standing still."""
    import cv2, numpy as np
    v = cv2.VideoCapture(str(path)); fps, count = v.get(cv2.CAP_PROP_FPS), int(v.get(cv2.CAP_PROP_FRAME_COUNT)); w, h = int(v.get(3)), int(v.get(4)); code = int(v.get(cv2.CAP_PROP_FOURCC)); last = None; n = black = still = longest = run_black = long_black = 0
    while True:
        ok, im = v.read()
        if not ok: break
        n += 1; g = cv2.resize(im, (192, 108), interpolation=cv2.INTER_AREA); dark = g.max() < 12; black += dark; run_black = run_black + 1 if dark else 0; long_black = max(long_black, run_black)
        same = last is not None and int(cv2.absdiff(g, last).max()) <= 1; still = still + 1 if same else 0; longest = max(longest, still); last = g
    v.release(); fps = fps or 30
    return dict(file=pathlib.Path(path).name, codec="".join(chr(code >> 8 * i & 255) for i in range(4)), width=w, height=h, fps=round(fps, 3), frames=n, framesInHeader=count, seconds=round(n / fps, 2), expectedSeconds=expect, undecoded=max(0, count - n), blackFrames=int(black), longestBlackS=round(long_black / fps, 2), longestStillS=round(longest / fps, 2), megabytes=round(pathlib.Path(path).stat().st_size / 1e6, 1))


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); from concurrent.futures import ThreadPoolExecutor
    files = [p for a in sys.argv[2:] for p in (sorted(pathlib.Path(a).glob("*.mp4")) if pathlib.Path(a).is_dir() else [pathlib.Path(a)])]
    with ThreadPoolExecutor(4) as pool: found = list(pool.map(check, files))
    json.dump(found, open(sys.argv[1], "w", encoding="utf-8"), indent=1)
    for f in found: print(f["file"], f["codec"], f"{f['width']}x{f['height']}", f["seconds"], "s, undecoded", f["undecoded"], "longest black", f["longestBlackS"], "longest still", f["longestStillS"], f["megabytes"], "MB")
