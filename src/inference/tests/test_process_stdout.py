from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import textwrap
import unittest


ROOT = Path(__file__).resolve().parents[3]
INFERENCE_DIR = ROOT / "src" / "inference"


class ProcessStdoutTest(unittest.TestCase):
    def test_first_call_writes_only_json_to_stdout_with_fake_model(self) -> None:
        child = textwrap.dedent(
            """\
            import sys
            import types
            from types import SimpleNamespace

            inference_dir = sys.argv[1]
            sys.path.insert(0, inference_dir)

            cv2 = types.ModuleType("cv2")
            cv2.COLOR_RGB2BGR = 1
            cv2.cvtColor = lambda image, code: image
            sys.modules["cv2"] = cv2

            class Pixels:
                shape = (8, 8, 3)

            numpy = types.ModuleType("numpy")
            numpy.asarray = lambda image: Pixels()
            sys.modules["numpy"] = numpy

            class FakeImage:
                def __enter__(self):
                    return self
                def __exit__(self, *args):
                    return False
                def load(self):
                    return None
                def convert(self, mode):
                    return object()

            image = types.ModuleType("PIL.Image")
            image.open = lambda path: FakeImage()
            image_ops = types.ModuleType("PIL.ImageOps")
            image_ops.exif_transpose = lambda value: value
            pil = types.ModuleType("PIL")
            pil.__path__ = []
            pil.Image = image
            pil.ImageOps = image_ops
            pil.UnidentifiedImageError = type("UnidentifiedImageError", (Exception,), {})
            sys.modules.update({"PIL": pil, "PIL.Image": image, "PIL.ImageOps": image_ops})

            class YOLO:
                def __init__(self, model_path):
                    print("Fake YOLO initialized")
                def predict(self, source, conf, verbose):
                    print("Fake YOLO prediction executed")
                    return [SimpleNamespace(boxes=[])]

            class FakeUltralytics(types.ModuleType):
                def __getattr__(self, name):
                    if name == "YOLO":
                        print("Creating new Ultralytics Settings (fake model)")
                        return YOLO
                    raise AttributeError(name)

            ultralytics = FakeUltralytics("ultralytics")
            sys.modules["ultralytics"] = ultralytics

            from sawflaw_inference.process import main
            raise SystemExit(main())
            """
        )
        with tempfile.TemporaryDirectory(prefix="sawflaw-fake-model-") as temporary:
            media = Path(temporary) / "synthetic-placeholder.jpg"
            media.write_bytes(b"fake image; PIL is stubbed in the child process")
            payload = {
                "mediaPath": str(media),
                "modelPath": str(Path(temporary) / "no-model.pt"),
                "confidenceThreshold": 0.1454356163740158,
                "minimumConfidence": 0.01,
            }
            environment = os.environ.copy()
            environment["PYTHONPATH"] = str(INFERENCE_DIR)
            result = subprocess.run(
                [sys.executable, "-c", child, str(INFERENCE_DIR)],
                input=json.dumps(payload),
                text=True,
                capture_output=True,
                cwd=ROOT,
                env=environment,
                timeout=15,
                check=False,
            )

        self.assertEqual(result.returncode, 0, f"stdout={result.stdout!r}; stderr={result.stderr!r}")
        self.assertTrue(result.stdout, f"stderr={result.stderr!r}")
        try:
            decoded = json.loads(result.stdout)
        except json.JSONDecodeError as error:
            self.fail(f"stdout={result.stdout!r}; stderr={result.stderr!r}; error={error}")
        self.assertEqual(decoded, {
            "outcome": "no_detection", "detections": [], "errorCode": None,
        })
        self.assertIn("Creating new Ultralytics Settings", result.stderr)
        self.assertIn("Fake YOLO prediction executed", result.stderr)


if __name__ == "__main__":
    unittest.main()
