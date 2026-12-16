"""Portable unit tests for the Linux receiver.

No /dev/uinput or Wayland session is needed: only pure state machines and
subprocess boundaries are exercised. Run: python -m unittest discover -s tests -v
"""
import importlib.util
import os
import random
import struct
import sys
import types
import unittest
import zlib
from unittest import mock

if os.name == "nt":
    sys.modules.setdefault("fcntl", types.ModuleType("fcntl"))

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SPEC = importlib.util.spec_from_file_location("hotkvm_receiver", os.path.join(ROOT, "client-linux.py"))
hk = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(hk)


def make_png(width, height, seed):
    rnd = random.Random(seed)
    raw = bytearray()
    for _y in range(height):
        raw.append(0)
        for _x in range(width):
            raw.extend((rnd.randrange(256), rnd.randrange(256), rnd.randrange(256)))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xffffffff)

    return (hk.PNG_SIGNATURE + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes(raw), 1)) + chunk(b"IEND", b""))


class FakeSock:
    def __init__(self):
        self.sent = []

    def sendall(self, data):
        self.sent.append(bytes(data))


class FakeRun:
    def __init__(self, stdout=b"", returncode=0):
        self.stdout = stdout
        self.returncode = returncode


class ReleaseStateTests(unittest.TestCase):
    def test_held_key_and_buttons_are_released_with_sync(self):
        events = []
        with mock.patch.object(hk.Sink, "emit", side_effect=lambda fd, t, c, v: events.append(("emit", fd, t, c, v))), \
             mock.patch.object(hk.Sink, "syn", side_effect=lambda fd: events.append(("syn", fd))):
            sink = hk.Sink.__new__(hk.Sink)
            sink.kbd, sink.mouse = 10, 20
            sink.keys_down, sink.buttons_down = set(), set()
            sink.button(0, True)
            sink.button(0, True)
            sink.button(3, True)
            sink.key(0, 0x41, True, False)
            sink.key(0, 0x42, True, False)
            sink.key(0, 0x42, False, False)
            self.assertEqual(sink.buttons_down, {hk.BTN_LEFT, hk.BTN_SIDE})
            self.assertEqual(sink.keys_down, {hk.VK[0x41]})
            events.clear()
            sink.release_all()
            buttons = sorted((e[3], e[4]) for e in events if e[0] == "emit" and e[1] == 20)
            keys = [(e[3], e[4]) for e in events if e[0] == "emit" and e[1] == 10]
            self.assertEqual(buttons, sorted([(hk.BTN_LEFT, 0), (hk.BTN_SIDE, 0)]))
            self.assertEqual(keys, [(hk.VK[0x41], 0)])
            self.assertEqual([e for e in events if e[0] == "syn"], [("syn", 20), ("syn", 10)])
            self.assertFalse(sink.keys_down or sink.buttons_down)
            events.clear()
            sink.release_all()
            self.assertEqual(events, [])


class LinkStateTests(unittest.TestCase):
    def test_enable_echo_and_disable(self):
        sock = FakeSock()
        state = hk.LinkState()
        state.attach(sock)
        data = "E5 复制→台式机✓".encode("utf-8")
        self.assertFalse(state.is_enabled())
        self.assertFalse(state.should_send(data))
        state.set_enabled(True)
        self.assertTrue(state.should_send(data))
        state.note_server_clipboard(data)
        self.assertFalse(state.should_send(data))
        self.assertTrue(state.should_send(b"different"))
        state.note_server_clipboard(data)
        state.server_at -= hk.CLIPBOARD_ECHO_SECONDS + 0.1
        self.assertTrue(state.should_send(data))
        state.set_enabled(False)
        self.assertFalse(state.should_send(data))
        state.detach(sock)
        self.assertFalse(state.send(b"x"))

    def test_image_echo_uses_content_hash(self):
        sock = FakeSock()
        state = hk.LinkState()
        state.attach(sock)
        state.set_enabled(True)
        img = make_png(8, 8, 1)
        state.note_server_image(img)
        self.assertFalse(state.should_send_image(img))
        self.assertTrue(state.should_send_image(make_png(8, 8, 2)))
        state.note_server_image(img)
        state.server_image_at -= hk.CLIPBOARD_ECHO_SECONDS + 0.1
        self.assertTrue(state.should_send_image(img))
        state.set_enabled(False)
        self.assertFalse(state.should_send_image(img))


