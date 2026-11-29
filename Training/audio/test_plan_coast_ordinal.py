import unittest

import numpy as np

from plan_coast_ordinal import EVENT_GUARD_SECONDS, acoustic_controls, control_curve, plan_events, smoothstep


class CoastOrdinalMappingTests(unittest.TestCase):
    def test_smoothstep_clamps_and_preserves_midpoint(self):
        positions = np.array([-1.0, 0.0, 0.25, 0.50, 0.75, 1.0, 2.0])
        np.testing.assert_array_equal(smoothstep(positions), [0.0, 0.0, 0.15625, 0.50, 0.84375, 1.0, 1.0])

    def test_route_reversal_and_valence_independence(self):
        seconds = np.linspace(0, 20, 401)
        start, end = np.array([[0.43, -0.62], [-0.43, 0.74]])
        forward = control_curve(start, end, seconds)
        backwards = control_curve(end, start, seconds)
        changed_valence = control_curve(start * [-1, 1], end * [-1, 1], seconds)

        np.testing.assert_allclose(forward[[0, -1]], [start, end], atol=1e-15, rtol=0)
        np.testing.assert_allclose(forward, backwards[::-1], atol=1e-15, rtol=0)
        self.assertGreater(np.max(np.abs(forward[:, 0] - changed_valence[:, 0])), 0.8)
        np.testing.assert_array_equal(acoustic_controls(forward[:, 1]), acoustic_controls(changed_valence[:, 1]))

    def test_controls_use_fixed_scene_ranges_across_routes(self):
        bounds = acoustic_controls(np.array([-1.0, 0.0, 1.0]))
        np.testing.assert_allclose(bounds, [[-1.55, 6.0, 0.55], [0.0, 15.0, 0.355], [1.55, 24.0, 0.16]])
        seconds = np.linspace(0, 20, 21)
        wide = control_curve(np.array([0.0, -1.0]), np.array([0.0, 1.0]), seconds)
        narrow = control_curve(np.array([0.0, -0.2]), np.array([0.0, 0.2]), seconds)
        wide_controls = acoustic_controls(wide[:, 1])
        narrow_controls = acoustic_controls(narrow[:, 1])

        np.testing.assert_array_equal(wide_controls[10], narrow_controls[10])
        self.assertLess(np.ptp(narrow_controls[:, 1]), np.ptp(wide_controls[:, 1]))


class CoastOrdinalEventTests(unittest.TestCase):
    def test_constant_rate_respects_expected_count_and_supports(self):
        seconds = np.linspace(0, 20, 1001)
        rate = np.full_like(seconds, 24.0)
        attack = np.full_like(seconds, 0.16)
        events, expected = plan_events(seconds, rate, attack)

        self.assertAlmostEqual(expected, (20 - 2 * EVENT_GUARD_SECONDS) * 24 / 60)
        self.assertEqual(len(events), 7)
        anchors = [event["anchor_seconds"] for event in events]
        np.testing.assert_allclose(np.diff(anchors), 2.5, atol=1e-8, rtol=0)
        self.assertGreaterEqual(anchors[0], EVENT_GUARD_SECONDS)
        self.assertLessEqual(anchors[-1], 20 - EVENT_GUARD_SECONDS)
        starts = [event["start_seconds"] for event in events]
        ends = [event["end_seconds"] for event in events]
        np.testing.assert_allclose(np.subtract(anchors, starts), 0.16, atol=1e-8, rtol=0)
        np.testing.assert_allclose(np.subtract(ends, anchors), 1.05, atol=1e-8, rtol=0)
        self.assertTrue(all(left < right for left, right in zip(ends, starts[1:])))

    def test_nonconstant_rate_reverses_anchors_and_attack_durations(self):
        seconds = np.linspace(0, 20, 1001)
        levels = control_curve(np.array([0.43, -0.62]), np.array([-0.43, 0.74]), seconds)[:, 1]
        _, rate, attack = acoustic_controls(levels).T
        forward, expected = plan_events(seconds, rate, attack)
        backwards, reverse_expected = plan_events(seconds, rate[::-1], attack[::-1])
        repeated, repeated_expected = plan_events(seconds, rate, attack)

        self.assertGreaterEqual(len(forward), 3)
        self.assertEqual(forward, repeated)
        self.assertEqual(expected, repeated_expected)
        self.assertAlmostEqual(expected, reverse_expected)
        np.testing.assert_allclose(
            [event["anchor_seconds"] for event in forward],
            [20 - event["anchor_seconds"] for event in backwards[::-1]], atol=1e-7, rtol=0,
        )
        np.testing.assert_allclose(
            [event["attack_seconds"] for event in forward],
            [event["attack_seconds"] for event in backwards[::-1]], atol=1e-7, rtol=0,
        )
        gaps = np.diff([event["anchor_seconds"] for event in forward])
        self.assertGreater(gaps[0], gaps[-1])

    def test_short_routes_allow_zero_events(self):
        for duration in (2.0, 5.0):
            with self.subTest(duration=duration):
                seconds = np.linspace(0, duration, 101)
                events, expected = plan_events(seconds, np.full_like(seconds, 6.0), np.full_like(seconds, 0.55))
                self.assertEqual(events, [])
                self.assertGreaterEqual(expected, 0)
                self.assertLess(expected, 1)


if __name__ == "__main__":
    unittest.main()
