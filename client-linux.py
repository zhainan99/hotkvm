#!/usr/bin/env python3
"""HotKvm Linux receiver: TCP client -> uinput virtual keyboard and mouse.

Usage: hotkvm_client.py [name] [server-host]
No third-party packages. The user running it must be able to write /dev/uinput.
"""
import fcntl
import hashlib
import hmac
import os
import signal
import shutil
import socket
import struct
import subprocess
import sys
import threading
import time

PORT = 24810
T_HELLO, T_MOVE, T_BUTTON, T_WHEEL, T_KEY, T_ACTIVATE, T_PING = 1, 2, 3, 4, 5, 6, 7
T_CLIENT_INFO, T_PONG, T_CLIPBOARD_TEXT = 8, 9, 10
T_CLIPBOARD_MODE, T_CLIPBOARD_UP = 11, 12
T_IMAGE_CHUNK_DOWN, T_IMAGE_CHUNK_UP = 13, 14
T_AUTH_CHALLENGE, T_AUTH_RESPONSE, T_AUTH_OK = 15, 16, 17
APP_VERSION = '0.5'
WIRE_VERSION = 5
CAP_CLIPBOARD_TEXT = 0x01
CAP_CLIPBOARD_UP = 0x02
CAP_CLIPBOARD_IMAGE = 0x04
CAP_CLIPBOARD_IMAGE_UP = 0x08
MAX_CLIPBOARD_BYTES = 256 * 1024
MAX_IMAGE_BYTES = 8 * 1024 * 1024
IMAGE_CHUNK_BYTES = 32 * 1024
CLIPBOARD_ECHO_SECONDS = 2.0
PNG_SIGNATURE = b'\x89PNG\r\n\x1a\n'
AUTH_CONTEXT = b'HotKvm-Auth-v1'
KEY_BYTES = 32

# linux/input-event-codes.h
EV_SYN, EV_KEY, EV_REL = 0, 1, 2
BTN_LEFT, BTN_RIGHT, BTN_MIDDLE, BTN_SIDE, BTN_EXTRA = 0x110, 0x111, 0x112, 0x113, 0x114
REL_HWHEEL, REL_WHEEL = 6, 8
REL_X, REL_Y = 0, 1

UI_DEV_CREATE = 0x5501
UI_DEV_DESTROY = 0x5502
UI_DEV_SETUP = 0x405C5503
UI_SET_EVBIT = 0x40045564
UI_SET_KEYBIT = 0x40045565
UI_SET_RELBIT = 0x40045566

# Windows virtual-key -> Linux KEY_* (US layout semantics)
VK = {}
_letters = {
    'Q': 16, 'W': 17, 'E': 18, 'R': 19, 'T': 20, 'Y': 21, 'U': 22, 'I': 23, 'O': 24, 'P': 25,
    'A': 30, 'S': 31, 'D': 32, 'F': 33, 'G': 34, 'H': 35, 'J': 36, 'K': 37, 'L': 38,
    'Z': 44, 'X': 45, 'C': 46, 'V': 47, 'B': 48, 'N': 49, 'M': 50,
}
for _ch, _code in _letters.items():
    VK[ord(_ch)] = _code
_digits = {'1': 2, '2': 3, '3': 4, '4': 5, '5': 6, '6': 7, '7': 8, '8': 9, '9': 10, '0': 11}
for _ch, _code in _digits.items():
    VK[ord(_ch)] = _code
