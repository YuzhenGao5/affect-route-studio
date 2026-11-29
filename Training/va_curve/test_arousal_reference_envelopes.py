import unittest

import numpy as np

from arousal_mapping import select_references, stitch_reference_envelopes


class ReferenceSelectionTests(unittest.TestCase):
    def test_exact_match_is_excluded_when_reference_is_invalid(self):
        selected = select_references(
            np.array([0.0, -0.9, 0.9]),
            np.array([0.0, -0.75, 0.25, 0.75]),
            np.array([False, True, True, True]),
        )

        np.testing.assert_array_equal(selected, [2, 1, 3])

    def test_equal_distance_breaks_ties_by_first_valid_reference(self):
        selected = select_references(
            np.array([0.375, 0.5, 0.25]),
            np.array([0.5, 0.25, 0.5, 0.25]),
            np.array([False, True, True, True]),
        )

        np.testing.assert_array_equal(selected, [1, 2, 1])


class ReferenceStitchingTests(unittest.TestCase):
    def test_constant_envelope_survives_normalized_overlap_add(self):
        seconds = np.linspace(0.0, 4.0, 81)
        stitched = stitch_reference_envelopes(
            seconds, np.array([0.0, 2.0, 4.0]), np.full((3, 4), 0.37), 4.0,
        )

        np.testing.assert_allclose(stitched, np.full(seconds.shape, 0.37))

    def test_nonconstant_reference_is_sampled_at_its_bin_centers(self):
        stitched = stitch_reference_envelopes(
            np.linspace(0.0, 2.0, 5), np.array([1.0]),
            np.array([[0.25, 0.5, 0.75, 1.0]]), 4.0,
        )

        np.testing.assert_allclose(stitched, [0.375, 0.5, 0.625, 0.75, 0.875])

    def test_neighboring_references_crossfade_with_no_gain_jump(self):
        seconds = np.linspace(0.0, 4.0, 401)
        stitched = stitch_reference_envelopes(
            seconds, np.array([0.0, 2.0, 4.0]),
            np.array([[0.2] * 4, [0.6] * 4, [0.8] * 4]), 4.0,
        )

        np.testing.assert_allclose(stitched[::100], [0.2, 0.4, 0.6, 0.7, 0.8])
        self.assertLess(np.max(np.abs(np.diff(stitched))), 0.01)


if __name__ == "__main__":
    unittest.main()
