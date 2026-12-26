from __future__ import annotations

import asyncio
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from sawflaw_inference import main  # noqa: E402


class WarmUpTest(unittest.TestCase):
    def run_warm_up(self, child: str) -> tuple[SimpleNamespace, list[asyncio.subprocess.Process]]:
        app = SimpleNamespace(state=SimpleNamespace(warm=False))
        spawn, started = asyncio.create_subprocess_exec, []

        async def fake_spawn(*_: str, **options: object) -> asyncio.subprocess.Process:
            started.append(await spawn(sys.executable, "-c", child, **options))
            return started[-1]

        with mock.patch.object(main.asyncio, "create_subprocess_exec", fake_spawn):
            asyncio.run(main._warm_up(app))
        return app, started

    def test_ready_after_the_child_reads_a_real_image(self) -> None:
        child = (
            "import json,sys; d=json.load(sys.stdin); "
            "sys.exit(0 if open(d['mediaPath'],'rb').read(4)==b'\\x89PNG' else 3)"
        )
        app, started = self.run_warm_up(child)
        self.assertTrue(app.state.warm)
        self.assertEqual(started[0].returncode, 0)

    def test_failure_does_not_block_the_service(self) -> None:
        with self.assertLogs(main.logger, "WARNING"):
            app, _ = self.run_warm_up("raise SystemExit(5)")
        self.assertTrue(app.state.warm)

    def test_stuck_child_is_killed(self) -> None:
        with mock.patch.object(main, "WARM_UP_TIMEOUT_SECONDS", 0.5), self.assertLogs(main.logger, "WARNING"):
            app, started = self.run_warm_up("import time; time.sleep(60)")
        self.assertTrue(app.state.warm)
        self.assertLess(started[0].returncode, 0)


if __name__ == "__main__":
    unittest.main()