VK.update({
    0x08: 14, 0x09: 15, 0x0D: 28, 0x10: 42, 0x11: 29, 0x12: 56, 0x13: 119, 0x14: 58,
    0x1B: 1, 0x20: 57, 0x21: 104, 0x22: 109, 0x23: 107, 0x24: 102, 0x25: 105,
    0x26: 103, 0x27: 106, 0x28: 108, 0x2C: 99, 0x2D: 110, 0x2E: 111,
    0x5B: 125, 0x5C: 126, 0x5D: 139,
    0x60: 82, 0x61: 79, 0x62: 80, 0x63: 81, 0x64: 75, 0x65: 76, 0x66: 77, 0x67: 71,
    0x68: 72, 0x69: 73, 0x6A: 55, 0x6B: 78, 0x6C: 121, 0x6D: 74, 0x6E: 83, 0x6F: 98,
    0x70: 59, 0x71: 60, 0x72: 61, 0x73: 62, 0x74: 63, 0x75: 64, 0x76: 65, 0x77: 66,
    0x78: 67, 0x79: 68, 0x7A: 87, 0x7B: 88,
    0x7C: 183, 0x7D: 184, 0x7E: 185, 0x7F: 186, 0x80: 187, 0x81: 188, 0x82: 189,
    0x83: 190, 0x84: 191, 0x85: 192, 0x86: 193, 0x87: 194,
    0x90: 69, 0x91: 70, 0xA0: 42, 0xA1: 54, 0xA2: 29, 0xA3: 97, 0xA4: 56, 0xA5: 100,
    0xBA: 39, 0xBB: 13, 0xBC: 51, 0xBD: 12, 0xBE: 52, 0xBF: 53, 0xC0: 41,
    0xDB: 26, 0xDC: 43, 0xDD: 27, 0xDE: 40, 0xE2: 86,
    0xAD: 113, 0xAE: 114, 0xAF: 115, 0xB3: 164, 0xB0: 163, 0xB1: 165, 0xB2: 166,
})

def _ioctl(fd, nr, arg=0):
    fcntl.ioctl(fd, nr, arg)

def create_uinput(name, keys=(), rels=()):
    fd = os.open('/dev/uinput', os.O_WRONLY | os.O_NONBLOCK)
    _ioctl(fd, UI_SET_EVBIT, EV_KEY)
    for k in keys:
        _ioctl(fd, UI_SET_KEYBIT, k)
    if rels:
        _ioctl(fd, UI_SET_EVBIT, EV_REL)
        for r in rels:
            _ioctl(fd, UI_SET_RELBIT, r)
    setup = struct.pack('<4H80sI', 0x03, 0x1209, 0x0001, 1, name.encode('utf-8')[:79], 0)
    _ioctl(fd, UI_DEV_SETUP, setup)
    _ioctl(fd, UI_DEV_CREATE)
    return fd

