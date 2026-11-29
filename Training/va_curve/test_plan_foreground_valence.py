import csv
from contextlib import redirect_stderr, redirect_stdout
import io
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from plan_foreground_valence import Candidate, choose_candidate, main, plan_events, plan_segments


class ForegroundPlannerTests(unittest.TestCase):
    def test_seed_breaks_equal_distance_without_using_input_row_order(self):
        candidates = [Candidate("low", "low.wav", "wind", "coast", 0.2, -0.2),
                      Candidate("high", "high.wav", "wind", "coast", 0.8, -0.2)]
        choices = []
        for seed in range(10):
            selected = choose_candidate(candidates, 0.5, seed, 0)
            self.assertEqual(selected, choose_candidate(candidates[::-1], 0.5, seed, 0))
            choices.append(selected.clip_id)
        self.assertEqual(set(choices), {"low", "high"})

    def test_empty_candidate_pool_preserves_events_and_marks_them_unassigned(self):
        event = {"event_seconds": "12.50", "gain_db": "-04.00"}
        row, = plan_events([event], [], (0.0, 20.0), (-0.2, 0.2), seed=0)
        self.assertEqual({field: row[field] for field in event}, event)
        self.assertEqual(row["foreground_status"], "no_eligible_candidate")
        self.assertNotIn("foreground_clip_id", row)

    def test_valence_segments_cover_both_endpoints_and_mark_out_of_range_samples(self):
        candidates = [Candidate("low", "low.wav", "wind", "forest", -0.5, -0.2),
                      Candidate("high", "high.wav", "bird", "forest", 0.5, -0.2)]
        seconds = list(range(8))
        valence = [-1.0, -0.5, -0.3, 0.1, 0.2, 0.5, 0.8, 1.0]
        segments = plan_segments(candidates, seconds, valence, seed=0)
        self.assertEqual([(row["first_sample"], row["last_sample"], row["foreground_clip_id"],
                           row["foreground_valence_out_of_range"]) for row in segments],
                         [(0, 0, "low", 1), (1, 2, "low", 0), (3, 5, "high", 0), (6, 7, "high", 1)])
        self.assertEqual(segments[-1]["last_sample_seconds"], 7)
        self.assertEqual(segments[-1]["last_sample_target_valence"], 1.0)
        self.assertEqual(plan_segments([], seconds, valence, seed=0), [])

    def test_valence_segments_and_optional_events_share_stable_ties(self):
        candidates = [Candidate("a", "a.wav", "bird", "forest", 0.2, -0.2),
                      Candidate("b", "b.wav", "bird", "forest", 0.2, -0.3)]
        seconds = [0.0, 0.5, 1.0]
        valence = [0.2, 0.2, 0.2]
        events = [{"event_seconds": "0.25"}, {"event_seconds": "0.75"}]
        segment, = plan_segments(candidates, seconds, valence, seed=2)
        self.assertEqual((segment["first_sample"], segment["last_sample"]), (0, 2))
        self.assertEqual(plan_segments(candidates[::-1], seconds, valence, seed=2), [segment])
        planned = plan_events(events, candidates, seconds, valence, seed=2, stable_ties=True)
        self.assertEqual([row["foreground_clip_id"] for row in planned], [segment["foreground_clip_id"]] * 2)

    def test_cli_filters_and_preserves_schedule_cells(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            scores = root / "scores.csv"
            targets = root / "targets.csv"
            events = root / "events.csv"
            output = root / "plan.csv"
            scores.write_text("clip_id,audio_path,category,valence_score,arousal_score,theme\n"
                              "a,shore wind.wav,wind,-0.5,0,coast\n"
                              "b,b.wav,water,0.5,-0.25,coast\n"
                              "loud,loud.wav,wave,0,0.001,coast\n"
                              "other,other.wav,water,0,-0.1,forest\n", encoding="utf-8")
            targets.write_text("seconds,foreground_target_valence\n0,-1\n10,1\n", encoding="utf-8")
            events.write_text('event_seconds,gain_db,notes\n0.000,-12.00,"first, original"\n'
                              '7.500,-12.00,"second"\n15,-12.00,"third"\n', encoding="utf-8")
            argv = ["plan_foreground_valence.py", "--scores", str(scores), "--targets", str(targets),
                    "--events", str(events), "--output", str(output), "--theme", "coast", "--seed", "4"]
            with patch.object(sys, "argv", argv), redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()) as err:
                main()

            with output.open(newline="", encoding="utf-8") as handle:
                rows = list(csv.DictReader(handle))
            self.assertEqual([row["event_seconds"] for row in rows], ["0.000", "7.500", "15"])
            self.assertEqual([row["gain_db"] for row in rows], ["-12.00"] * 3)
            self.assertEqual([row["notes"] for row in rows], ["first, original", "second", "third"])
            self.assertEqual([row["foreground_clip_id"] for row in rows], ["a", "b", "b"])
            self.assertEqual([row["foreground_target_valence"] for row in rows], ["-1.0", "0.5", "1.0"])
            self.assertEqual([row["foreground_valence_out_of_range"] for row in rows], ["1", "0", "1"])
            self.assertEqual([row["foreground_target_time_clamped"] for row in rows], ["0", "0", "1"])
            self.assertIn("2 event target(s) outside", err.getvalue())


if __name__ == "__main__":
    unittest.main()
