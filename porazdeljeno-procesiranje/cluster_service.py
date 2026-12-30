"""Majhen HTTP servis na masterju, prek katerega aplikacija zaganja programe na gruci.

  POST /jobs       {"type": "enroll", "profile": "u...", "images": [base64 JPEG, ...]}
                   {"type": "train"}
                   {"type": "trails"}    porazdeljeni zajem poti s hribi.net (trails_mpi)
                   {"type": "sensors"}   paketna analiza mobileSensorReadings (sensors_mpi)
  GET  /jobs/<id>  stanje in izpis opravila
  GET  /report     zadnje porocilo iskanja hiperparametrov

Opravila tecejo eno za drugim. Servis nima avtentikacije: dosegljiv naj bo samo backendu.

Ce je nastavljen REMOTE_PC, servis do drugega racunalnika drzi SSH tunel in programe
zaganja na obeh. Docker Desktop vsebnikov ne izpostavi v omrezje, MPI pa potrebuje
neposredno povezavo, zato komunikacija tece po tunelu.
"""
import base64
import json
import os
import queue
import re
import signal
import socket
import subprocess
import tempfile
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import cv2
import numpy as np

PORT = int(os.getenv("CLUSTER_PORT", "8100"))
HOSTS = os.getenv("CLUSTER_HOSTS", "master:1,worker1:1,worker2:1,worker3:1")
USERS_DIR = Path(os.getenv("USERS_DIR", "/data/users"))
MODEL_DIR = Path(os.getenv("MODEL_DIR", "/data/model_mpi"))
APP_DIR = Path(__file__).resolve().parent

REMOTE_PC = os.getenv("REMOTE_PC", "").strip()
REMOTE_PORT = os.getenv("REMOTE_PORT", "2222")
SLOTS = int(os.getenv("SLOTS") or 4)
# Ta racunalnik mora biti v seznamu za mpirun naveden z imenom, ne z naslovom tunela:
# Open MPI 5 iz Debiana naslova 10.8.0.1 ne prepozna kot svojega in opravilo se ne zazene.
LOCAL_HOST = socket.gethostname()
LOCAL_IP, PEER_IP = "10.8.0.1", "10.8.0.2"
# Vecji paketi v tunelu so precej hitrejsi (privzetih 1500 da le nekaj deset MB/s),
# pri vec kot priblizno 32000 pa SSH pakete zavrze.
TUNNEL_MTU = 9000
# MPI naj uporablja samo tunel: prva nastavitev za podatke, druga za zagon procesov.
# Vmesnik mora biti naveden z imenom: pri omejitvi na podomrezje ga Open MPI ne najde,
# ce ima drug vmesnik vec naslovov, in takrat uporabi vse.
TUNNEL_ENV = {
    "OMPI_MCA_btl_tcp_if_include": "tun0",
    "PRTE_MCA_prte_if_include": "tun0",
}

MAX_BODY = 40 * 1024 * 1024
MAX_IMAGES = 30
MAX_SIDE = 1024
PROFILE_NAME = re.compile(r"^[a-z0-9_-]{1,64}$")

jobs = {}
pending = queue.Queue()


RANK_LINE = re.compile(r"^  rank \d+ \((.+?)\): (.+), ([\d.]+) s$", re.MULTILINE)


def tunnel_bytes():
    """(poslano, prejeto) v bajtih po tunelu od njegove vzpostavitve; None, ce tunela ni."""
    statistics = Path("/sys/class/net/tun0/statistics")
    try:
        return tuple(int((statistics / name).read_text()) for name in ("tx_bytes", "rx_bytes"))
    except OSError:
        return None


def per_computer(output):
    """Iz vrstic 'rank ...' v izpisu programa sestavi sestevek po racunalnikih."""
    computers = {}
    for host, work, seconds in RANK_LINE.findall(output):
        entry = computers.setdefault(host, {"processes": 0, "slowest": 0.0, "images": 0, "generated": 0, "tasks": 0,
                                            "mountains": 0, "trails": 0, "batches": 0, "readings": 0})
        entry["processes"] += 1
        entry["slowest"] = max(entry["slowest"], float(seconds))
        if match := re.match(r"(\d+) slik -> (\d+) ustvarjenih", work):
            entry["images"] += int(match[1])
            entry["generated"] += int(match[2])
        elif match := re.match(r"(\d+) nalog", work):
            entry["tasks"] += int(match[1])
        elif match := re.match(r"(\d+) gora -> (\d+) poti", work):
            entry["mountains"] += int(match[1])
            entry["trails"] += int(match[2])
        elif match := re.match(r"(\d+) paketov -> (\d+) meritev", work):
            entry["batches"] += int(match[1])
            entry["readings"] += int(match[2])
    return computers


