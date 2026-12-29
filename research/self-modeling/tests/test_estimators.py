import unittest

import numpy as np

from hydronom_self_modeling.estimators import (
    batch_least_squares,
    decode_surge,
    huber_regression,
    instrumental_variables,
    recursive_least_squares,
)
from hydronom_self_modeling.observe import apply_observation_model
from hydronom_self_modeling.pipeline import evaluate_holdout, identify
from hydronom_self_modeling.plant import DEFAULT_TRUTH, excitation_open_loop, simulate


class EstimatorTests(unittest.TestCase):
    def test_bls_recovers_linear_coefficients(self):
        rng = np.random.default_rng(0)
        x = rng.normal(size=(80, 3))
        beta = np.array([0.05, 0.3, 0.6])
        y = x @ beta
        fit = batch_least_squares(x, y)
        self.assertTrue(fit["ok"])
        np.testing.assert_allclose(fit["beta"], beta, atol=1e-10)

    def test_rls_and_huber_and_iv_run(self):
        rng = np.random.default_rng(1)
        x = rng.normal(size=(60, 3))
        y = x @ np.array([1.0, -0.2, 0.4])
        y[0] += 8.0
        self.assertTrue(recursive_least_squares(x, y)["ok"])
        self.assertTrue(huber_regression(x, y)["ok"])
        self.assertTrue(instrumental_variables(x, y, x)["ok"])

    def test_open_loop_noiseless_mass_near_truth(self):
        fx, tz = excitation_open_loop(401, 0.05, seed=3)
        sim = simulate(fx, tz, params=DEFAULT_TRUTH, dt=0.05)
        obs = apply_observation_model(sim, seed=3, hide_achieved_wrench=True)
        model = identify(obs, method="bls", known_force_scale=True)
        mass = model["estimates_published"]["effective_mass_kg"]
        self.assertIsNotNone(mass)
        self.assertLess(abs(mass - DEFAULT_TRUTH.effective_mass_kg) / DEFAULT_TRUTH.effective_mass_kg, 0.15)
        decoded = decode_surge(model["surge_fit"]["beta"])
        self.assertTrue(decoded["physical_ok"])
        energy = model["estimates_published"]["energy_consumption_coefficient"]
        self.assertIsNotNone(energy)
        self.assertLess(abs(energy - DEFAULT_TRUTH.energy_force_coeff_w_per_n), 0.2)
        drag = model["estimates_published"]["linear_drag_ns_m"]
        quad = model["estimates_published"]["quadratic_drag"]
        self.assertIsNotNone(drag)
        self.assertIsNotNone(quad)
        self.assertLess(abs(drag - DEFAULT_TRUTH.linear_drag_ns_m), 0.3)
        self.assertLess(abs(quad - DEFAULT_TRUTH.quadratic_drag), 0.5)

    def test_holdout_uses_independent_seed(self):
        fx, tz = excitation_open_loop(401, 0.05, seed=4)
        train = apply_observation_model(simulate(fx, tz), seed=4)
        fx2, tz2 = excitation_open_loop(401, 0.05, seed=104)
        test = apply_observation_model(simulate(fx2, tz2), seed=104)
        model = identify(train, method="bls")
        hold = evaluate_holdout(model, test)
        self.assertIsNotNone(hold["heldout_surge_accel_rmse"])
        self.assertGreater(hold["n_surge"], 50)


if __name__ == "__main__":
    unittest.main()
