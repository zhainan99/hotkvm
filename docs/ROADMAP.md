# Roadmap

HotKvm is a personal, open-source reference tool: one Windows source machine, up to two remote targets, hotkey switching, and optional clipboard sync. The main line optimizes for **simple, zero-config use inside a trusted WireGuard / Tailscale network**.

## Product principles

- No accounts, cloud service, PKI, certificate management, SSO, audit console, or mandatory key distribution in the default personal build.
- The network underlay is the security boundary. Document clearly: do not expose port 24810 directly to the public Internet; use WireGuard/Tailscale/ACL or an isolated LAN.
- Keep clipboard sync opt-in on first run and make daily use low-friction. Icons/menus/labels should say what they do.
- Ship a documented reference implementation; users can fork and harden it to their own threat model.

## Near-term, personal-useful improvements

1. **Remember preferences**: DONE — clipboard-sync choice persists in `%LOCALAPPDATA%\HotKvm\settings.ini`; first-run default remains off. Target selection remains intentionally non-persistent.
2. **Faster first run**: DONE — one-page `docs/QUICKSTART.md` plus install/uninstall scripts for Windows scheduled tasks and the Linux systemd user service; manual commands remain documented.
3. **Maintenance confidence**: DONE for the personal baseline — `tests/test_receiver.py` covers Linux receiver release state, clipboard echo/enable gates, PNG chunk reassembly, MIME/privacy boundaries and wl-copy calls; `.github/workflows/ci.yml` builds the Windows exe and runs the tests on Windows + Linux. Further C# protocol/malformed-frame tests can grow from here when needed.
4. **Only if real use shows a need**: large-image soak test on slow links, then progress/cancel or tuning. No premature enterprise features.

## Optional hardening branch

`hardening/v0.5-auth` (tag `v0.5-auth-experimental`) adds mandatory mutual HMAC-SHA256 challenge-response with a 32-byte shared key. It is intentionally not merged into main: manual key distribution was judged too heavy for the default personal use case. People who need defense against other devices in the same private network can build on or cherry-pick that branch.

Out of scope for the main line: TLS/certificate management, accounts/SSO, key-rotation UI, enterprise audit, rich clipboard history, cloud sync.
