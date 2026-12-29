import unittest

from hydronom_self_modeling.observe import apply_observation_model
from hydronom_self_modeling.pipeline import identify
from hydronom_self_modeling.plant import excitation_low, excitation_open_loop, simulate


class IdentifiabilityTests(unittest.TestCase):
    def test_unknown_force_scale_hides_absolute_mass(self):
        fx, tz = excitation_open_loop(401, 0.05, seed=5)
        obs = apply_observation_model(simulate(fx, tz), seed=5)
        model = identify(obs, method="bls", known_force_scale=False)
        self.assertIsNone(model["estimates_published"]["effective_mass_kg"])
        self.assertEqual(
            model["identifiability"]["parameters"]["effective_mass_kg"]["status"],
            "SCALE_AMBIGUOUS_WITHOUT_FORCE_REFERENCE",
        )
        self.assertTrue(model["identifiability"]["inseparable_sets"])

    def test_low_excitation_marks_yaw_or_mass_weak(self):
        fx, tz = excitation_low(401, 0.05, seed=6)
        obs = apply_observation_model(simulate(fx, tz), seed=6)
        model = identify(obs, method="bls", known_force_scale=True)
        yaw_status = model["identifiability"]["parameters"]["yaw_inertia_kgm2"]["status"]
        self.assertIn(
            yaw_status,
            {
                "INSUFFICIENT_EXCITATION",
                "UNIDENTIFIABLE",
                "WEAKLY_IDENTIFIABLE",
                "CO_SCALED_OR_COLLINEAR",
                "INSUFFICIENT_DATA",
            },
        )
        if yaw_status in {
            "INSUFFICIENT_EXCITATION",
            "UNIDENTIFIABLE",
            "INSUFFICIENT_DATA",
            "CO_SCALED_OR_COLLINEAR",
            "WEAKLY_IDENTIFIABLE",
            "RESIDUAL_NOT_EXPLAINED",
        }:
            self.assertIsNone(model["estimates_published"]["yaw_inertia_kgm2"])


if __name__ == "__main__":
    unittest.main()
