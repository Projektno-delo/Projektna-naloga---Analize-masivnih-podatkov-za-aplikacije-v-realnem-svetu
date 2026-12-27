"""Majhen HTTP servis na masterju, prek katerega aplikacija zaganja programe na gruci.

  POST /jobs       {"type": "enroll", "profile": "u...", "images": [base64 JPEG, ...]}
                   {"type": "train"}
  GET  /jobs/<id>  stanje in izpis opravila
  GET  /report     zadnje porocilo iskanja hiperparametrov

Opravila tecejo eno za drugim. Servis nima avtentikacije: dosegljiv naj bo samo backendu.
"""
import base64
import json
import os
import queue
import re
import subprocess
import tempfile
import threading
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

MAX_BODY = 40 * 1024 * 1024
MAX_IMAGES = 30
MAX_SIDE = 1024
PROFILE_NAME = re.compile(r"^[a-z0-9_-]{1,64}$")

jobs = {}
pending = queue.Queue()


def run(job, command, env=None):
    """Pozene program in njegov izpis sproti dodaja opravilu."""
    process = subprocess.Popen(
        command,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        errors="replace",
        env={**os.environ, "PYTHONUNBUFFERED": "1", "PYTHONWARNINGS": "ignore::UserWarning", **(env or {})},
    )
    lines = []
    for line in process.stdout:
        lines.append(line.rstrip())
        job["output"] += line
    if process.wait() != 0:
        raise RuntimeError(lines[-1] if lines else f"Program se je koncal s kodo {process.returncode}.")


def mpirun(program):
    return ["mpirun", "--bind-to", "none", "--host", HOSTS, str(APP_DIR / program)]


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
        run(job, mpirun("augment_mpi"),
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
    run(job, mpirun("grid_mpi"))
    job["report"] = read_report()


def worker():
    while True:
        job, payload = pending.get()
        job["status"] = "running"
        try:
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
            elif kind != "train":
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
    print(f"Storitev gruce poslusa na vratih {PORT}, vozlisca: {HOSTS}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", PORT), Handler).serve_forever()