class Sink:
    def __init__(self):
        keyboard_keys = sorted(set(VK.values()))
        self.kbd = create_uinput('HotKvm Virtual Keyboard', keys=keyboard_keys)
        self.mouse = create_uinput('HotKvm Virtual Mouse',
                                   keys=(BTN_LEFT, BTN_RIGHT, BTN_MIDDLE, BTN_SIDE, BTN_EXTRA),
                                   rels=(REL_X, REL_Y, REL_WHEEL, REL_HWHEEL))
        self.keys_down = set()
        self.buttons_down = set()
        time.sleep(0.2)
        print('uinput keyboard fd=%d mouse fd=%d' % (self.kbd, self.mouse), flush=True)

    @staticmethod
    def emit(fd, ev_type, code, value):
        os.write(fd, struct.pack('<qqHHi', 0, 0, ev_type, code, value))

    @staticmethod
    def syn(fd):
        os.write(fd, struct.pack('<qqHHi', 0, 0, EV_SYN, 0, 0))

    def move(self, dx, dy):
        if dx:
            self.emit(self.mouse, EV_REL, REL_X, dx)
        if dy:
            self.emit(self.mouse, EV_REL, REL_Y, dy)
        self.syn(self.mouse)

    def button(self, b, down):
        codes = (BTN_LEFT, BTN_RIGHT, BTN_MIDDLE, BTN_SIDE, BTN_EXTRA)
        if b >= len(codes):
            return
        code = codes[b]
        if down:
            self.buttons_down.add(code)
        else:
            self.buttons_down.discard(code)
        self.emit(self.mouse, EV_KEY, code, 1 if down else 0)
        self.syn(self.mouse)

    def wheel(self, delta, horizontal):
        if not delta:
            return
        steps = int(delta / 120.0)
        if steps == 0:
            steps = 1 if delta > 0 else -1
        self.emit(self.mouse, EV_REL, REL_HWHEEL if horizontal else REL_WHEEL, steps)
        self.syn(self.mouse)

    def key(self, scan, vk, down, ext):
        code = VK.get(vk)
        if code is None:
            print('unmapped key vk=0x%02X scan=0x%02X' % (vk, scan), flush=True)
            return
        if down:
            self.keys_down.add(code)
        else:
            self.keys_down.discard(code)
        self.emit(self.kbd, EV_KEY, code, 1 if down else 0)
        self.syn(self.kbd)

    def release_all(self):
        if self.buttons_down:
            for code in self.buttons_down:
                self.emit(self.mouse, EV_KEY, code, 0)
            self.syn(self.mouse)
            self.buttons_down.clear()
        if self.keys_down:
            for code in self.keys_down:
                self.emit(self.kbd, EV_KEY, code, 0)
            self.syn(self.kbd)
            self.keys_down.clear()

    def clipboard(self, data):
        try:
            data.decode('utf-8')
        except UnicodeDecodeError:
            print('clipboard skipped: invalid utf-8', flush=True)
            return False
        try:
            result = subprocess.run(['wl-copy'], input=data, stdout=subprocess.DEVNULL,
                                    stderr=subprocess.DEVNULL, timeout=2.0)
        except (OSError, subprocess.TimeoutExpired) as e:
            print('clipboard failed: %s' % type(e).__name__, flush=True)
            return False
        if result.returncode != 0:
            print('clipboard failed: wl-copy exit %d' % result.returncode, flush=True)
            return False
        print('clipboard text applied bytes=%d' % len(data), flush=True)
        return True

    def clipboard_image(self, data):
        if not data.startswith(PNG_SIGNATURE):
            print('clipboard image skipped: invalid png', flush=True)
            return False
        try:
            result = subprocess.run(['wl-copy', '--type', 'image/png'], input=data, stdout=subprocess.DEVNULL,
                                    stderr=subprocess.DEVNULL, timeout=2.0)
        except (OSError, subprocess.TimeoutExpired) as e:
            print('clipboard image failed: %s' % type(e).__name__, flush=True)
            return False
        if result.returncode != 0:
            print('clipboard image failed: wl-copy exit %d' % result.returncode, flush=True)
            return False
        print('clipboard image applied bytes=%d' % len(data), flush=True)
        return True

    def close(self):
        for fd in (getattr(self, 'kbd', None), getattr(self, 'mouse', None)):
            if fd is not None:
                try:
                    _ioctl(fd, UI_DEV_DESTROY)
                except OSError:
                    pass
                try:
                    os.close(fd)
                except OSError:
                    pass

class LinkState:
    def __init__(self):
        self.lock = threading.RLock()
        self.send_lock = threading.Lock()
        self.sock = None
        self.enabled = False
        self.server_hash = None
        self.server_at = 0.0
        self.server_image_at = 0.0
        self.server_image_hash = None
        self.local_fingerprint = None
        self.local_primed = False
        self.stop_event = threading.Event()
        self.watcher_proc = None

    def attach(self, sock):
        with self.lock:
            self.sock = sock
            self.enabled = False
            self.server_hash = None
            self.server_image_at = 0.0
            self.server_image_hash = None

    def detach(self, sock):
        with self.lock:
            if self.sock is sock:
                self.sock = None
                self.enabled = False
                self.server_hash = None
                self.server_image_at = 0.0
                self.server_image_hash = None

    def send(self, data):
        with self.send_lock:
            with self.lock:
                sock = self.sock
            if sock is None:
                return False
            try:
                sock.sendall(data)
                return True
            except OSError:
                return False

    def set_enabled(self, enabled):
        with self.lock:
            self.enabled = enabled
            if not enabled:
                self.server_hash = None
                self.server_image_at = 0.0
                self.server_image_hash = None

    def is_enabled(self):
        with self.lock:
            return self.enabled and self.sock is not None

    def note_server_clipboard(self, data):
        with self.lock:
            self.server_hash = hashlib.sha256(data).digest()
            self.server_at = time.monotonic()
            self.server_image_at = 0.0
            self.server_image_hash = None

    def note_server_image(self, data):
        with self.lock:
            self.server_hash = None
            self.server_image_hash = hashlib.sha256(data).digest()
            self.server_image_at = time.monotonic()

    def should_send(self, data):
        with self.lock:
            if not self.enabled or self.sock is None:
                return False
            if self.server_hash is not None and time.monotonic() - self.server_at <= CLIPBOARD_ECHO_SECONDS:
                if hashlib.sha256(data).digest() == self.server_hash:
                    print('clipboard upstream skipped: server echo', flush=True)
                    return False
            self.server_hash = None
            self.server_image_at = 0.0
            self.server_image_hash = None
            return True

    def should_send_image(self, data):
        with self.lock:
            if not self.enabled or self.sock is None:
                return False
            if self.server_image_hash is not None and time.monotonic() - self.server_image_at <= CLIPBOARD_ECHO_SECONDS:
                if hashlib.sha256(data).digest() == self.server_image_hash:
                    print('clipboard upstream skipped: server image echo', flush=True)
                    return False
            self.server_image_at = 0.0
            self.server_image_hash = None
            return True

    def observe_local(self, kind, data):
        fingerprint = None if not data else (kind, hashlib.sha256(data).digest())
        with self.lock:
            previous = self.local_fingerprint
            was_primed = self.local_primed
            self.local_fingerprint = fingerprint
            self.local_primed = True
            return was_primed and fingerprint is not None and fingerprint != previous

    def stop(self):
        self.stop_event.set()
        with self.lock:
            proc = self.watcher_proc
        if proc is not None:
            try:
                proc.terminate()
            except OSError:
                pass


