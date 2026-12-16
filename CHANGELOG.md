# Changelog

## v0.5 — 2026-12-16

- Require a 32-byte shared key and mutual HMAC-SHA256 challenge-response authentication (wire protocol v5) before registering clients or exchanging input/clipboard data.
- Fail closed when the key is missing/invalid; no default key, no auth-disable flag; old v0.2–v0.4 peers are intentionally incompatible.
- Rotate/drop to a single authenticated connection path; auth failures are logged without key material or proofs.

### Open-source preparation

- Add MIT license, `.gitignore`, `SECURITY.md`, `CONTRIBUTING.md`, and `docs/PROTOCOL.md`.
- Document the trusted-network-only security boundary and the public-release roadmap.
- Make the TCP port and server bind address configurable from the command line; client/receiver port is optional (default unchanged at 24810).
- Replace personal default endpoints in source/docs with loopback/placeholders.
- Fix the tray toggle label to say it syncs text + PNG.

## v0.4 — 2026-12-16

- Bidirectional clipboard text and static PNG, text priority, 8 MiB PNG limit.
- 32 KiB image chunks with reassembly and background sending.
- Wire protocol v4; capability bits for text/image send/receive; legacy peers remain compatible.
- Windows image echo suppression via clipboard sequence number; Linux via PNG hash plus watcher baseline.

## v0.3 — 2026-12-16

- Bidirectional plain-text clipboard, `ClipboardMode`, upstream frame, echo suppression.
- Linux `wl-paste --watch` receiver; Windows clipboard watcher.

## v0.2 — 2026-12-16

- Heartbeat/Pong, client capability/version info, tray status and recent activity.
- One-way desktop-to-target text clipboard (default off).
- Filter software-injected input on the server; release held keys/buttons on switch and disconnect.

## v0.1 — 2026-12-16

- Initial three-machine hotkey KVM: Windows server, Windows receiver, Linux uinput receiver.