def summary(output, before, after):
    lines = []
    for host, c in per_computer(output).items():
        if c["tasks"]:
            work = f"naloge: {c['tasks']}"
        elif c["mountains"]:
            work = f"gore: {c['mountains']} -> {c['trails']} poti"
        elif c["batches"]:
            work = f"paketi: {c['batches']} -> {c['readings']} meritev"
        else:
            work = f"slike: {c['images']} -> {c['generated']} ustvarjenih"
        lines.append(f"[POVZETEK] {host}: procesov: {c['processes']} | {work} | najpocasnejsi proces: {c['slowest']:.1f} s")
    if before and after:
        sent, received = ((end - start) / 1e6 for start, end in zip(before, after))
        lines.append(f"[POVZETEK] po kablu: poslano {sent:.2f} MB, prejeto {received:.2f} MB")
    return "".join(line + "\n" for line in lines)


def kill_session(sid):
    """Ubije mpirun in vse, kar je pognal (tudi procese v lastnih skupinah)."""
    for entry in os.listdir("/proc"):
        if entry.isdigit():
            try:
                if os.getsid(int(entry)) == sid:
                    os.kill(int(entry), signal.SIGKILL)
            except (ProcessLookupError, PermissionError):
                pass


def run(job, command, env=None, alive=None):
    """Pozene program in njegov izpis sproti dodaja opravilu.

    Ce alive() vrne False, program ustavi (MPI bi ob izgubljeni povezavi sicer cakal v nedogled).
    """
    process = subprocess.Popen(
        command,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        errors="replace",
        env={**os.environ, "PYTHONUNBUFFERED": "1", "PYTHONWARNINGS": "ignore::UserWarning", **(env or {})},
        start_new_session=True,
    )
    if alive:
        def watch():
            while process.poll() is None:
                if not alive():
                    kill_session(process.pid)
                    return
                time.sleep(1)
        threading.Thread(target=watch, daemon=True).start()
    lines = []
    for line in process.stdout:
        lines.append(line.rstrip())
        job["output"] += line
    if process.wait() != 0:
        raise RuntimeError(lines[-1] if lines else f"Program se je koncal s kodo {process.returncode}.")


tunnel_drops = 0  # kolikokrat je vzpostavljeni tunel padel


def keep_tunnel():
    """Drzi odprt SSH tunel (naprava tun0) do drugega racunalnika."""
    global tunnel_drops
    command = [
        "ssh", "-p", REMOTE_PORT, "-w", "0:0",
        "-o", "ExitOnForwardFailure=yes", "-o", "ConnectTimeout=5",
        "-o", "ServerAliveInterval=3", "-o", "ServerAliveCountMax=3",
        "-o", "PermitLocalCommand=yes",
        "-o", f"LocalCommand=ip addr add {LOCAL_IP}/24 dev %T && ip link set %T mtu {TUNNEL_MTU} up",
        f"root@{REMOTE_PC}",
        f"ip addr add {PEER_IP}/24 dev tun0 && ip link set tun0 mtu {TUNNEL_MTU} up && echo ok && {{ cat; python3 /app/stop_workers.py; }}",
    ]
    last_error = None
    while True:
        process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                   stderr=subprocess.PIPE, text=True)
        established = process.stdout.readline().strip() == "ok"
        if established:
            print(f"Tunel do drugega racunalnika ({REMOTE_PC}) je vzpostavljen.", flush=True)
            last_error = None
        error = process.stderr.read().strip()  # vrne se sele, ko ssh konca
        process.wait()
        if established:
            tunnel_drops += 1
        if error != last_error:
            print(f"Tunel do {REMOTE_PC} ni vzpostavljen: {error}", flush=True)
            last_error = error
        time.sleep(3)


def remote_ready():
    if not Path("/sys/class/net/tun0").exists():
        return False
    check = ["ssh", "-o", "ConnectTimeout=3", "-o", "BatchMode=yes", f"root@{PEER_IP}", "true"]
    try:
        return subprocess.run(check, capture_output=True, timeout=8).returncode == 0
    except subprocess.TimeoutExpired:
        return False


def mpirun(program, hosts):
    return ["mpirun", "--bind-to", "none", "--host", hosts, str(APP_DIR / program)]


def run_mpi(job, program, env=None):
    env = env or {}
    if REMOTE_PC:
        if remote_ready():
            drops = tunnel_drops
            job["output"] += "[GRUCA] Racunam na dveh racunalnikih.\n"
            start, before = len(job["output"]), tunnel_bytes()
            try:
                run(job, mpirun(program, f"{LOCAL_HOST}:{SLOTS},{PEER_IP}:{SLOTS}"), {**TUNNEL_ENV, **env},
                    alive=lambda: tunnel_drops == drops)
                job["output"] += summary(job["output"][start:], before, tunnel_bytes())
                return
            except RuntimeError:
                if tunnel_drops == drops and remote_ready():
                    raise  # povezava je v redu, napaka je v programu
            job["output"] += "[GRUCA] Povezava z drugim racunalnikom se je prekinila, ponavljam samo na tem.\n"
        else:
            job["output"] += "[GRUCA] Drugi racunalnik ni dosegljiv, racunam samo na tem.\n"
    run(job, mpirun(program, HOSTS), env)


