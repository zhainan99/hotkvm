# Roadmap

HotKvm v0.4 is usable on a trusted WireGuard/Tailnet, but it is not yet a safe general public release.

## Release gates

1. **Authentication and transport security**: v0.5 now requires mutual HMAC-SHA256 challenge-response with a pre-shared 32-byte key, rejects unauthenticated peers, and has no disable switch. Remaining: easier pairing/key rotation UX, device-specific keys instead of one shared secret, independent security review, optional TLS for untrusted networks. Until transport encryption exists, document trusted-WireGuard/Tailscale-only use.
2. **General configuration**: remove the fixed `laptop`/`e5` slots in a future protocol/server refactor, make hotkeys and target labels configurable, persist settings explicitly (clipboard remains default-off), provide a settings window and first-run pairing flow.
3. **Least-privilege packaging**: Windows installer that does not default to `RunLevel Highest`; generic Linux service/udev installer; release checksums/signing once distribution exists.
4. **Engineering quality**: move ad-hoc verification into `tests/` and CI, add protocol v1–v4 compatibility fixtures and malformed-frame tests, split large Server/Client files into focused modules, test near-limit PNG transfer on slow/disconnecting links.
5. **Repository hygiene**: keep personal endpoints/logs/backups out of git, publish English documentation and release notes, enable private security reporting on the chosen host.

## Later, only after the gates

- Explicit file transfer (manual selection, chunking, progress/cancel, temp file + atomic rename, checksum).
- Rich clipboard formats and clipboard history (privacy-heavy; not planned by default).
- macOS server or broader Wayland server support; current supported shape is Windows server + Windows/Linux receivers.
