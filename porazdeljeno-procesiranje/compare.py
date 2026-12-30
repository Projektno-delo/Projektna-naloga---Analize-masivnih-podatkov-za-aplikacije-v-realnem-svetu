"""Meritve za porocilo: augmentacija, iskanje SVM, zajem poti in analiza senzorjev na enem in na dveh racunalnikih.

  docker compose exec master python3 /app/compare.py
  docker compose exec master python3 /app/compare.py --ponovitve 5 --velikosti 1 4 8
  docker compose exec master python3 /app/compare.py --opravila poti senzorji
  docker compose exec master python3 /app/compare.py --opravila poti senzorji --en-racunalnik

Pri zajemu poti se meri tudi zaporedni zajem (trail-scraper.js brez gruce, vrstica z 0 racunalniki).
Analiza senzorjev uporabi meritve, ki so v bazi (vec jih dodate s sensor_tasks.py generate).
Poti in porocila analize se pri meritvah ne shranjujejo v bazo.

Vsaka meritev je en zagon mpirun (s casom zagona vred). Vse meritve se shranijo v
porazdeljeno-procesiranje/rezultati/ kot CSV, na zaslon pa se izpise povzetek.
Model in augmentirane slike gredo v zacasno mapo, zato obstojecih ne spremeni.
"""
import argparse
import csv
import os
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

import cluster_service as cluster

IMAGES = Path(os.getenv("INPUT_DIR", "/data/test_images"))
RESULTS = Path(os.getenv("RESULTS_DIR", "/data/rezultati"))
EXTENSIONS = {".jpg", ".jpeg", ".png", ".bmp", ".webp"}


def enlarged(times, target):
    """Kopira testne slike times-krat, da je dela vec. Vrne stevilo slik."""
    images = [path for path in IMAGES.rglob("*") if path.suffix.lower() in EXTENSIONS]
    for copy in range(times):
        for image in images:
            destination = target / f"kopija{copy}" / image.relative_to(IMAGES)
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(image, destination)
    return len(images) * times


def measure(program, computers, env):
    """En zagon programa na enem ali obeh racunalnikih (0 = zaporedni zajem poti brez gruce)."""
    hosts = f"{cluster.LOCAL_HOST}:{cluster.SLOTS}"
    if computers == 2:
        hosts += f",{cluster.PEER_IP}:{cluster.SLOTS}"
    command = program if computers == 0 else cluster.mpirun(program, hosts)
    tunnel_env = cluster.TUNNEL_ENV if computers == 2 else {}
    before = cluster.tunnel_bytes()
    start = time.time()
    result = subprocess.run(command, capture_output=True, text=True,
                            env={**os.environ, "PYTHONWARNINGS": "ignore::UserWarning", **tunnel_env, **env})
    seconds = time.time() - start
    after = cluster.tunnel_bytes()
    if result.returncode != 0 or (computers == 2 and (not before or not after)):
        sys.exit(f"Meritev ({program}) ni uspela:\n{result.stdout}{result.stderr}")
    before, after = before or (0, 0), after or (0, 0)
    per_computer = cluster.per_computer(result.stdout)
    return {
        "seconds": seconds,
        "sent": (after[0] - before[0]) / 1e6,
        "received": (after[1] - before[1]) / 1e6,
        "slowest": [entry["slowest"] for host, entry in sorted(per_computer.items(),
                                                              key=lambda item: item[0] != cluster.LOCAL_HOST)],
    }


def number(value):
    return f"{value:.2f}".replace(".", ",")  # decimalna vejica za slovenski Excel


