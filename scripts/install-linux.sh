#!/usr/bin/env bash
# Personal Linux receiver installer. Usage:
#   install-linux.sh <server-host> [port] [laptop|e5]
#   install-linux.sh --uninstall
set -euo pipefail

SERVICE=hotkvm-client.service
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
UNIT="$UNIT_DIR/$SERVICE"
DATA_DIR="$HOME/.local/share/hotkvm"
DEST="$DATA_DIR/hotkvm_client.py"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
SOURCE="${HOTKVM_RECEIVER_SOURCE:-$SCRIPT_DIR/../client-linux.py}"

if [[ "${1:-}" == "--uninstall" ]]; then
    systemctl --user disable --now "$SERVICE" >/dev/null 2>&1 || true
    rm -f "$UNIT" "$DEST"
    systemctl --user daemon-reload >/dev/null 2>&1 || true
    echo "Removed $SERVICE and $DEST. Backups under $DATA_DIR/backups were left in place."
    exit 0
fi

if [[ $# -lt 1 || $# -gt 3 ]]; then
    echo "Usage: $0 <server-host> [port] [laptop|e5]" >&2
    exit 2
fi
HOST="$1"
PORT="${2:-24810}"
NAME="${3:-e5}"
if [[ ! "$HOST" =~ ^[A-Za-z0-9._:-]+$ ]]; then echo "Invalid server host" >&2; exit 2; fi
if [[ ! "$PORT" =~ ^[0-9]+$ ]] || (( PORT < 1 || PORT > 65535 )); then echo "Invalid port" >&2; exit 2; fi
if [[ "$NAME" != "e5" && "$NAME" != "laptop" ]]; then echo "Name must be laptop or e5" >&2; exit 2; fi
if [[ ! -f "$SOURCE" ]]; then echo "Receiver not found: $SOURCE" >&2; exit 1; fi
if [[ ! -w /dev/uinput ]]; then echo "Warning: $USER cannot write /dev/uinput; add the user to the input group (then re-login)." >&2; fi

mkdir -p "$DATA_DIR" "$UNIT_DIR"
install -m 0644 "$SOURCE" "$DEST"
PYTHON_BIN="${HOTKVM_PYTHON:-/usr/bin/python3}"
if [[ ! -x "$PYTHON_BIN" ]]; then PYTHON_BIN="$(command -v python3)"; fi

cat > "$UNIT" <<EOF
[Unit]
Description=HotKvm Linux receiver (uinput)
After=graphical-session.target network-online.target

[Service]
Type=simple
Environment=PYTHONUNBUFFERED=1
ExecStart=$PYTHON_BIN %h/.local/share/hotkvm/hotkvm_client.py $NAME $HOST $PORT
Restart=always
RestartSec=1

[Install]
WantedBy=default.target
EOF

systemctl --user daemon-reload
systemctl --user enable "$SERVICE"
systemctl --user restart "$SERVICE"
echo "Installed $DEST"
echo "Enabled and started $SERVICE: $NAME -> $HOST:$PORT"
echo "Logs: journalctl --user -u hotkvm-client -f"
echo "Clipboard needs Wayland plus wl-copy/wl-paste; input injection needs /dev/uinput write access."