def _wl_run(args, timeout=1.5):
    try:
        return subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=timeout)
    except (OSError, subprocess.TimeoutExpired):
        return None


def read_local_clipboard():
    listed = _wl_run(['wl-paste', '--list-types'])
    if listed is None or listed.returncode != 0:
        return None, None
    try:
        types = listed.stdout.decode('utf-8', 'replace').lower().splitlines()
    except Exception:
        return None, None
    for mime in types:
        if 'secret' in mime or 'password' in mime or 'keepass' in mime:
            print('clipboard upstream skipped: source marked sensitive', flush=True)
            return None, None
    for mime in ('text/plain;charset=utf-8', 'text/plain', 'UTF8_STRING'):
        if mime.lower() not in types:
            continue
        got = _wl_run(['wl-paste', '--no-newline', '--type', mime])
        if got is not None and got.returncode == 0:
            if got.stdout:
                return 'text', got.stdout
    if 'image/png' in types:
        got = _wl_run(['wl-paste', '--type', 'image/png'])
        if got is not None and got.returncode == 0 and got.stdout:
            return 'image', got.stdout
    return None, None


class ClipboardWatcher(threading.Thread):
    def __init__(self, state):
        super().__init__(name='HotKvmClipboardWatch', daemon=True)
        self.state = state

    def run(self):
        state = self.state
        while not state.stop_event.is_set():
            proc = None
            try:
                proc = subprocess.Popen(['wl-paste', '--watch', 'echo', 'CHANGED'],
                                        stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
                with state.lock:
                    state.watcher_proc = proc
                kind, data = read_local_clipboard()
                state.observe_local(kind, data)
                for _line in proc.stdout:
                    if state.stop_event.is_set():
                        break
                    self.on_change()
            except Exception as e:
                if not state.stop_event.is_set():
                    print('clipboard watcher error: %s' % type(e).__name__, flush=True)
            finally:
                with state.lock:
                    if state.watcher_proc is proc:
                        state.watcher_proc = None
                if proc is not None:
                    try:
                        proc.terminate()
                        proc.wait(timeout=1.0)
                    except Exception:
                        try:
                            proc.kill()
                        except OSError:
                            pass
            if state.stop_event.wait(0.5):
                break

    def on_change(self):
        kind, data = read_local_clipboard()
        if not self.state.observe_local(kind, data):
            return
        if not self.state.is_enabled():
            return
        if kind == 'text':
            if len(data) > MAX_CLIPBOARD_BYTES:
                print('clipboard upstream skipped: too large bytes=%d' % len(data), flush=True)
                return
            if not self.state.should_send(data):
                return
            frame = bytes((T_CLIPBOARD_UP,)) + struct.pack('<i', len(data)) + data
            if self.state.send(frame):
                print('clipboard text sent upstream bytes=%d' % len(data), flush=True)
            else:
                print('clipboard upstream send failed', flush=True)
            return
        if kind == 'image':
            if len(data) > MAX_IMAGE_BYTES:
                print('clipboard upstream skipped: image too large bytes=%d' % len(data), flush=True)
                return
            if not data.startswith(PNG_SIGNATURE):
                print('clipboard upstream skipped: invalid png', flush=True)
                return
            if not self.state.should_send_image(data):
                return
            if self.send_image(data):
                print('clipboard image sent upstream bytes=%d' % len(data), flush=True)
            else:
                print('clipboard upstream image send failed', flush=True)

    def send_image(self, data):
        total = len(data)
        offset = 0
        while offset < total:
            if not self.state.is_enabled():
                return False
            chunk = data[offset:offset + IMAGE_CHUNK_BYTES]
            frame = bytes((T_IMAGE_CHUNK_UP,)) + struct.pack('<iii', total, offset, len(chunk)) + chunk
            if not self.state.send(frame):
                return False
            offset += len(chunk)
        return True


def auth_key_path():
    return os.environ.get('HOTKVM_KEY_FILE') or os.path.expanduser('~/.config/hotkvm/secret.key')


def load_auth_key():
    path = auth_key_path()
    try:
        with open(path, 'rb') as f:
            key = f.read(KEY_BYTES + 1)
    except OSError as e:
        raise SystemExit('cannot read auth key %s: %s' % (path, e.strerror))
    if len(key) != KEY_BYTES:
        raise SystemExit('auth key must be exactly %d bytes: %s' % (KEY_BYTES, path))
    return key


def auth_proof(key, role, name_bytes, server_nonce, client_nonce):
    message = AUTH_CONTEXT + b'|' + role + b'|' + name_bytes + b'|' + server_nonce + client_nonce
    return hmac.new(key, message, hashlib.sha256).digest()


def recv_exact_sock(sock, count):
    data = bytearray()
    while len(data) < count:
        chunk = sock.recv(count - len(data))
        if not chunk:
            raise EOFError('connection closed during authentication')
        data.extend(chunk)
    return bytes(data)


def main():
    name = sys.argv[1] if len(sys.argv) > 1 else 'e5'
    host = sys.argv[2] if len(sys.argv) > 2 else '127.0.0.1'
    port = PORT
    if len(sys.argv) > 3:
        port = int(sys.argv[3])
        if port < 1 or port > 65535:
            raise SystemExit('invalid port')
    stop = False

    def _term(signum, frame):
        nonlocal stop
        stop = True
        raise SystemExit(0)

    signal.signal(signal.SIGTERM, _term)
    signal.signal(signal.SIGINT, _term)
    key = load_auth_key()
    sink = Sink()
    state = LinkState()
    can_receive = bool(shutil.which('wl-copy') and os.environ.get('WAYLAND_DISPLAY'))
    capabilities = (CAP_CLIPBOARD_TEXT | CAP_CLIPBOARD_IMAGE) if can_receive else 0
    if can_receive and shutil.which('wl-paste'):
        capabilities |= CAP_CLIPBOARD_UP | CAP_CLIPBOARD_IMAGE_UP
    watcher = ClipboardWatcher(state) if (capabilities & CAP_CLIPBOARD_UP) else None
    if watcher is not None:
        watcher.start()
    print('HotKvm receiver v%s capabilities=0x%02X' % (APP_VERSION, capabilities), flush=True)
    try:
        while not stop:
            sock = None
            f = None
            try:
                sock = socket.create_connection((host, port), timeout=3)
                sock.settimeout(5)
                sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                name_bytes = name.encode('ascii')
                sock.sendall(bytes((T_HELLO, len(name))) + name_bytes)
                if sock.recv(1) != bytes((T_AUTH_CHALLENGE,)):
                    raise OSError('authentication challenge expected')
                server_nonce = recv_exact_sock(sock, 32)
                client_nonce = os.urandom(32)
                client_proof = auth_proof(key, b'client', name_bytes, server_nonce, client_nonce)
                sock.sendall(bytes((T_AUTH_RESPONSE,)) + client_nonce + client_proof)
                if sock.recv(1) != bytes((T_AUTH_OK,)):
                    raise OSError('authentication rejected')
                server_proof = recv_exact_sock(sock, 32)
                expected_server = auth_proof(key, b'server', name_bytes, server_nonce, client_nonce)
                if not hmac.compare_digest(server_proof, expected_server):
                    raise OSError('server authentication failed')
                sock.settimeout(None)
                state.attach(sock)
                sock.sendall(bytes((T_CLIENT_INFO, WIRE_VERSION, capabilities)))
                print('connected to %s:%d as %s' % (host, port, name), flush=True)
                f = sock.makefile('rb')
                incoming_image = None
                incoming_total = 0
                incoming_offset = 0
                while not stop:
                    b = f.read(1)
                    if not b:
                        break
                    t = b[0]
                    if t == T_MOVE:
                        dx, dy = struct.unpack('<ii', f.read(8))
                        sink.move(dx, dy)
                    elif t == T_BUTTON:
                        btn, down = struct.unpack('<BB', f.read(2))
                        sink.button(btn, down != 0)
                    elif t == T_WHEEL:
                        delta, horiz = struct.unpack('<iB', f.read(5))
                        sink.wheel(delta, horiz != 0)
                    elif t == T_KEY:
                        scan, vk, down, ext = struct.unpack('<iiBB', f.read(10))
                        sink.key(scan, vk, down != 0, ext != 0)
                    elif t == T_ACTIVATE:
                        sink.release_all()
                        print('activated', flush=True)
                    elif t == T_CLIPBOARD_TEXT:
                        length = struct.unpack('<i', f.read(4))[0]
                        if length <= 0 or length > MAX_CLIPBOARD_BYTES:
                            print('invalid clipboard frame length %d, reconnecting' % length, flush=True)
                            break
                        data = f.read(length)
                        if len(data) != length:
                            raise OSError('truncated clipboard frame')
                        state.note_server_clipboard(data)
                        sink.clipboard(data)
                    elif t == T_IMAGE_CHUNK_DOWN:
                        header = f.read(12)
                        if len(header) != 12:
                            raise OSError('truncated image header')
                        total, off, clen = struct.unpack('<iii', header)
                        if clen <= 0 or clen > IMAGE_CHUNK_BYTES:
                            raise OSError('bad image chunk length %d' % clen)
                        chunk = f.read(clen)
                        if len(chunk) != clen:
                            raise OSError('truncated image chunk')
                        if total <= 0 or total > MAX_IMAGE_BYTES or off < 0 or clen > total or off > total - clen:
                            print('invalid image chunk', flush=True)
                            incoming_image = None
                            continue
                        if incoming_image is None or incoming_total != total or incoming_offset != off:
                            if off != 0:
                                print('image chunk gap, discarding partial', flush=True)
                                incoming_image = None
                                continue
                            incoming_image = bytearray(total)
                            incoming_total = total
                            incoming_offset = 0
                        incoming_image[off:off + clen] = chunk
                        incoming_offset = off + clen
                        if incoming_offset == total:
                            png = bytes(incoming_image)
                            incoming_image = None
                            incoming_offset = 0
                            if not png.startswith(PNG_SIGNATURE):
                                print('invalid png from server', flush=True)
                                continue
                            state.note_server_image(png)
                            sink.clipboard_image(png)
                    elif t == T_CLIPBOARD_MODE:
                        flag = f.read(1)
                        if len(flag) != 1:
                            raise OSError('truncated clipboard mode')
                        state.set_enabled(flag != b'\x00')
                        if flag == b'\x00':
                            incoming_image = None
                            incoming_offset = 0
                        print('clipboard mode %s' % ('on' if flag != b'\x00' else 'off'), flush=True)
                    elif t == T_PING:
                        if not state.send(bytes((T_PONG,))):
                            raise OSError('pong send failed')
                    else:
                        print('unknown frame %d, reconnecting' % t, flush=True)
                        break
            except (OSError, EOFError, struct.error) as e:
                if stop:
                    break
                print('connection error: %s' % e, flush=True)
            finally:
                if f is not None:
                    try:
                        f.close()
                    except OSError:
                        pass
                if sock is not None:
                    state.detach(sock)
                    try:
                        sock.close()
                    except OSError:
                        pass
                sink.release_all()
            if not stop:
                time.sleep(1.0)
    finally:
        state.stop()
        if watcher is not None:
            watcher.join(timeout=2.0)
        sink.close()

if __name__ == '__main__':
    main()
