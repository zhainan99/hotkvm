# Roadmap

HotKvm is a personal, open-source reference tool: one Windows source machine, up to two remote targets, hotkey switching, and optional clipboard sync. The main line optimizes for **simple, zero-config use inside a trusted WireGuard / Tailscale network**.

## Product principles

- No accounts, cloud service, PKI, certificate management, SSO, audit console, or mandatory key distribution in the default personal build.
- The network underlay is the security boundary. Document clearly: do not expose port 24810 directly to the public Internet; use WireGuard/Tailscale/ACL or an isolated LAN.
- Keep clipboard sync opt-in on first run and make daily use low-friction. Icons/menus/labels should say what they do.
- Ship a documented reference implementation; users can fork and harden it to their own threat model.

## Near-term, personal-useful improvements

1. **Remember preferences**: persist the clipboard-sync choice (and optionally last target) so the user does not re-enable it after every restart; keep first-run default off.
2. **Faster first run**: a one-page quickstart plus small install/uninstall scripts for the Windows scheduled tasks and Linux systemd user service; keep manual commands documented.
3. **Maintenance confidence**: move the ad-hoc checks into a small `tests/` suite + CI (protocol frames, clipboard chunk/reassembly, clipboard echo gates, malformed lengths).
4. **Only if real use shows a need**: large-image soak test on slow links, then progress/cancel or tuning. No premature enterprise features.

## Optional hardening branch

`hardening/v0.5-auth` (tag `v0.5-auth-experimental`) adds mandatory mutual HMAC-SHA256 challenge-response with a 32-byte shared key. It is intentionally not merged into main: manual key distribution was judged too heavy for the default personal use case. People who need defense against other devices in the same private network can build on or cherry-pick that branch.

Out of scope for the main line: TLS/certificate management, accounts/SSO, key-rotation UI, enterprise audit, rich clipboard history, cloud sync.