def main():
    parser = argparse.ArgumentParser(description="Meritve na enem in na dveh racunalnikih.")
    parser.add_argument("--ponovitve", type=int, default=3, help="meritev na nastavitev (privzeto 3)")
    parser.add_argument("--velikosti", type=int, nargs="+", default=[1, 4],
                        help="kolikokrat se ponovi nabor testnih slik (privzeto 1 4)")
    parser.add_argument("--opravila", nargs="+", default=["augmentacija", "svm"],
                        choices=["augmentacija", "svm", "poti", "senzorji"],
                        help="kaj se meri (privzeto augmentacija svm)")
    parser.add_argument("--gore-na-regijo", type=int, default=3,
                        help="gora na regijo pri zajemu poti (privzeto 3, da hribi.net ne obremenimo prevec)")
    parser.add_argument("--en-racunalnik", action="store_true",
                        help="meri samo na tem racunalniku (brez drugega racunalnika)")
    args = parser.parse_args()
    computer_counts = (1,) if args.en_racunalnik else (1, 2)
    if not args.en_racunalnik and (not cluster.REMOTE_PC or not cluster.remote_ready()):
        sys.exit("Drugi racunalnik ni dosegljiv: preveri REMOTE_PC, kabel in compose.pc2.yaml na njem.")

    with tempfile.TemporaryDirectory() as temporary:
        work = Path(temporary)
        jobs = []
        for size in args.velikosti if "augmentacija" in args.opravila else []:
            count = enlarged(size, work / f"slike{size}")
            if not count:
                sys.exit("V data/test_images ni slik.")
            jobs.append(("augmentacija", f"{count} slik", "augment_mpi",
                         {"INPUT_DIR": str(work / f"slike{size}"), "OUTPUT_DIR": str(work / "izhod")}))
        profiles = len(list(cluster.USERS_DIR.glob("*.npz")))
        if "svm" not in args.opravila:
            pass
        elif profiles >= 2:
            (work / "model").mkdir()
            jobs.append(("iskanje SVM", f"{profiles} profilov", "grid_mpi", {"MODEL_DIR": str(work / "model")}))
        else:
            print("Iskanje SVM preskoceno: potrebna sta vsaj dva profila v data/users.")
        if "poti" in args.opravila:
            mountains = args.gore_na_regijo
            jobs.append(("zajem poti", f"{mountains} gore/regijo", "trails_mpi",
                         {"TRAILS_MOUNTAINS_PER_REGION": str(mountains), "TRAILS_PER_MOUNTAIN": "10", "TRAILS_SAVE": "0"}))
        if "senzorji" in args.opravila:
            from sensor_tasks import collection
            readings = collection().estimated_document_count()
            if readings:
                jobs.append(("analiza senz.", f"{readings} meritev", "sensors_mpi", {"SENSORS_SAVE": "0"}))
            else:
                print("Analiza senzorjev preskocena: v bazi ni meritev (sensor_tasks.py generate).")
        if not jobs:
            sys.exit("Ni opravil za merjenje.")

        RESULTS.mkdir(parents=True, exist_ok=True)
        path = RESULTS / f"meritve-{datetime.now(timezone.utc):%Y%m%d-%H%M%S}.csv"
        overview = []
        with open(path, "w", newline="") as handle:
            table = csv.writer(handle, delimiter=";")
            table.writerow(["opravilo", "velikost", "racunalniki", "procesi", "ponovitev", "cas_s",
                            "kabel_poslano_MB", "kabel_prejeto_MB", "pc1_najpocasnejsi_s", "pc2_najpocasnejsi_s"])
            for name, size, program, env in jobs:
                print(f"{name}, {size}: ogrevanje (se ne steje) ...", flush=True)
                measure(program, computer_counts[-1], env)
                runs = {0: [], 1: [], 2: []}
                sequential = ["node", "/hribovc/trail-scraper.js", "sequential",
                              env.get("TRAILS_MOUNTAINS_PER_REGION", "3"), "10"]
                for repeat in range(1, args.ponovitve + 1):
                    # izmenicno, da morebitna obremenitev prizadene vse enako
                    for computers in ((0,) if program == "trails_mpi" else ()) + computer_counts:
                        run_program = sequential if computers == 0 else program
                        shutil.rmtree(work / "izhod", ignore_errors=True)
                        run = measure(run_program, computers, env)
                        runs[computers].append(run)
                        print(f"  meritev {repeat}, racunalniki: {computers} -> {run['seconds']:.1f} s", flush=True)
                        table.writerow([name, size, computers, max(1, computers * cluster.SLOTS), repeat,
                                        number(run["seconds"]), number(run["sent"]), number(run["received"]),
                                        *map(number, run["slowest"])])
                        handle.flush()
                one = statistics.mean(run["seconds"] for run in runs[1])
                if runs[0]:
                    zero = statistics.mean(run["seconds"] for run in runs[0])
                    overview.append(f"{name:<13} {'zaporedno':<12} {zero:>8.1f}   (1 proces, brez gruce; "
                                    f"pohitritev 1 PC: {zero / one:.2f}x)")
                if runs[2]:
                    two = statistics.mean(run["seconds"] for run in runs[2])
                    cable = statistics.mean(run["sent"] + run["received"] for run in runs[2])
                    overview.append(f"{name:<13} {size:<12} {one:>8.1f} {two:>9.1f} {one / two:>10.2f}x {cable:>10.1f}")
                else:
                    overview.append(f"{name:<13} {size:<12} {one:>8.1f} {'-':>9} {'-':>11} {'-':>10}")

    print(f"\nPOVZETEK (povprecje meritev: {args.ponovitve}, procesov na racunalnik: {cluster.SLOTS})")
    print(f"{'opravilo':<13} {'velikost':<12} {'1 PC [s]':>8} {'2 PC [s]':>9} {'pohitritev':>11} {'kabel [MB]':>10}")
    print("\n".join(overview))
    print(f"\nVse meritve: porazdeljeno-procesiranje/rezultati/{path.name}")


if __name__ == "__main__":
    main()
