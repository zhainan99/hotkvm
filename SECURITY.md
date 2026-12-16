# Security

## Current status

HotKvm is **pre-release, trusted-network software**.

- The TCP protocol has **no application-layer authentication, pairing, or encryption**.
- This is a deliberate personal-tool tradeoff: the main line stays zero-config inside a trusted, encrypted WireGuard/Tailscale network. The optional `hardening/v0.5-auth` branch experiments with a mandatory 32-byte shared-key HMAC handshake; it is not the default and is not required by main.
- The server binds all IPv4 interfaces by default (`0.0.0.0:24810`). On Windows the reference setup restricts port 24810 to a Tailnet range in the firewall; a public deployment must do the same or bind a private interface explicitly.
- Anyone who can reach the port and speaks the protocol can inject keyboard/mouse input and, when sync is enabled on the active target, exchange clipboard data.
- Use it only on a trusted WireGuard/Tailscale network or an isolated LAN. Do not port-forward it to the Internet.

## Clipboard privacy

- Clipboard sync is off after every server start; the toggle is in memory only.
- Text is limited to 256 KiB UTF-8; images are limited to 8 MiB PNG and sent in 32 KiB chunks.
- Windows exclusion formats are treated conservatively; Linux filtering by MIME name is best effort. Apps that do not mark sensitive content are not detected.
- Clipboard bodies, key codes, and credentials are never written to logs. Logs contain event/type/byte-count metadata and error messages.
- No clipboard history is stored. Plaintext clipboard data exists in process memory and crosses the TCP link, so rely on the encrypted underlay network.

## Reporting

Once the repository is hosted, report vulnerabilities through the host's private security advisory channel rather than a public issue. Include the affected version/protocol, platform, reproduction, and impact. Do not attach real clipboard contents, tokens, private keys, or personal endpoint addresses.

Only the latest release line receives fixes. The current line is v0.4 (wire protocol v4).
