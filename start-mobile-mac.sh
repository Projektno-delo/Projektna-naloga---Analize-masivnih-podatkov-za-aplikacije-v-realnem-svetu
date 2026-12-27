#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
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

LAN_IP="$(get_lan_ip)"

export EXPO_PUBLIC_DEV_SERVER_HOST="$LAN_IP"
export EXPO_PUBLIC_API_URL="http://${LAN_IP}:3000"
export EXPO_PUBLIC_MQTT_BROKER_URL="ws://${LAN_IP}:9001"

echo "Starting Hribovc Expo mobile app..."
echo "  EXPO_PUBLIC_API_URL=$EXPO_PUBLIC_API_URL"
echo "  EXPO_PUBLIC_MQTT_BROKER_URL=$EXPO_PUBLIC_MQTT_BROKER_URL"
echo ""

cd "$PROJECT_ROOT/namenska-programska-oprema/mobilna-app"
exec npx expo start -c "$@"
