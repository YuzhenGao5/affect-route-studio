import unittest

import numpy as np

from emo_soundscape_map import SoundscapeMap, fit_forward


class SoundscapeMapTests(unittest.TestCase):
    def setUp(self):
        self.centers = np.array([[0.0, 0.0], [1.0, 0.0], [0.0, 1.0]])
        self.features = np.array([[-39.0, 3.0, 0.0], [-20.0, 2.0, 1.0], [-22.0, 9.0, 2.0]])
        self.envelopes = np.array([[0.06, 0.02, 0.04], [0.4, 0.7, 0.23], [0.06, 0.34, 0.49]])
        self.mapping = SoundscapeMap(self.centers, self.features, self.envelopes)

    def assert_source_mix(self, result):
        count = len(result.inside)
        self.assertEqual(result.indices.shape, (count, 3))
        self.assertEqual(result.weights.shape, (count, 3))
        self.assertTrue(np.all(result.weights >= -1e-12))
        np.testing.assert_allclose(result.weights.sum(axis=1), 1.0, rtol=0, atol=1e-12)

        for table, blended in (
            (self.centers, result.used),
            (self.features, result.features),
            (self.envelopes, result.envelopes),
        ):
            expected = np.sum(result.weights[..., None] * table[result.indices], axis=1)
            np.testing.assert_allclose(blended, expected, rtol=0, atol=1e-12)

    def test_exact_coordinates_return_original_recordings(self):
        result = self.mapping.lookup(self.centers)

        np.testing.assert_array_equal(result.inside, [True, True, True])
        self.assert_source_mix(result)
        np.testing.assert_allclose(result.features, self.features, rtol=0, atol=1e-12)
        np.testing.assert_allclose(result.envelopes, self.envelopes, rtol=0, atol=1e-12)
        for index, (sources, weights) in enumerate(zip(result.indices, result.weights, strict=True)):
            self.assertAlmostEqual(float(weights[sources == index].sum()), 1.0)

    def test_interior_coordinate_blends_features_and_envelopes_consistently(self):
        query = np.array([[0.25, 0.35], [0.72, 0.08]])
        expected_weights = np.array([[0.40, 0.25, 0.35], [0.20, 0.72, 0.08]])

        result = self.mapping.lookup(query)

        np.testing.assert_array_equal(result.inside, [True, True])
        np.testing.assert_allclose(result.used, query, rtol=0, atol=1e-12)
        np.testing.assert_allclose(result.features, expected_weights @ self.features, rtol=0, atol=1e-12)
        np.testing.assert_allclose(result.envelopes, expected_weights @ self.envelopes, rtol=0, atol=1e-12)
        self.assert_source_mix(result)

    def test_outside_coordinates_project_to_nearest_segment(self):
        result = self.mapping.lookup(np.array([[0.75, 0.75], [-0.25, 0.40]]))

        np.testing.assert_array_equal(result.inside, [False, False])
        np.testing.assert_allclose(result.used, [[0.5, 0.5], [0.0, 0.40]], rtol=0, atol=1e-12)
        self.assert_source_mix(result)

    def test_duplicate_coordinates_keep_the_first_recording(self):
        duplicate_features = np.vstack((self.features, [99.0, 98.0, 97.0]))
        duplicate_envelopes = np.vstack((self.envelopes, [0.91, 0.92, 0.93]))
        mapping = SoundscapeMap(
            np.vstack((self.centers, self.centers[0])), duplicate_features, duplicate_envelopes,
        )

        result = mapping.lookup(self.centers[:1])

        np.testing.assert_allclose(result.features[0], self.features[0], rtol=0, atol=1e-12)
        np.testing.assert_allclose(result.envelopes[0], self.envelopes[0], rtol=0, atol=1e-12)
        self.assertAlmostEqual(float(result.weights[0][result.indices[0] == 0].sum()), 1.0)

    def test_map_rejects_too_few_unique_or_collinear_coordinates(self):
        for centers in (
            self.centers[:2],
            np.repeat([[0.0, 0.0]], 3, axis=0),
            np.array([[0.0, 0.0], [0.5, 0.5], [1.0, 1.0]]),
        ):
            with self.subTest(centers=centers):
                with self.assertRaises(ValueError):
                    SoundscapeMap(centers, self.features[:len(centers)], self.envelopes[:len(centers)])

    def test_route_lookup_repeats_and_reverses_continuous_controls(self):
        path = np.linspace([-0.15, 0.60], [0.65, 0.55], 61)
        forward = self.mapping.lookup(path)
        repeat = self.mapping.lookup(path)
        backward = self.mapping.lookup(path[::-1])

        for attribute in ("used", "inside", "indices", "weights", "features", "envelopes"):
            np.testing.assert_array_equal(getattr(forward, attribute), getattr(repeat, attribute))
        for attribute in ("used", "features", "envelopes"):
            np.testing.assert_allclose(getattr(forward, attribute), getattr(backward, attribute)[::-1],
                                       rtol=0, atol=1e-12)

    def test_affine_prediction_maps_interpolated_features_back_to_used_coordinates(self):
        more_features = np.vstack((self.features, [-26.0, 5.0, 3.0], [-35.0, 12.0, 0.8]))
        ratings = np.array([[-0.5, -0.65], [0.68, -0.24], [-0.45, 0.75], [0.37, 0.60], [-0.48, 0.2]])
        more_envelopes = np.vstack((self.envelopes, [0.3, 0.6, 0.13], [0.09, 0.4, 0.15]))
        model = fit_forward(more_features, ratings)
        centers = model.predict(more_features)
        mapping = SoundscapeMap(centers, more_features, more_envelopes)
        queries = np.vstack((centers.mean(axis=0), [0.95, 0.85]))

        result = mapping.lookup(queries)

        np.testing.assert_array_equal(result.inside, [True, False])
        np.testing.assert_allclose(model.predict(result.features), result.used, rtol=0, atol=1e-12)


if __name__ == "__main__":
    unittest.main()
