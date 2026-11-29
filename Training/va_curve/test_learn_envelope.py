import unittest

import numpy as np

from learn_envelope import compose_envelopes, predict_envelopes


class EnvelopePredictionTests(unittest.TestCase):
    def setUp(self):
        self.ratings = np.array([[-0.8, -0.6], [0.8, -0.6], [-0.8, 0.6]])
        self.envelopes = np.array([
            np.linspace(0.1, 0.9, 25),
            np.linspace(0.9, 0.2, 25),
            np.linspace(0.2, 0.8, 25) ** 2,
        ])

    def test_narrow_kernel_can_distinguish_changes_on_either_axis(self):
        predicted = predict_envelopes(self.ratings, self.envelopes, self.ratings, bandwidth=0.02)

        self.assertEqual(predicted.shape, (3, 25))
        np.testing.assert_allclose(predicted, self.envelopes, rtol=0, atol=1e-12)

    def test_blended_predictions_stay_in_range_and_repeat_exactly(self):
        queries = np.array([[0, -0.6], [-0.8, 0]])
        predicted = predict_envelopes(self.ratings, self.envelopes, queries, bandwidth=0.25)

        self.assertEqual(predicted.shape, (2, 25))
        self.assertTrue(np.all(np.isfinite(predicted)))
        self.assertTrue(np.all((0 <= predicted) & (predicted <= 1)))
        np.testing.assert_array_equal(predicted, predict_envelopes(self.ratings, self.envelopes, queries, bandwidth=0.25))
        np.testing.assert_allclose(
            predicted[0], predict_envelopes(self.ratings, self.envelopes, queries[:1], bandwidth=0.25)[0],
            rtol=0, atol=1e-12,
        )

    def test_small_coordinate_shift_changes_the_blend_smoothly(self):
        queries = np.array([[-0.00001, -0.6], [0.00001, -0.6]])
        left, right = predict_envelopes(self.ratings, self.envelopes, queries, bandwidth=0.25)

        largest_change = np.max(np.abs(left - right))
        self.assertGreater(largest_change, 0)
        self.assertLess(largest_change, 0.001)

    def test_distant_query_with_narrow_bandwidth_is_finite(self):
        predicted = predict_envelopes(self.ratings, self.envelopes, np.array([[1.0, 1.0]]), bandwidth=0.01)

        self.assertTrue(np.all(np.isfinite(predicted)))
        self.assertTrue(np.all((0 <= predicted) & (predicted <= 1)))


class EnvelopeCompositionTests(unittest.TestCase):
    def test_constant_envelopes_stay_constant_through_edges(self):
        seconds = np.linspace(0, 2, 101)
        local = np.full((len(seconds), 25), 0.37)

        combined = compose_envelopes(seconds, local)

        self.assertEqual(combined.shape, (len(seconds), 2))
        np.testing.assert_allclose(combined, 0.37, rtol=0, atol=1e-9)

    def test_smoothing_reduces_rapid_variation_and_preserves_bounds(self):
        seconds = np.linspace(0, 1, 201)
        local_levels = 0.5 + 0.35 * np.sin(2 * np.pi * 10 * seconds)
        local = np.repeat(local_levels[:, None], 25, axis=1)

        combined = compose_envelopes(seconds, local, width_seconds=0.04, smooth_seconds=0.04)
        raw, smoothed = combined.T

        self.assertTrue(np.all((0 <= combined) & (combined <= 1)))
        self.assertGreater(np.ptp(raw), 0.1)
        self.assertLess(np.mean(np.abs(np.diff(smoothed))), np.mean(np.abs(np.diff(raw))))
        np.testing.assert_array_equal(
            combined, compose_envelopes(seconds, local, width_seconds=0.04, smooth_seconds=0.04)
        )

    def test_short_route_composes_without_missing_samples(self):
        seconds = np.array([0.0, 0.015])
        local = np.array([np.linspace(0, 1, 25), np.linspace(1, 0, 25)])

        combined = compose_envelopes(seconds, local)

        self.assertEqual(combined.shape, (2, 2))
        self.assertTrue(np.all(np.isfinite(combined)))
        self.assertTrue(np.all((0 <= combined) & (combined <= 1)))


if __name__ == "__main__":
    unittest.main()
