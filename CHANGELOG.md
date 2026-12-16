# Changelog

## Unreleased — open-source preparation

- Remember the clipboard-sync toggle in `%LOCALAPPDATA%\HotKvm\settings.ini` (`HOTKVM_SETTINGS_FILE` override); first run still defaults to off, target selection is not persisted.
- Product direction: personal-first, zero-config on a trusted private network. Keep accounts, certificate/key management, enterprise audit, and mandatory pairing out of the main line; security-conscious users can build on the optional `hardening/v0.5-auth` branch.
- Add MIT license, `.gitignore`, `SECURITY.md`, `CONTRIBUTING.md`, and `docs/PROTOCOL.md`.
- Add `docs/QUICKSTART.md` and personal install/uninstall scripts for Windows scheduled tasks and Linux systemd user service.
- Add `tests/test_receiver.py` (release state, clipboard echo gates, PNG chunking, MIME boundaries) and GitHub Actions CI for Windows build + Linux/Windows tests.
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
