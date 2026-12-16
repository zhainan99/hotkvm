# HotKvm wire protocol

Current application version: **v0.5**. Current wire version: **5**. Transport: TCP, default port **24810**. All integers are little-endian signed 32-bit unless stated otherwise. A connection carries one server-side role; each client hello names its slot.

## Frames

Every frame starts with one type byte.

| Type | Direction | Payload | Meaning |
|---:|---|---|---|
| 1 | client → server | .NET `BinaryWriter` string | `Hello`: 7-bit length-prefixed UTF-8 client name. Accepted names are `laptop` and `e5`. |
| 2 | server → client | `i32 dx, i32 dy` | Relative mouse movement. |
| 3 | server → client | `u8 button, u8 down` | Button 0 left, 1 right, 2 middle, 3 X1, 4 X2. |
| 4 | server → client | `i32 delta, u8 horizontal` | Wheel. |
| 5 | server → client | `i32 scan, i32 vk, u8 down, u8 extended` | Keyboard event. |
| 6 | server → client | none | `Activate`: target became active; receiver releases held input and resets pointer (Windows). |
| 7 | server → client | none | `Ping`, sent every 2 s by the server. |
| 8 | client → server | `u8 wireVersion, u8 capabilities` | `ClientInfo`, sent once after `Hello`. Marks the client heartbeat-capable. |
| 9 | client → server | none | `Pong`, reply to `Ping`. |
| 10 | server → client | `i32 len, len bytes` | UTF-8 clipboard text downstream; `len` 1..262144. |
| 11 | server → client | `u8 enabled` | `ClipboardMode`: allows/disallows reverse clipboard monitoring on this target. |
| 12 | client → server | `i32 len, len bytes` | UTF-8 clipboard text upstream; `len` 1..262144. |
| 13 | server → client | `i32 total, i32 offset, i32 len, len bytes` | Downstream PNG chunk; `1 <= len <= 32768`, `total <= 8388608`. |
| 14 | client → server | same as 13 | Upstream PNG chunk. |
| 15 | server → client | 32 random bytes | `AuthChallenge`: one fresh nonce per connection, sent immediately after `Hello`. |
| 16 | client → server | 32-byte client nonce + 32-byte proof | `AuthResponse`: nonce followed by `HMAC-SHA256(key, "HotKvm-Auth-v1|client|name|Ns|Nc")`. |
| 17 | server → client | 32-byte proof | `AuthOk`: `HMAC-SHA256(key, "HotKvm-Auth-v1|server|name|Ns|Nc")`. |

`name` in the HMAC is the exact lower-case client slot bytes sent in `Hello`; `Ns` is the server challenge and `Nc` the client response nonce. Concatenation is raw bytes. The shared key is exactly 32 bytes and never goes on the wire. Both sides compare proofs in constant time. The server registers the wire and the client sends `ClientInfo` only after mutual verification.

## Capability bits (`ClientInfo`)

| Bit | Name | Meaning |
|---:|---|---|
| `0x01` | text receive | Can apply downstream clipboard text. |
| `0x02` | text upstream | Can monitor local clipboard and send text upstream. |
| `0x04` | image receive | Can apply downstream PNG images. |
| `0x08` | image upstream | Can monitor local clipboard and send PNG images upstream. |

v0.4 Windows clients and a Wayland Linux client with `wl-copy` + `wl-paste` advertise `0x0F`. v0.3 advertised `0x03` and must never receive image chunks.

## Compatibility and state rules

- v0.5 / wire v5 is an intentional authentication break: v0.2–v0.4 peers cannot complete the challenge and are closed; a new client also rejects an old server that does not send `AuthChallenge`. Upgrade or roll back all three ends together.
- After authentication, new optional frame types are still sent only when the matching capability was advertised in `ClientInfo`.
- Heartbeat: authenticated clients answer `Ping` with `Pong`. A client that identified itself via `ClientInfo` and is silent for more than 8 s is closed; if it was active, the server returns to desktop. A connection that never authenticates is closed after at most the 5 s auth read timeout and never receives input or clipboard data.
- Clipboard is gated by the server-side in-memory sync toggle (default off). Reverse mode (`ClipboardMode(1)`) goes only to the active target that has an upstream bit. Switch-away/off sends `ClipboardMode(0)`. Late upstream frames from inactive/disabled sources are dropped.
- Text upstream/downstream is limited to 256 KiB. Images: PNG bytes only, max 8 MiB, chunks max 32 KiB. Receivers expect contiguous offsets from 0; offset 0 starts a new transfer, gaps/invalid bounds discard the partial image.
- Echo suppression is receiver-side: text by content hash for 2 s on both directions; Windows images by clipboard sequence number; Linux images by PNG hash for 2 s plus a local content-fingerprint baseline in the watcher.
