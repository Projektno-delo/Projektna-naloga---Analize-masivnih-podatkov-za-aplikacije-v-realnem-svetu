#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
RUN_DIR="${HRIBOVC_RUN_DIR:-/tmp/hribovc-mac}"
LOG_DIR="$RUN_DIR/logs"
PID_DIR="$RUN_DIR/pids"
mkdir -p "$LOG_DIR" "$PID_DIR"

export PATH="/opt/homebrew/bin:/opt/homebrew/sbin:/usr/local/bin:/usr/local/sbin:$PATH"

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

find_bin() {
  local candidate
  for candidate in "$@"; do
    if [[ -x "$candidate" ]]; then
      echo "$candidate"
      return 0
    fi
    if command -v "$candidate" >/dev/null 2>&1; then
      command -v "$candidate"
      return 0
    fi
  done
  return 1
}

port_is_listening() {
  local port="$1"
  lsof -nP -iTCP:"$port" -sTCP:LISTEN >/dev/null 2>&1
}

wait_for_port() {
  local name="$1"
  local port="$2"
  local timeout="${3:-30}"
  local elapsed=0
  while ! port_is_listening "$port"; do
    sleep 1
    elapsed=$((elapsed + 1))
    if (( elapsed >= timeout )); then
      echo "[ERROR] $name did not start listening on port $port within ${timeout}s."
      echo "        Check log: $LOG_DIR/${name}.log"
      return 1
    fi
  done
}

wait_for_http() {
  local name="$1"
  local url="$2"
  local timeout="${3:-30}"
  local elapsed=0
  while ! curl -fsS "$url" >/dev/null 2>&1; do
    sleep 1
    elapsed=$((elapsed + 1))
    if (( elapsed >= timeout )); then
      echo "[ERROR] $name did not respond at $url within ${timeout}s."
      echo "        Check log: $LOG_DIR/${name}.log"
      return 1
    fi
  done
}

launch_detached() {
  local pid_file="$1"
  local log_file="$2"
  local workdir="$3"
  shift 3

  "$ORV_PYTHON" - "$pid_file" "$log_file" "$workdir" "$@" <<'PY'
import subprocess
import sys

pid_file, log_file, workdir = sys.argv[1], sys.argv[2], sys.argv[3]
cmd = sys.argv[4:]

with open(log_file, "wb") as log:
    proc = subprocess.Popen(
        cmd,
        cwd=workdir,
        stdin=subprocess.DEVNULL,
        stdout=log,
        stderr=subprocess.STDOUT,
        start_new_session=True,
        close_fds=True,
    )

with open(pid_file, "w") as f:
    f.write(f"{proc.pid}\n")
PY
}

MONGOD_BIN="$(find_bin \
  mongod \
  /opt/homebrew/opt/mongodb-community@7.0/bin/mongod \
  /opt/homebrew/opt/mongodb-community/bin/mongod \
  /usr/local/opt/mongodb-community@7.0/bin/mongod \
  /usr/local/opt/mongodb-community/bin/mongod)" || {
  echo "[ERROR] mongod not found. Install it with: brew install mongodb/brew/mongodb-community@7.0"
  exit 1
}

MOSQUITTO_BIN="$(find_bin \
  mosquitto \
  /opt/homebrew/opt/mosquitto/sbin/mosquitto \
  /opt/homebrew/sbin/mosquitto \
  /usr/local/opt/mosquitto/sbin/mosquitto \
  /usr/local/sbin/mosquitto)" || {
  echo "[ERROR] mosquitto not found. Install it with: brew install mosquitto"
  exit 1
}

ORV_PYTHON="$(find_bin \
  "$PROJECT_ROOT/osnove-racunalniskega-vida/.venv/bin/python" \
  "$PROJECT_ROOT/osnove-racunalniskega-vida/.venv311/bin/python")" || {
  echo "[ERROR] ORV Python virtual environment not found in osnove-racunalniskega-vida/.venv"
  exit 1
}

NODE_BIN="$(find_bin node)" || {
  echo "[ERROR] node not found."
  exit 1
}

LAN_IP="$(get_lan_ip)"
MONGO_DB_PATH="${HRIBOVC_MONGO_DB_PATH:-/opt/homebrew/var/mongodb}"
if ! mkdir -p "$MONGO_DB_PATH" 2>/dev/null || [[ ! -w "$MONGO_DB_PATH" ]]; then
  MONGO_DB_PATH="$HOME/.hribovc-mongodb"
  mkdir -p "$MONGO_DB_PATH"
fi

FRONTEND_DIR="$PROJECT_ROOT/razvoj-aplikacij-za-internet/Frontend/Hribovc/frontend/hribovc-website"
BACKEND_DIR="$PROJECT_ROOT/razvoj-aplikacij-za-internet/backend"
ORV_DIR="$PROJECT_ROOT/osnove-racunalniskega-vida"

echo "Starting Hribovc stack on macOS (LAN IP: $LAN_IP)..."
echo ""

# 1. MongoDB (27017)
if port_is_listening 27017; then
  echo "[OK] MongoDB already listening on port 27017"
