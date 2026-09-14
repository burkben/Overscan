import math
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tv/core.tests"))
from fixture_check import mismatch


class FixtureComparisonTests(unittest.TestCase):
    def test_host_rounding_in_nested_doubles_is_accepted(self):
        expected = {"weights": [[46, 0.003548380202591554]]}
        actual = {"weights": [[46, 0.0035483802025915545]]}
        self.assertIsNone(mismatch(expected, actual))

    def test_changed_colour_is_rejected(self):
        self.assertIsNotNone(mismatch([0.5], [0.5 + 1e-10]))

    def test_large_values_do_not_get_a_relative_tolerance(self):
        self.assertIsNotNone(mismatch([1000000.0], [1000000.0000001]))

    def test_one_wire_byte_must_still_match(self):
        difference = mismatch({"message": "008000"}, {"message": "007fff"})
        self.assertEqual("$.message: value differs", difference)

    def test_source_hash_must_match(self):
        self.assertIsNotNone(mismatch({"provenance": "a" * 64}, {"provenance": "b" * 64}))

    def test_structure_order_and_scalar_types_are_exact(self):
        for expected, actual in [([1, 2], [2, 1]), ([1], [1, 2]),
                                 ({"x": 1}, {"y": 1}), (True, 1), (1, 1.0), (1, 2)]:
            with self.subTest(expected=expected, actual=actual):
                self.assertIsNotNone(mismatch(expected, actual))

    def test_nonfinite_results_are_rejected(self):
        for value in (math.nan, math.inf, -math.inf):
            self.assertIsNotNone(mismatch(value, value))
