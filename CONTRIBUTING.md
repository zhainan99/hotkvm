# Contributing

HotKvm is currently a small Windows-first project. Keep changes narrow and protocol-compatible.

## Build and check

Windows (stock .NET Framework 4.8 `csc`, no NuGet packages):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Linux receiver syntax check:

```sh
python3 -m py_compile client-linux.py
```

Unit tests (Python 3 stdlib only; no /dev/uinput or Wayland session needed):

```sh
python3 -m unittest discover -s tests -v
```

The GitHub Actions workflow builds the Windows exe and runs these tests on Windows and Ubuntu. Before a release, also smoke-test on real machines: injected input stays local on the server, target switching does not leave keys/buttons held, heartbeat recovery works, and clipboard text/PNG round-trips without echo in both directions.

## Protocol compatibility

Read [docs/PROTOCOL.md](docs/PROTOCOL.md) before changing frames or capabilities. Never send a new frame to a peer that did not advertise support for it. Keep the Windows and Python receivers in sync and bump `AppVersion` / `WireVersion` when the wire contract changes.

## Hygiene

- Do not commit personal IPs, usernames, hostnames, logs, clipboard contents, or real auth material. Use placeholders such as `100.64.0.1` and `<SERVER_IP>` in examples.
- Keep clipboard sync default-off on first run and do not add clipboard/key content logging.
- Preserve existing security boundaries or update `SECURITY.md` when behavior changes.
- Keep comments about mechanics, not personal deployment history.
