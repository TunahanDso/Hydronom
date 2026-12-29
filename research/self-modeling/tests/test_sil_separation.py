import unittest
from pathlib import Path

from hydronom_self_modeling.sil_io import FORBIDDEN_TRUTH, default_archive, load_mavera_runs, select_run


class SilSeparationTests(unittest.TestCase):
    def test_archive_present_and_truth_unused(self):
        archive = default_archive()
        if not archive.is_file():
            self.skipTest("SIL archive not in this checkout")
        bundle = load_mavera_runs()
        self.assertTrue(bundle["available"])
        self.assertGreaterEqual(bundle["n_runs"], 1)
        obs = select_run(bundle, 9101, "Fixed", "Disabled")
        self.assertIsNotNone(obs)
        self.assertEqual(obs["provenance"], "HYDRONOM_SIL")
        self.assertFalse(obs["wrench_observed"])
        self.assertIsNone(obs["fx_achieved"])
        self.assertTrue(obs["truth_fields_present_but_unused"])
        self.assertEqual(tuple(obs["forbidden_truth_fields"]), FORBIDDEN_TRUTH)
        self.assertEqual(obs["body_rates_source"], "smoothed_finite_difference_of_estimated_pose")
        self.assertIn("u_unsmoothed", obs)

    def test_results_directory_is_local(self):
        root = Path(__file__).resolve().parents[1]
        self.assertTrue((root / "configs" / "campaign.json").is_file())


if __name__ == "__main__":
    unittest.main()
