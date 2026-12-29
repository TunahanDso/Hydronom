import math
import unittest

from hydronom_twin_validation.metrics import (
    heading_error_deg,
    missing_reference_ratio,
    position_error_m,
    rmse,
)
from hydronom_twin_validation.reconstruct import horizontal_estimate_valid
from hydronom_twin_validation.uncertainty import empirical_half_width, evaluate_interval
from hydronom_twin_validation.acceptance import decide


class MetricTests(unittest.TestCase):
    def test_rmse_and_heading(self):
        self.assertAlmostEqual(rmse([3.0, 4.0]), math.sqrt(12.5))
        self.assertAlmostEqual(heading_error_deg(10.0, 350.0), 20.0)
        self.assertAlmostEqual(position_error_m((0, 0, 0), (3, 4, 0)), 5.0)

    def test_unmeasured_is_not_zero(self):
        self.assertIsNone(rmse([]))
        self.assertIsNone(missing_reference_ratio(0, 0))
        self.assertIsNone(position_error_m((0, 0, 0), (None, 0, 0)))

    def test_insufficient_calibration_does_not_emit_confidence(self):
        cal = empirical_half_width([0.1, 0.2, 0.3])
        self.assertEqual(cal["status"], "insufficient_data")
        self.assertIsNone(cal["half_width"])
        ev = evaluate_interval([0.1, 0.2], cal)
        self.assertEqual(ev["status"], "insufficient_data")
        self.assertIsNone(ev["coverage"])

    def test_calibration_and_evaluation_are_separate(self):
        cal_errors = [0.1] * 40
        ev_errors = [10.0] * 10
        cal = empirical_half_width(cal_errors)
        self.assertEqual(cal["status"], "estimated")
        ev = evaluate_interval(ev_errors, cal)
        self.assertEqual(ev["status"], "estimated")
        self.assertEqual(ev["coverage"], 0.0)
        # Width comes from calibration residuals, not from the evaluation errors.
        self.assertLess(cal["half_width"], 1.0)

    def test_derun_placeholder_horizontal_is_invalid(self):
        self.assertFalse(horizontal_estimate_valid("Derun_UUV", 0.0, 0.0))
        self.assertTrue(horizontal_estimate_valid("Mavera_USV", 0.0, 0.0))

    def test_acceptance_rejects_placeholder_and_small_n(self):
        decision = decide(
            n_seeds=3,
            eval_position_rmse_m=0.2,
            coverage=0.91,
            missing_reference_ratio=0.1,
            forecast_validity=0.99,
            used_placeholder_horizontal_estimate=True,
            campaign_id="synthetic_fixture",
        )
        self.assertEqual(decision["status"], "REJECT")
        self.assertFalse(decision["promotion_to_runtime"])
        far = decide(
            n_seeds=3,
            eval_position_rmse_m=9.0,
            coverage=0.91,
            missing_reference_ratio=0.1,
            forecast_validity=0.99,
            used_placeholder_horizontal_estimate=False,
            campaign_id="synthetic_fixture",
        )
        self.assertEqual(far["status"], "REJECT")
        self.assertIn("position_rmse_physics_above_5m", far["reasons"])


class SyntheticFixtureMarker(unittest.TestCase):
    def test_this_module_is_synthetic_unit_math_only(self):
        # These fixtures are not SIL experiment results.
        self.assertTrue(True)


if __name__ == "__main__":
    unittest.main()
