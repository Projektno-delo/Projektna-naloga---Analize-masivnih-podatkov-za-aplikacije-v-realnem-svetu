#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BACKEND_DIR="$PROJECT_ROOT/razvoj-aplikacij-za-internet/backend"
ORV_PYTHON="$PROJECT_ROOT/osnove-racunalniskega-vida/.venv/bin/python"

export PATH="/opt/homebrew/bin:/usr/local/bin:$PATH"

get_lan_ip() {
  local iface ip
  iface="$(route -n get default 2>/dev/null | awk '/interface:/{print $2; exit}' || true)"
  if [[ -n "$iface" ]]; then
    ip="$(ipconfig getifaddr "$iface" 2>/dev/null || true)"
    if [[ -n "$ip" ]]; then
      echo "$ip"
      return
    fi
  fi

  for iface in en0 en1; do
    ip="$(ipconfig getifaddr "$iface" 2>/dev/null || true)"
    if [[ -n "$ip" ]]; then
      echo "$ip"
      return
    fi
  done

  ip="$(ifconfig 2>/dev/null | awk '/inet / && $2 !~ /^127\./ && $2 !~ /^169\.254\./ {print $2; exit}' || true)"
  echo "${ip:-127.0.0.1}"
}

if [[ ! -x "$ORV_PYTHON" ]]; then
  echo "[ERROR] ORV Python virtual environment was not found: $ORV_PYTHON"
  exit 1
fi

if lsof -nP -iTCP:3000 -sTCP:LISTEN >/dev/null 2>&1; then
  echo "[ERROR] Port 3000 is already in use:"
  lsof -nP -iTCP:3000 -sTCP:LISTEN
  echo "Stop that process (or stop Docker's backend container) before starting the host backend."
  exit 1
fi

LAN_IP="$(get_lan_ip)"

export MONGODB_URI="mongodb://127.0.0.1:27017"
export MONGODB_DB="hribovc"
export MQTT_BROKER_URL="mqtt://${LAN_IP}:1883"
export ORV_API_URL="http://127.0.0.1:8000"
export ORV_PC_FACE_LOGIN_ENABLED="true"
export PYTHON_BIN="$ORV_PYTHON"

echo "Starting manual Hribovc backend on http://localhost:3000"
echo "Backend LAN URL: http://${LAN_IP}:3000"
echo "MQTT broker for backend/mobile: $MQTT_BROKER_URL"
echo "Using ORV Python: $PYTHON_BIN"

cd "$BACKEND_DIR"
exec node server.js
