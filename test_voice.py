# SPDX-License-Identifier: LicenseRef-MITNC-1.0
"""只用临时数据库和模拟队列，不录音、不向 Codex 发送消息。"""
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase, main
from unittest.mock import Mock, patch
from uuid import uuid4
import contextlib
import queue
import sqlite3
import subprocess

import prepare_model
import voice


class CaptureTests(TestCase):
    def setUp(self):
        self.rec = voice.Recorder(None)
        self.out = queue.Queue(maxsize=1)
        for name, obj in [("OUTBOX", self.out), ("emit", Mock()), ("transcribe", Mock(return_value="测试"))]:
            p = patch.object(voice, name, obj)
            p.start()
            self.addCleanup(p.stop)
        self.rec.job = {"target": str(uuid4()), "test": False}

    def test_preview_never_sends(self):
        self.rec.job["test"] = True
        self.rec.stop(True)
        voice.emit.assert_any_call("preview", text="测试")
        self.assertTrue(self.out.empty())

    def test_missing_binding_or_mode_defaults_to_preview(self):
        for job in [{"target": "", "test": False}, {"target": str(uuid4())}]:
            self.rec.job = job
            self.rec.stop(True)
            self.assertTrue(self.out.empty())

    def test_cancel_and_overflow_drop_audio(self):
        self.rec.stop(False)
        self.rec.job = {"test": False, "target": str(uuid4())}
        self.rec.bad = True
        self.rec.stop(True)
        voice.transcribe.assert_not_called()
        self.assertTrue(self.out.empty())

    def test_submit_once_to_press_time_target(self):
        target = self.rec.job["target"]
        self.rec.stop(True)
        self.rec.stop(True)
        self.assertEqual(self.out.get_nowait(), (target, "测试"))
        self.assertTrue(self.out.empty())

    def test_queue_full_keeps_earlier_message(self):
        self.out.put_nowait(("old", "旧消息"))
        self.rec.stop(True)
        self.assertEqual(self.out.get_nowait(), ("old", "旧消息"))
        self.assertTrue(self.out.empty())


class DeliveryTests(TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.home = Path(folder.name)
        self.tid, self.mid = str(uuid4()), str(uuid4())
        with contextlib.closing(sqlite3.connect(self.home / "state_5.sqlite")) as db:
            db.execute("""CREATE TABLE threads
                (id, name, title, archived, source, agent_path, thread_source, updated_at)""")
            db.executemany("INSERT INTO threads VALUES (?, '', '  测试   对话 ', ?, 'cli', ?, 'user', 0)",
                           [(self.tid, 0, None), (str(uuid4()), 1, None), (str(uuid4()), 0, "child")])
            db.commit()
        for name, obj in [("HOME", self.home), ("run_cli", Mock()), ("busy", Mock(return_value=True)),
                          ("pending", Mock(return_value=False)), ("time", Mock())]:
            p = patch.object(voice, name, obj)
            p.start()
            self.addCleanup(p.stop)
        msg = f"Queued message {self.mid} for thread {self.tid}"
        voice.run_cli.return_value = subprocess.CompletedProcess([], 0, msg)

    def test_targets_filter_and_read_only(self):
        self.assertEqual(voice.targets(), [{"id": self.tid, "label": "测试 对话"}])
        with self.assertRaises(sqlite3.OperationalError):
            voice.rows("state_5.sqlite", "DELETE FROM threads", ())

    def test_missing_target_never_falls_back(self):
        self.assertEqual(voice.send(str(uuid4()), "测试")[0], "error")
        voice.run_cli.assert_not_called()

    def test_busy_queue_once(self):
        voice.pending.return_value = True
        message = '测试 "引号" & 空格'
        self.assertEqual(voice.send(self.tid, message)[0], "sent")
        voice.run_cli.assert_called_once_with(["queue", "--thread", self.tid, "--message", message], timeout=35)

    def test_idle_resume(self):
        voice.busy.return_value = False
        self.assertEqual(voice.send(self.tid, "测试")[0], "sent")
        self.assertIn("--resume", voice.run_cli.call_args.args[0])

    def test_timeout_never_retries(self):
        voice.run_cli.side_effect = subprocess.TimeoutExpired("queue", 35)
        self.assertEqual(voice.send(self.tid, "测试")[0], "error")
        self.assertEqual(voice.run_cli.call_count, 1)

    def test_unexpected_reply(self):
        voice.run_cli.return_value.stdout = "unknown"
        self.assertEqual(voice.send(self.tid, "测试")[0], "error")
        self.assertEqual(voice.run_cli.call_count, 1)


class OfflineTests(TestCase):
    def test_silence_short_and_overlong(self):
        for frames in (100, voice.RATE, voice.RATE * 62):
            self.assertEqual(voice.transcribe(None, bytes(frames * 2)), "")

    def test_bad_archive_rejected_before_install(self):
        with TemporaryDirectory() as tmp:
            source = Path(tmp) / "bad.tar.bz2"
            dest = Path(tmp) / "model"
            source.write_bytes(b"bad")
            with self.assertRaises(ValueError):
                prepare_model.prepare(source, dest)
            self.assertFalse(dest.exists())


if __name__ == "__main__":
    main()