class ClipboardWatcherTests(unittest.TestCase):
    def test_image_chunks_reassemble_and_echo_is_suppressed(self):
        sock = FakeSock()
        state = hk.LinkState()
        state.attach(sock)
        state.observe_local(None, None)  # watcher's startup baseline
        state.set_enabled(True)
        watcher = hk.ClipboardWatcher(state)
        img = make_png(240, 200, 3)
        self.assertGreater(len(img), hk.IMAGE_CHUNK_BYTES)
        with mock.patch.object(hk, "read_local_clipboard", return_value=("image", img)):
            watcher.on_change()
        self.assertGreater(len(sock.sent), 1)
        out, received = None, 0
        for frame in sock.sent:
            self.assertEqual(frame[0], hk.T_IMAGE_CHUNK_UP)
            total, offset, count = struct.unpack("<iii", frame[1:13])
            self.assertEqual(len(frame), 13 + count)
            self.assertLessEqual(count, hk.IMAGE_CHUNK_BYTES)
            if out is None:
                out = bytearray(total)
            self.assertEqual((total, offset), (len(out), received))
            out[offset:offset + count] = frame[13:]
            received += count
        self.assertEqual(received, len(img))
        self.assertEqual(bytes(out), img)

        state.note_server_image(img)
        sock.sent.clear()
        with mock.patch.object(hk, "read_local_clipboard", return_value=("image", img)):
            watcher.on_change()  # same content event -> fingerprint/echo skip
        self.assertEqual(sock.sent, [])

    def test_disabled_and_oversize_and_bad_signature_send_nothing(self):
        sock = FakeSock()
        state = hk.LinkState()
        state.attach(sock)
        state.observe_local(None, None)
        watcher = hk.ClipboardWatcher(state)
        img = make_png(16, 16, 4)
        with mock.patch.object(hk, "read_local_clipboard", return_value=("image", img)):
            watcher.on_change()  # disabled
        self.assertEqual(sock.sent, [])
        state.set_enabled(True)
        huge = hk.PNG_SIGNATURE + b"x" * hk.MAX_IMAGE_BYTES
        with mock.patch.object(hk, "read_local_clipboard", return_value=("image", huge)):
            watcher.on_change()
        self.assertEqual(sock.sent, [])
        with mock.patch.object(hk, "read_local_clipboard", return_value=("image", b"not png")):
            watcher.on_change()
        self.assertEqual(sock.sent, [])

    def test_text_upstream_still_works(self):
        sock = FakeSock()
        state = hk.LinkState()
        state.attach(sock)
        state.observe_local(None, None)
        state.set_enabled(True)
        watcher = hk.ClipboardWatcher(state)
        data = "hello 文本".encode("utf-8")
        with mock.patch.object(hk, "read_local_clipboard", return_value=("text", data)):
            watcher.on_change()
        self.assertEqual(len(sock.sent), 1)
        self.assertEqual(sock.sent[0][0], hk.T_CLIPBOARD_UP)
        self.assertEqual(struct.unpack("<i", sock.sent[0][1:5])[0], len(data))
        self.assertEqual(sock.sent[0][5:], data)


class WaylandBoundaryTests(unittest.TestCase):
    def test_text_preferred_then_image_and_sensitive_mime_skipped(self):
        calls = []
        img = make_png(4, 4, 9)

        def fake_run(args, **_kwargs):
            calls.append(args)
            if "--list-types" in args:
                return FakeRun(b"text/plain\ntext/plain;charset=utf-8\nimage/png\n")
            if "--type" in args and args[-1] == "text/plain;charset=utf-8":
                return FakeRun(b"hello")
            if "--type" in args and args[-1] == "image/png":
                return FakeRun(img)
            return FakeRun(b"", 1)

        with mock.patch.object(hk.subprocess, "run", side_effect=fake_run):
            self.assertEqual(hk.read_local_clipboard(), ("text", b"hello"))
        def fake_image(args, **_kwargs):
            if "--list-types" in args:
                return FakeRun(b"image/png\n")
            return FakeRun(img)

        with mock.patch.object(hk.subprocess, "run", side_effect=fake_image):
            self.assertEqual(hk.read_local_clipboard(), ("image", img))
        with mock.patch.object(hk.subprocess, "run", return_value=FakeRun(b"image/png\nx-kde-passwordManagerHint\n")):
            self.assertEqual(hk.read_local_clipboard(), (None, None))
        self.assertTrue(calls)

    def test_wl_copy_text_and_image_boundaries(self):
        calls = []
        img = make_png(4, 4, 5)

        def fake_run(args, **kwargs):
            calls.append((args, kwargs))
            return FakeRun(returncode=0)

        with mock.patch.object(hk.subprocess, "run", side_effect=fake_run):
            sink = hk.Sink.__new__(hk.Sink)
            text = "中文✓\nline".encode("utf-8")
            self.assertTrue(sink.clipboard(text))
            self.assertEqual(calls[-1][0], ["wl-copy"])
            self.assertEqual(calls[-1][1]["input"], text)
            calls.clear()
            self.assertFalse(sink.clipboard(b"\xff\xfe"))
            self.assertEqual(calls, [])
            self.assertTrue(sink.clipboard_image(img))
            self.assertEqual(calls[-1][0], ["wl-copy", "--type", "image/png"])
            self.assertEqual(calls[-1][1]["input"], img)
            calls.clear()
            self.assertFalse(sink.clipboard_image(b"not png"))
            self.assertEqual(calls, [])

    def test_protocol_snapshot(self):
        self.assertEqual((hk.APP_VERSION, hk.WIRE_VERSION), ("0.4", 4))
        self.assertEqual((hk.CAP_CLIPBOARD_TEXT, hk.CAP_CLIPBOARD_UP, hk.CAP_CLIPBOARD_IMAGE, hk.CAP_CLIPBOARD_IMAGE_UP),
                         (0x01, 0x02, 0x04, 0x08))
        self.assertEqual((hk.T_CLIPBOARD_MODE, hk.T_CLIPBOARD_UP, hk.T_IMAGE_CHUNK_DOWN, hk.T_IMAGE_CHUNK_UP),
                         (11, 12, 13, 14))


if __name__ == "__main__":
    unittest.main()
