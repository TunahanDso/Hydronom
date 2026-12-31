"""Static clearance of the additional map elements. Does not certify vehicle paths."""
import json
import math
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[3] / "src/Hydronom.FleetSim/Scenarios"


def load(name):
    return json.loads((ROOT / f"operation_{name}_v1.json").read_text(encoding="utf-8"))


def clearance(s, b):
    points = b["Course"]
    if b.get("Loop", True):
        points = points + points[:1]
    best = math.inf
    for a, c in zip(points, points[1:]):
        x, y = s["X"]-a[0], s["Y"]-a[1]
        i, j = c[0]-a[0], c[1]-a[1]
        t = max(0, min(1, (x*i+y*j)/(i*i+j*j)))
        best = min(best, math.hypot(x-i*t, y-j*t))
    return best - s["RadiusM"] - b["LengthM"]/2


class MapTest(unittest.TestCase):
    def test_courses(self):
        base = load("blue_horizon")
        for name in ["crosscurrent", "northern_reefs"]:
            d = load(name)
            self.assertEqual(base["Acceptance"], d["Acceptance"])
            for key in ["Events", "Solids", "Boats", "Vehicles", "Sites"]:
                self.assertEqual(len(d[key]), len({o["Id"] for o in d[key]}))
            for s in d["Solids"]:
                for b in d["Boats"]:
                    if b in base["Boats"] and s in base["Solids"]:
                        continue
                    if s["TopZ"] >= -b["DraftM"]:
                        with self.subTest(course=name, boat=b["Id"], solid=s["Id"]):
                            self.assertGreater(clearance(s, b), 1)
                if s not in base["Solids"]:
                    for o in d["Vehicles"] + d["Solids"] + d["Sites"]:
                        if s is not o:
                            dist = math.hypot(s["X"]-o["X"], s["Y"]-o["Y"])
                            self.assertGreater(dist, s["RadiusM"] + o.get("RadiusM", 12))