else
  echo "[..] Starting MongoDB (dbPath: $MONGO_DB_PATH)..."
  launch_detached \
    "$PID_DIR/mongodb.pid" \
    "$LOG_DIR/mongodb.log" \
    "$PROJECT_ROOT" \
    "$MONGOD_BIN" --dbpath "$MONGO_DB_PATH" --bind_ip 127.0.0.1 --port 27017
  wait_for_port "mongodb" 27017 30
  echo "[OK] MongoDB started on mongodb://127.0.0.1:27017"
fi

# 2. Mosquitto MQTT Broker (1883 TCP, 9001 WebSocket)
if port_is_listening 1883 && port_is_listening 9001; then
  echo "[OK] Mosquitto already listening on ports 1883 and 9001"
else
  echo "[..] Starting Mosquitto MQTT broker..."
  launch_detached \
    "$PID_DIR/mosquitto.pid" \
    "$LOG_DIR/mosquitto.log" \
    "$PROJECT_ROOT" \
    "$MOSQUITTO_BIN" -c "$PROJECT_ROOT/namenska-programska-oprema/mosquitto/mosquitto.conf" -v
  wait_for_port "mosquitto" 1883 15
  wait_for_port "mosquitto" 9001 15
  echo "[OK] Mosquitto started on mqtt://${LAN_IP}:1883 and ws://${LAN_IP}:9001"
fi

# 3. ORV API (8000)
if port_is_listening 8000; then
  echo "[OK] ORV API already listening on port 8000"
else
  echo "[..] Starting ORV API..."
  launch_detached \
    "$PID_DIR/orv-api.pid" \
    "$LOG_DIR/orv-api.log" \
    "$ORV_DIR" \
    "$ORV_PYTHON" -m uvicorn api_server:app --host 0.0.0.0 --port 8000
  wait_for_http "orv-api" "http://127.0.0.1:8000/health" 30
  echo "[OK] ORV API started on http://localhost:8000/health"
fi

# 4. Backend (3000) - runs natively on host so PC camera face login works
if port_is_listening 3000; then
  echo "[OK] Backend already listening on port 3000"
else
  echo "[..] Starting Backend..."
  (
    export MONGODB_URI="mongodb://127.0.0.1:27017"
    export MONGODB_DB="hribovc"
    export MQTT_BROKER_URL="mqtt://${LAN_IP}:1883"
    export ORV_API_URL="http://127.0.0.1:8000"
    export ORV_PC_FACE_LOGIN_ENABLED="true"
    export PYTHON_BIN="$ORV_PYTHON"
    launch_detached \
      "$PID_DIR/backend.pid" \
      "$LOG_DIR/backend.log" \
      "$BACKEND_DIR" \
      "$NODE_BIN" server.js
  )
  wait_for_http "backend" "http://127.0.0.1:3000/stats" 30
  echo "[OK] Backend started on http://localhost:3000"
fi

# 5. Frontend (5173)
# Uses a temporary wrapper config that disables parent tsconfig lookup so the
# root Expo tsconfig.json does not interfere with Vite 8's oxc/rolldown scanner.
if port_is_listening 5173; then
  echo "[OK] Frontend already listening on port 5173"
else
  echo "[..] Starting Frontend (Vite)..."
  VITE_WRAPPER_CONFIG="$RUN_DIR/vite.config.mjs"
  cat >"$VITE_WRAPPER_CONFIG" <<EOF
import baseConfig from '${FRONTEND_DIR}/vite.config.js'

export default {
  ...baseConfig,
  oxc: {
    ...(baseConfig.oxc || {}),
    tsconfig: false,
  },
  optimizeDeps: {
    ...(baseConfig.optimizeDeps || {}),
    rolldownOptions: {
      ...(baseConfig.optimizeDeps?.rolldownOptions || {}),
      tsconfig: false,
    },
  },
}
EOF
  launch_detached \
    "$PID_DIR/frontend.pid" \
    "$LOG_DIR/frontend.log" \
    "$FRONTEND_DIR" \
    "$NODE_BIN" ./node_modules/vite/bin/vite.js --config "$VITE_WRAPPER_CONFIG" --host --port 5173
  wait_for_http "frontend" "http://127.0.0.1:5173/src/main.jsx" 30
  echo "[OK] Frontend started on http://localhost:5173"
fi

echo ""
echo "=========================================="
echo "Hribovc is running on macOS!"
echo "=========================================="
echo "Frontend:       http://localhost:5173"
echo "Frontend (LAN): http://${LAN_IP}:5173"
echo "Backend:        http://localhost:3000"
echo "Backend (LAN):  http://${LAN_IP}:3000"
echo "ORV API:        http://localhost:8000/health"
echo "MQTT TCP:       mqtt://localhost:1883 (LAN: mqtt://${LAN_IP}:1883)"
echo "MQTT WS:        ws://localhost:9001 (LAN: ws://${LAN_IP}:9001)"
echo "MongoDB:        mongodb://127.0.0.1:27017 (db: hribovc)"
echo "Logs:           $LOG_DIR"
echo ""
echo "To start the Expo mobile app (interactive QR code):"
echo "  ./start-mobile-mac.sh"
echo ""
echo "To stop all services started by this script:"
echo "  ./stop-mac.sh"
