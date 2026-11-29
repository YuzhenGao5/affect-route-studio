import math
import unittest

from plan_va_curve import plan_curve


class PlanCurveTests(unittest.TestCase):
    def test_sample_count_endpoints_and_smoothstep(self):
        curve = plan_curve((-1, 1), (1, -1), duration=4, sample_rate=1)

        self.assertEqual(len(curve), 5)
        self.assertEqual(curve[0], (0, -1, 1))
        self.assertEqual(curve[1], (1, -0.6875, 0.6875))
        self.assertEqual(curve[-1], (4, 1, -1))

    def test_fractional_interval_count_covers_requested_duration(self):
        curve = plan_curve((0, 0), (1, 1), duration=0.21, sample_rate=10)
        seconds = [row[0] for row in curve]

        self.assertEqual(len(curve), 4)
        self.assertEqual(seconds[-1], 0.21)
        self.assertTrue(all(0 < later - earlier <= 0.1 for earlier, later in zip(seconds, seconds[1:])))

    def test_changing_one_axis_leaves_the_other_constant(self):
        cases = [
            ((-0.8, 0.2), (0.8, 0.2), 2, 1, 0.2),
            ((-0.3, -0.8), (-0.3, 0.8), 1, 2, -0.3),
        ]
        for start, end, fixed_axis, moving_axis, fixed_value in cases:
            with self.subTest(fixed_axis=fixed_axis):
                curve = plan_curve(start, end, duration=1)
                self.assertTrue(all(row[fixed_axis] == fixed_value for row in curve))
                self.assertNotEqual(curve[0][moving_axis], curve[-1][moving_axis])

    def test_swapping_endpoints_reverses_both_axes(self):
        start, end, duration = (0.43, -0.62), (-0.43, 0.74), 2.03
        forward = plan_curve(start, end, duration)
        reverse = plan_curve(end, start, duration)

        for (time, valence, arousal), (mirror, reverse_valence, reverse_arousal) in zip(
            forward, reversed(reverse), strict=True
        ):
            self.assertAlmostEqual(time + mirror, duration, places=12)
            self.assertAlmostEqual(valence, reverse_valence, places=12)
            self.assertAlmostEqual(arousal, reverse_arousal, places=12)

    def test_repeated_inputs_return_identical_samples(self):
        inputs = ((0.8, 0.1), (-0.2, 0.5), 20)
        first = plan_curve(*inputs)

        self.assertEqual(len(first), 1001)
        self.assertEqual(first, plan_curve(*inputs))

    def test_rejects_invalid_inputs(self):
        cases = [
            ((-1.01, 0), (0, 0), 1, 50),
            ((0, 0), (0, 1.01), 1, 50),
            ((math.nan, 0), (0, 0), 1, 50),
            ((0, 0), (0, math.inf), 1, 50),
            ((0,), (0, 0), 1, 50),
            ((0, 0), (0, 0), 0, 50),
            ((0, 0), (0, 0), -1, 50),
            ((0, 0), (0, 0), math.nan, 50),
            ((0, 0), (0, 0), math.inf, 50),
            ((0, 0), (0, 0), 1, 0),
            ((0, 0), (0, 0), 1, -1),
            ((0, 0), (0, 0), 1, math.inf),
        ]
        for inputs in cases:
            with self.subTest(inputs=inputs), self.assertRaises(ValueError):
                plan_curve(*inputs)


if __name__ == "__main__":
    unittest.main()
