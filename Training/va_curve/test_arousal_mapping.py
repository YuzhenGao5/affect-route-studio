import unittest

import numpy as np

from arousal_mapping import fit_isotonic, make_arousal_route


class IsotonicFitTests(unittest.TestCase):
    def test_duplicate_labels_keep_their_sample_weights(self):
        knots, levels = fit_isotonic(
            np.array([1.0, -0.5, 0.0, -0.5, -1.0]),
            np.array([-12.0, -20.0, -30.0, -24.0, -40.0]),
        )

        self.assertTrue(np.all(np.diff(knots) > 0))
        self.assertTrue(np.all(np.diff(levels) >= 0))
        self.assertEqual((knots[0], knots[-1]), (-1.0, 1.0))
        np.testing.assert_allclose(
            np.interp([-1.0, -0.5, 0.0, 1.0], knots, levels),
            [-40.0, -74.0 / 3.0, -74.0 / 3.0, -12.0],
        )


class ArousalRouteTests(unittest.TestCase):
    def setUp(self):
        self.knots = np.array([-0.6, 0.0, 0.8])
        self.levels = np.array([-46.0, -30.0, -20.0])

    def route(self, start, end):
        return make_arousal_route(start, end, 2.5, 50, self.knots, self.levels)

    def test_clamp_preserves_requested_arousal_and_converts_dbfs_to_rms(self):
        result = self.route((0.4, -0.8), (-0.4, 0.95))

        self.assertEqual(len(result["seconds"]), 126)
        np.testing.assert_array_equal(result["seconds"][[0, -1]], [0.0, 2.5])
        np.testing.assert_array_equal(result["target_arousal"][[0, -1]], [-0.8, 0.95])
        np.testing.assert_array_equal(result["supported_arousal"][[0, -1]], [-0.6, 0.8])
        np.testing.assert_array_equal(result["bed_level_dbfs"][[0, -1]], [-46.0, -20.0])
        np.testing.assert_allclose(result["bed_rms_linear"], 10 ** (result["bed_level_dbfs"] / 20))
        np.testing.assert_allclose(result["haptic_intensity"][[0, -1]], [0.0, 1.0])
        self.assertTrue(np.all(np.diff(result["haptic_intensity"]) >= 0))

    def test_valence_only_changes_do_not_change_the_bed_or_haptic_waveform(self):
        constant_valence = self.route((-0.7, -0.4), (-0.7, 0.6))
        moving_valence = self.route((0.8, -0.4), (-0.9, 0.6))

        self.assertFalse(np.array_equal(constant_valence["target_valence"], moving_valence["target_valence"]))
        for channel in ("target_arousal", "supported_arousal", "bed_level_dbfs", "bed_rms_linear", "haptic_intensity"):
            with self.subTest(channel=channel):
                np.testing.assert_array_equal(constant_valence[channel], moving_valence[channel])

    def test_endpoint_swap_mirrors_bed_and_haptic_outputs(self):
        start, end = (0.43, -0.62), (-0.43, 0.74)
        forward, reverse = self.route(start, end), self.route(end, start)

        for channel in ("bed_level_dbfs", "bed_rms_linear", "haptic_intensity"):
            with self.subTest(channel=channel):
                np.testing.assert_allclose(forward[channel], reverse[channel][::-1], rtol=0, atol=1e-12)

    def test_flat_fit_keeps_the_bed_constant_and_haptic_intensity_zero(self):
        result = make_arousal_route(
            (0.4, -0.3), (-0.4, 0.8), 1, 50,
            np.array([-0.5, 0.75]), np.array([-24.0, -24.0]),
        )

        np.testing.assert_array_equal(result["bed_level_dbfs"], np.full(51, -24.0))
        np.testing.assert_array_equal(result["haptic_intensity"], np.zeros(51))


if __name__ == "__main__":
    unittest.main()