def read_report():
    path = MODEL_DIR / "grid_search_report.json"
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else None


def save_photos(images, folder):
    folder.mkdir(parents=True)
    for index, encoded in enumerate(images):
        data = np.frombuffer(base64.b64decode(encoded), dtype=np.uint8)
        image = cv2.imdecode(data, cv2.IMREAD_COLOR)
        if image is None:
            raise RuntimeError(f"Fotografija {index + 1} ni veljavna slika.")
        scale = MAX_SIDE / max(image.shape[:2])
        if scale < 1:
            image = cv2.resize(image, None, fx=scale, fy=scale, interpolation=cv2.INTER_AREA)
        cv2.imwrite(str(folder / f"{index:02d}.jpg"), image)


def enroll(job, profile, images):
    # Surove fotografije in augmentirane slike obstajajo samo med obdelavo.
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        job["step"] = "priprava"
        save_photos(images, root / "photos" / profile)

        job["step"] = "augmentacija"
        run_mpi(job, "augment_mpi",
                {"INPUT_DIR": str(root / "photos"), "OUTPUT_DIR": str(root / "augmented")})

        job["step"] = "profil"
        run(job, ["python3", str(APP_DIR / "build_profile.py"), profile,
                  str(root / "photos" / profile), str(root / "augmented" / profile), str(USERS_DIR)])
        job["profile_saved"] = True


def train(job):
    job["step"] = "ucenje"
    if len(list(USERS_DIR.glob("*.npz"))) < 2:
        job["output"] += "Za ucenje modela sta potrebna vsaj dva profila, zato je ucenje preskoceno.\n"
        return
    run_mpi(job, "grid_mpi")
    job["report"] = read_report()


def trails(job):
    job["step"] = "zajem_poti"
    run_mpi(job, "trails_mpi")


def sensors(job):
    job["step"] = "analiza_senzorjev"
    run_mpi(job, "sensors_mpi")


def worker():
    while True:
        job, payload = pending.get()
        job["status"] = "running"
        try:
            if job["type"] == "trails":
                trails(job)
            elif job["type"] == "sensors":
                sensors(job)
            else:
                if job["type"] == "enroll":
                    enroll(job, payload["profile"], payload["images"])
                train(job)
            job["status"] = "done"
        except Exception as error:  # servis mora preziveti vsako napako opravila
            job["error"] = str(error)
            job["status"] = "failed"


class Handler(BaseHTTPRequestHandler):
    def reply(self, status, body):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path == "/report":
            return self.reply(200, {"report": read_report()})
        job = jobs.get(self.path.removeprefix("/jobs/"))
        if self.path.startswith("/jobs/") and job:
            return self.reply(200, job)
        self.reply(404, {"error": "Ne obstaja."})

    def do_POST(self):
        if self.path != "/jobs":
            return self.reply(404, {"error": "Ne obstaja."})
        length = int(self.headers.get("Content-Length") or 0)
        if not 0 < length <= MAX_BODY:
            return self.reply(413, {"error": "Zahteva je prazna ali prevelika."})
        try:
            payload = json.loads(self.rfile.read(length))
            kind = payload["type"]
            if kind == "enroll":
                if not PROFILE_NAME.match(payload["profile"]):
                    raise ValueError("Neveljavno ime profila.")
                if not 1 <= len(payload["images"]) <= MAX_IMAGES:
                    raise ValueError("Neveljavno stevilo fotografij.")
            elif kind not in ("train", "trails", "sensors"):
                raise ValueError("Neznana vrsta opravila.")
        except (ValueError, KeyError, TypeError) as error:
            return self.reply(400, {"error": str(error)})

        job = {"id": uuid.uuid4().hex, "type": kind, "status": "queued", "step": None,
               "output": "", "error": None, "report": None, "profile_saved": False}
        jobs[job["id"]] = job
        pending.put((job, payload))
        self.reply(202, {"id": job["id"]})

    def log_message(self, *args):
        pass


if __name__ == "__main__":
    threading.Thread(target=worker, daemon=True).start()
    if REMOTE_PC:
        threading.Thread(target=keep_tunnel, daemon=True).start()
    print(f"Storitev gruce poslusa na vratih {PORT}, vozlisca: {HOSTS}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", PORT), Handler).serve_forever()
