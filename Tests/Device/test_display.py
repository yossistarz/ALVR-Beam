import unittest

import numpy as np

from run import flash_metrics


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


if __name__ == "__main__":
    unittest.main()
