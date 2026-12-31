import unittest

import numpy as np

from hydronom_self_modeling.observe import apply_observation_model, finite_difference
from hydronom_self_modeling.plant import excitation_open_loop, simulate


class ObserveTests(unittest.TestCase):
    def test_missing_samples_are_none(self):
        fx, tz = excitation_open_loop(81, 0.05, seed=2)
        obs = apply_observation_model(simulate(fx, tz), seed=2, missing_fraction=0.25)
        missing = [v for v in obs["u"] if v is None]
        self.assertGreater(len(missing), 0)
        deriv, ok = finite_difference(obs["u"], 0.05, obs["valid"])
        self.assertTrue(np.any(~ok) or len(missing) == 0)
        self.assertEqual(int(np.sum(ok)), int(np.sum(np.isfinite(deriv))))

    def test_primary_path_hides_achieved_wrench(self):
        fx, tz = excitation_open_loop(41, 0.05, seed=8)
        obs = apply_observation_model(simulate(fx, tz), seed=8, hide_achieved_wrench=True)
        self.assertIsNone(obs["fx_achieved"])
        self.assertFalse(obs["wrench_observed"])


if __name__ == "__main__":
    unittest.main()
