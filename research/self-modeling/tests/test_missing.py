import unittest

from hydronom_self_modeling.missing import absolute_error, as_measured, relative_error


class MissingTests(unittest.TestCase):
    def test_unmeasured_is_none_not_zero(self):
        self.assertIsNone(as_measured(None))
        self.assertIsNone(relative_error(None, 18.5))
        self.assertIsNone(absolute_error(1.0, None))
        self.assertIsNone(relative_error(1.0, 0.0))

    def test_zero_measurement_is_kept(self):
        self.assertEqual(as_measured(0.0), 0.0)
        self.assertEqual(absolute_error(0.0, 0.0), 0.0)


if __name__ == "__main__":
    unittest.main()
