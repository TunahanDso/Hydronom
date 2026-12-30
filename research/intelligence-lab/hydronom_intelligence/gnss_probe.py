"""Read-only GNSS bench check. Pipe NMEA bytes in or supply a capture file.
Outputs aggregate diagnostics only. No coordinates, serial writes or Runtime access.
"""
import argparse
import collections
import json
import math
import re
import sys


def coordinate(value, side, width, directions, limit):
    if side not in tuple(directions) or not re.fullmatch(r"[0-9]{%d}(?:\.[0-9]+)?" % (width + 2), value):
        raise ValueError("coordinate")
    deg, minutes = int(value[:width]), float(value[width:])
    if minutes >= 60 or deg > limit or (deg == limit and minutes):
        raise ValueError("coordinate")


def gga(raw):
    data = raw.rstrip(b"\r\n")
    if not data.startswith(b"$") or data.count(b"*") != 1:
        raise ValueError("framing")
    body, check = data[1:].split(b"*")
    checksum = 0
    for octet in body:
        checksum ^= octet
    if not re.fullmatch(b"[a-fA-F0-9]{2}", check) or int(check, 16) != checksum:
        raise ValueError("checksum")
    if any(c < 32 or c > 126 for c in body):
        raise ValueError("encoding")
    f = body.decode("ascii").split(",")
    if f[0] not in {"GNGGA", "GPGGA", "GLGGA", "GAGGA", "GBGGA", "BDGGA"}:
        return None
    if len(f) < 10:
        raise ValueError("fields")
    if f[6] not in {"1", "2", "4", "5"}:
        raise ValueError("no_measured_fix")
    if not re.fullmatch(r"(?:[01]\d|2[0-3])[0-5]\d[0-5]\d(?:\.\d+)?", f[1]):
        raise ValueError("utc")
    coordinate(f[2], f[3], 2, "NS", 90)
    coordinate(f[4], f[5], 3, "EW", 180)
    if not re.fullmatch(r"[0-9]{1,2}", f[7]) or not int(f[7]):
        raise ValueError("satellites")
    if not re.fullmatch(r"\d+(?:\.\d+)?", f[8]) or not 0 < float(f[8]) < math.inf:
        raise ValueError("hdop")
    return int(f[1][:2])*3600 + int(f[1][2:4])*60 + float(f[1][4:])


def probe(stream, limit, gap_s):
    counts = collections.Counter()
    last = None
    max_gap = elapsed = 0.0
    for _ in range(limit):
        line = stream.readline(257)
        if not line:
            break
        if len(line) > 256:
            counts["oversize"] += 1
            break  # Never parse a suffix of a truncated sentence.
        try:
            stamp = gga(line)
        except ValueError as exc:
            counts[str(exc)] += 1
            continue
        if stamp is None:
            counts["other"] += 1
            continue
        if last is not None:
            delta = stamp - last
            if last >= 86340 and stamp < 60:
                delta += 86400
            if delta <= 0:
                counts["duplicate" if delta == 0 else "regression"] += 1
                continue
            if delta > gap_s:
                counts["gap"] += 1
            elapsed += delta
            max_gap = max(max_gap, delta)
        counts["fix"] += 1
        last = stamp
    ok = counts["fix"] >= 2 and not set(counts).difference({"fix", "other"})
    return dict(profile="GGA_CAPTURE_ONLY", continuity_ok=ok, counts=dict(counts),
                max_gap_s=round(max_gap, 6),
                mean_hz=round((counts["fix"]-1)/elapsed, 4) if elapsed else None)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", nargs="?", default="-")
    parser.add_argument("--lines", type=int, default=1000)
    parser.add_argument("--max-gap-s", type=float, default=1.5)
    args = parser.parse_args()
    if args.lines < 2 or not 0 < args.max_gap_s < 60:
        parser.error("require at least two lines, 0 < max gap < 60 seconds")
    with (sys.stdin.buffer if args.capture == "-" else open(args.capture, "rb")) as stream:
        report = probe(stream, args.lines, args.max_gap_s)
    print(json.dumps(report, sort_keys=True))
    sys.exit(0 if report["continuity_ok"] else 1)
