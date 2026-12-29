import csv
import json
import unittest
from pathlib import Path

from hydronom_twin_validation.constants import AC20, LEGACY_STAGE_B, V2_STAGE_B
from hydronom_twin_validation.evaluate import inventory_ac20, inventory_legacy


class CampaignInventoryTests(unittest.TestCase):
    def test_v2_and_legacy_are_separate_and_complete(self):
        with (V2_STAGE_B / "campaign_runs.csv").open(encoding="utf-8-sig") as handle:
            v2 = list(csv.DictReader(handle))
        with (LEGACY_STAGE_B / "campaign_runs.csv").open(encoding="utf-8-sig") as handle:
            legacy = list(csv.DictReader(handle))
        self.assertEqual(len(v2), 135)
        self.assertEqual(len(legacy), 135)
        self.assertEqual(sum(r["mission_completed"] == "True" for r in v2), 135)
        self.assertEqual(sum(r["mission_completed"] == "True" for r in legacy), 69)
        self.assertEqual(sum(r["terminal_status"] == "MissionTimeout" for r in legacy), 66)
        self.assertTrue((V2_STAGE_B / "raw_ticks_all_runs.jsonl.gz").is_file())
        self.assertFalse((LEGACY_STAGE_B / "raw_ticks_all_runs.jsonl.gz").is_file())

    def test_ac20_has_no_completed_missions(self):
        inv = inventory_ac20()
        self.assertEqual(inv["n"], 450)
        self.assertEqual(inv["mission_completed_true"], 0)

    def test_legacy_inventory_keeps_timeouts(self):
        inv = inventory_legacy()
        self.assertEqual(inv["mission_timeout"], 66)
        self.assertFalse(inv["raw_ticks_present"])

    def test_derun_v2_horizontal_estimates_are_placeholder_zeros(self):
        runs = json.loads((V2_STAGE_B / "telemetry_runs_v1.json").read_text(encoding="utf-8"))
        derun = [r for r in runs if r["family"] == "Derun_UUV"]
        samples = [s for r in derun for s in r["samples"]]
        self.assertEqual(len(samples), 861)
        self.assertTrue(all(s["estimatedState"]["x"] == 0 and s["estimatedState"]["y"] == 0 for s in samples))

    def test_blue_horizon_records_are_absent_on_this_tree(self):
        root = Path(__file__).resolve().parents[3]
        self.assertFalse((root / "docs" / "blue-horizon").exists())


if __name__ == "__main__":
    unittest.main()
