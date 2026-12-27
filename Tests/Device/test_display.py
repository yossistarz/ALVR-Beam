import unittest

import numpy as np

from run import flash_metrics
from motion import predicted, visible_windows


class DisplayTests(unittest.TestCase):
    def setUp(self):
        self.frames = np.empty((120, 90, 320, 3), dtype=np.uint8)
        self.frames[:, :, :160] = [41, 102, 133]
        self.frames[:, :, 160:] = [133, 102, 41]
        for index, frame in enumerate(self.frames):
            start = 42 + index % 64
            for eye in (0, 160):
                frame[21:28, eye+start:eye+start+5] = 210

    def test_one_eye_and_full_view_dropouts(self):
        self.frames[23, :, :160] = 0
        self.frames[62] = 255
        self.frames[103] = 0
        result = flash_metrics(self.frames, 5)
        self.assertEqual((result["badLeft"], result["badRight"], result["both"]), (3, 2, 2))

    def test_frozen_or_identical_eyes_cannot_pass(self):
        with self.assertRaisesRegex(RuntimeError, "not updating"):
            flash_metrics(np.repeat(self.frames[:1], 120, axis=0), 5)
        self.frames[:, :, 160:] = self.frames[:, :, :160]
        with self.assertRaisesRegex(RuntimeError, "mono"):
            flash_metrics(self.frames, 5)

    def test_stable_pattern(self):
        report = flash_metrics(self.frames, 5)
        self.assertEqual(report["badLeft"] + report["badRight"], 0)

    def test_replay_rejects_blank_views_and_small_pointer(self):
        views = np.zeros((4, 100, 100), np.uint8)
        views[1, 40:45, 40:45] = 255
        views[2] = 170
        views[3, 20:80, 20:80] = 120
        _, visible = visible_windows(views)
        np.testing.assert_array_equal(visible, [False, False, False, True])

    def test_replay_projects_translation_and_roll_together(self):
        eye = np.array([-.5, .5, .5, -.5, 0, 0, 0, 0, 0, 0, 1])
        first = np.array([0, 0, 0, 0, 0, 0, 1])
        second = np.array([.1, 0, 0, 0, 0, np.sqrt(.5), np.sqrt(.5)])
        points = np.array([[69.5, 49.5]])
        result = predicted(points, first, second, eye, (100, 100), 1.)
        np.testing.assert_allclose(result, [[49.5, 59.5]], atol=.001)


if __name__ == "__main__":
    unittest.main()
