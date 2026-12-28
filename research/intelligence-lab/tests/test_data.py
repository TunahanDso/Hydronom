"""Synthetic fixtures only."""
import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from hydronom_intelligence.data import load, match, ARMS, trace_errors

BASE = dict(seed=0, family="test", learning_arm="Fixed", adt_mode="Shadow", model_hash="abc")


class Data(unittest.TestCase):
    def read(self, data, ext="json", decimal="."):
        with TemporaryDirectory() as temp:
            p = Path(temp)/("synthetic."+ext)
            p.write_text(data if isinstance(data,str) else json.dumps(data), encoding="utf-8-sig")
            return load(p, decimal)

    def test_match(self):
        rows, errors, _ = self.read([dict(BASE,learning_arm=a) for a in ARMS])
        self.assertFalse(errors)
        self.assertEqual(len(match(rows)[0]),1)
        self.assertTrue(match(rows[:2])[1])
        rows[1]['budget'] = 4
        self.assertFalse(match(rows)[0])

    def test_quality(self):
        for change in [dict(seed=None),dict(model_hash=""),dict(energy_wh=-1),
                       dict(training_set="x", evaluation_set="x"),dict(mean_xte_m=float("inf")),
                       dict(mission_completed=True,terminal_status="MissionTimeout")]:
            with self.subTest(change=change):
                self.assertTrue(self.read([{**BASE,**change}])[1])
        self.assertEqual(len(self.read([dict(BASE,run_id="a")]*2)[1]),2)

    def test_terminal(self):
        for t in ("MissionTimeout","MissionAborted","EnergyReserveReached","MissionFailed"):
            self.assertFalse(self.read([dict(BASE, terminalStatus=t,missionCompleted=False)])[1])

    def test_csv(self):
        s = "seed;family;learning_arm;adt_mode;model_hash;energy_wh\n0;X;Fixed;Shadow;abc;1,25"
        self.assertEqual(self.read(s,"csv",",")[0][0]['energy_wh'],1.25)
        self.assertTrue(self.read(s,"csv")[1])
        self.assertTrue(self.read(s+";0","csv",",")[1])
        self.assertTrue(self.read("{")[1])

    def test_ticks(self):
        start = dict(tick=1,simTimeSec=0)
        self.assertFalse(trace_errors([start,dict(tick=2,simTimeSec=.1)], BASE))
        for s in [start,dict(tick=2),dict(tick=3,simTimeSec=.1),dict(tick=2,simTimeSec=-1)]:
            self.assertTrue(trace_errors([start,s], BASE))
