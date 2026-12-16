# Security

## Current status

HotKvm is **pre-release, trusted-network software**.

- Since **v0.5**, both ends must share a 32-byte random key and complete mutual HMAC-SHA256 challenge-response authentication before any input or clipboard frame is accepted. Nonces are fresh per connection, proofs are compared in constant time, the key is never transmitted or logged. There is no default key and no authentication-disable switch.
- The TCP payload itself is **not encrypted**. Use it only inside WireGuard/Tailscale or another encrypted, access-controlled tunnel. Do not port-forward it to the Internet.
- The Windows key file defaults to `%LOCALAPPDATA%\HotKvm\secret.key`; Linux `~/.config/hotkvm/secret.key`; `HOTKVM_KEY_FILE` overrides. Generate locally with a CSPRNG, keep permissions private (Linux `0600`), never commit it. A shared key gives every holder client/server proof ability; rotate by replacing the file on all ends and restarting the processes.
- The server binds all IPv4 interfaces by default (`0.0.0.0:24810`). Prefer explicit private bind and/or firewall/Tailnet ACLs in addition to the shared key.
- v0.5 / wire v5 is not backward compatible with unauthenticated v0.2–v0.4 peers. There is no pairing UI or transport TLS yet; those remain release-gate work.

## Clipboard privacy

- Clipboard sync is off after every server start; the toggle is in memory only.
- Text is limited to 256 KiB UTF-8; images are limited to 8 MiB PNG and sent in 32 KiB chunks.
- Windows exclusion formats are treated conservatively; Linux filtering by MIME name is best effort. Apps that do not mark sensitive content are not detected.
- Clipboard bodies, key codes, and credentials are never written to logs. Logs contain event/type/byte-count metadata and error messages.
- No clipboard history is stored. Plaintext clipboard data exists in process memory and crosses the TCP link, so rely on the encrypted underlay network.

## Reporting

Once the repository is hosted, report vulnerabilities through the host's private security advisory channel rather than a public issue. Include the affected version/protocol, platform, reproduction, and impact. Do not attach real clipboard contents, tokens, private keys, or personal endpoint addresses.

Only the latest release line receives fixes. The current line is v0.5 (wire protocol v5). The v0.5 authentication change has not yet had an independent security audit.
