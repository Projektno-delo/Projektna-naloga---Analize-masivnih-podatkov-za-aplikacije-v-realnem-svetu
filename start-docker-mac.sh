#!/usr/bin/env bash
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$PROJECT_ROOT"

export PATH="/Applications/Docker.app/Contents/Resources/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"

HOST_BACKEND=false
AUTO_PULL=true
for arg in "$@"; do
  case "$arg" in
    --host-backend)
      HOST_BACKEND=true
      ;;
    --no-pull)
      AUTO_PULL=false
      ;;
    -h|--help)
      cat <<'USAGE'
Usage: ./start-docker-mac.sh [--host-backend] [--no-pull]

  (default)        Safely pulls latest Git changes (if working tree is clean),
                   opens Docker Desktop if needed, rebuilds any changed images,
                   and starts all Hribovc Docker containers (including the MPI
                   cluster: master, worker1..3).

  --host-backend   Mirrors Windows start-system.ps1: runs mongodb, mosquitto,
                   orv-api, master/workers, and frontend in Docker without the
                   backend container, so you can run ./start-backend-mac.sh on
                   macOS for webcam login.

  --no-pull        Skip automatic `git pull --ff-only` before building.
USAGE
      exit 0
      ;;
    *)
      echo "Unknown option: $arg (use --help for usage)"
      exit 1
      ;;
  esac
done

if [[ "$AUTO_PULL" == "true" ]] && command -v git >/dev/null 2>&1 && git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  if [[ -z "$(git status --porcelain)" ]]; then
    echo "Checking Git for fresh updates (git pull --ff-only)..."
    if ! git pull --ff-only; then
      echo "[WARN] Could not fast-forward from Git (offline or diverged branch); continuing with local code."
    fi
    echo ""
  else
    echo "Skipping git pull (uncommitted local changes present)."
    echo ""
  fi
fi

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

if ! command -v docker >/dev/null 2>&1; then
  echo "[ERROR] Docker CLI not found. Install Docker Desktop first:"
  echo "  brew install --cask docker-desktop"
  exit 1
fi

# Ensure Docker Desktop engine is running
if ! docker info >/dev/null 2>&1; then
  if [[ -d "/Applications/Docker.app" ]]; then
    echo "Docker Desktop is not running. Opening Docker Desktop..."
    open -a Docker
    echo "Waiting for Docker engine to become ready (accept the prompt if this is first launch)..."
    elapsed=0
    until docker info >/dev/null 2>&1; do
      sleep 2
      elapsed=$((elapsed + 2))
      if (( elapsed >= 120 )); then
        echo "[ERROR] Docker engine did not become ready within 120s."
        echo "        Open Docker Desktop, finish setup, and run ./start-docker-mac.sh again."
        exit 1
      fi
    done
  else
    echo "[ERROR] Docker daemon is not running."
    exit 1
  fi
fi

# Stop native macOS services if they were started via start-mac.sh to avoid port conflicts
if [[ -d "${HRIBOVC_RUN_DIR:-/tmp/hribovc-mac}/pids" ]] && [[ -x "$PROJECT_ROOT/stop-mac.sh" ]]; then
  echo "Stopping native macOS services first to avoid port conflicts..."
  "$PROJECT_ROOT/stop-mac.sh"
  echo ""
fi

# Ensure mounted ORV/MPI directories exist before starting containers
mkdir -p \
  "$PROJECT_ROOT/osnove-racunalniskega-vida/data/augmented_mpi" \
  "$PROJECT_ROOT/osnove-racunalniskega-vida/model_mpi"

if [[ ! -d "$PROJECT_ROOT/osnove-racunalniskega-vida/data/users" ]]; then
  mkdir -p "$PROJECT_ROOT/osnove-racunalniskega-vida/data/users"
  if [[ -x "$PROJECT_ROOT/osnove-racunalniskega-vida/.venv/bin/python" ]]; then
    echo "Exporting ORV user face profiles..."
    (
      cd "$PROJECT_ROOT/osnove-racunalniskega-vida"
      .venv/bin/python face_name_preview.py export-users --overwrite
    )
  fi
fi

LAN_IP="$(get_lan_ip)"
HAS_MPI_CLUSTER=false
if docker compose config --services 2>/dev/null | grep -qx "master"; then
  HAS_MPI_CLUSTER=true
fi

if [[ "$HOST_BACKEND" == "true" ]]; then
  echo "Starting Hribovc Docker services without the backend container (for Mac webcam login)..."
  docker compose stop backend >/dev/null 2>&1 || true
  SERVICES=(mongodb mosquitto orv-api)
  if [[ "$HAS_MPI_CLUSTER" == "true" ]]; then
    SERVICES+=(master)
  fi
  docker compose up --build -d "${SERVICES[@]}"
  docker compose up --build -d --no-deps frontend
else
  echo "Building and starting all Hribovc Docker services..."
  docker compose up --build -d
fi

echo ""
echo "=========================================="
echo "Hribovc Docker stack is running!"
echo "=========================================="
echo "Frontend:       http://localhost:5173"
echo "Frontend (LAN): http://${LAN_IP}:5173"
echo "Backend:        http://localhost:3000"
echo "Backend (LAN):  http://${LAN_IP}:3000"
echo "ORV API:        http://localhost:8000/health"
if [[ "$HAS_MPI_CLUSTER" == "true" ]]; then
  echo "MPI Cluster:    http://localhost:8100/report"
fi
echo "MQTT TCP:       mqtt://localhost:1883 (LAN: mqtt://${LAN_IP}:1883)"
echo "MQTT WS:        ws://localhost:9001 (LAN: ws://${LAN_IP}:9001)"
echo "MongoDB:        mongodb://localhost:27017"
echo ""
if [[ "$HOST_BACKEND" == "true" ]]; then
  echo "Backend was NOT started in Docker so Mac webcam face login can run on host."
  echo "Start host backend in a separate terminal:"
  echo "  ./start-backend-mac.sh"
else
  echo "From now on, you can also start/stop the 'hribovc' stack directly"
  echo "from Docker Desktop -> Containers -> hribovc (Start / Stop button)."
  echo "(Note: inside Docker, ORV 2FA uses phone camera; for Mac webcam use --host-backend.)"
fi
echo ""
echo "To start the Expo mobile app:"
echo "  ./start-mobile-mac.sh"
echo ""
echo "Status:"
docker compose ps
