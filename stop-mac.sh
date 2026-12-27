#!/usr/bin/env bash
set -euo pipefail

RUN_DIR="${HRIBOVC_RUN_DIR:-/tmp/hribovc-mac}"
PID_DIR="$RUN_DIR/pids"

if [[ ! -d "$PID_DIR" ]]; then
  echo "No managed Hribovc macOS services found in $PID_DIR."
  exit 0
fi

stop_service() {
  local name="$1"
  local pid_file="$PID_DIR/${name}.pid"

  if [[ ! -f "$pid_file" ]]; then
    return
  fi

  local pid
  pid="$(cat "$pid_file")"

  if [[ -n "$pid" ]] && kill -0 "$pid" 2>/dev/null; then
    echo "Stopping $name (PID $pid)..."
    kill "$pid" 2>/dev/null || true

    local i
    for i in $(seq 1 10); do
      if ! kill -0 "$pid" 2>/dev/null; then
        break
      fi
      sleep 0.5
    done

    if kill -0 "$pid" 2>/dev/null; then
      echo "Force stopping $name (PID $pid)..."
      kill -9 "$pid" 2>/dev/null || true
    fi
  else
    echo "$name is not running."
  fi

  rm -f "$pid_file"
}

for service in frontend backend orv-api mosquitto mongodb; do
  stop_service "$service"
done

echo ""
echo "Port status:"
for port in 5173 3000 8000 1883 9001 27017; do
  if lsof -nP -iTCP:"$port" -sTCP:LISTEN >/dev/null 2>&1; then
    echo "  Port $port: still in use by another process"
  else
    echo "  Port $port: free"
  fi
done
