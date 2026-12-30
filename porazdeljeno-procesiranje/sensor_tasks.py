"""Python del paketne analize senzorskih meritev (klice ga sensors_mpi) in sinteticni podatki za meritve.

  sensor_tasks.py export <delovna_mapa> <vrstic_na_paket> [bralcev]
  sensor_tasks.py save <porocilo.json>
  sensor_tasks.py generate <stevilo_meritev> [naprav]      (sinteticne meritve za preizkus in meritve)
  sensor_tasks.py clear                                    (izbrise sinteticne meritve)

export bere kolekcijo mobileSensorReadings v paketih (po _id) z vec procesi hkrati in vsak paket
zapise v binarno datoteko: na meritev 7 stevil double (naprava, cas [s], ax, ay, az, sirina, dolzina;
manjkajoca lokacija = NaN). Za vsak zapisan paket izpise vrstico "BATCH <pot> <vrstic>", da ga
sensors_mpi takoj poslje prostemu procesu, na koncu pa "END <vrstic> <sekund>".
"""
import json
import math
import os
import sys
import time
from array import array
from datetime import datetime, timedelta, timezone
from multiprocessing import Pool
from pathlib import Path

from pymongo import MongoClient

MONGODB_URI = os.getenv("MONGODB_URI", "mongodb://mongodb:27017")
MONGODB_DB = os.getenv("MONGODB_DB", "hribovc")
READINGS = "mobileSensorReadings"
ANALYSES = "sensorAnalyses"
EPOCH = datetime(1970, 1, 1)
PROJECTION = {"_id": 1, "deviceId": 1, "userEmail": 1, "accelerometer": 1, "location": 1,
              "deviceTimestamp": 1, "receivedAt": 1}


def collection(name=READINGS):
    return MongoClient(MONGODB_URI, serverSelectionTimeoutMS=5000)[MONGODB_DB][name]


def say(line):
    os.write(1, (line + "\n").encode())  # en klic write: vrstice vec procesov se ne premesajo


# ---- export ----

def boundary(args):
    """_id meritve na mestu offset (meja med bralci)."""
    offset, = args
    doc = next(collection().find({}, {"_id": 1}).sort("_id", 1).skip(offset).limit(1), None)
    return doc["_id"] if doc else None


def number(value):
    try:
        value = float(value)
    except (TypeError, ValueError):
        return math.nan
    return value if math.isfinite(value) else math.nan


def read_range(args):
    reader, low, high, work, batch_rows, devices = args
    query = {}
    if low is not None:
        query.setdefault("_id", {})["$gte"] = low
    if high is not None:
        query.setdefault("_id", {})["$lt"] = high
    index = {device: i for i, device in enumerate(devices)}
    emails = {}
    rows = array("d")
    batch = total = 0

    def flush():
        nonlocal rows, batch
        if not rows:
            return
        path = Path(work) / f"batch_{reader}_{batch:05d}.bin"
        with open(path, "wb") as handle:
            rows.tofile(handle)
        say(f"BATCH {path} {len(rows) // 7}")
        rows = array("d")
        batch += 1

    for doc in collection().find(query, PROJECTION).sort("_id", 1).batch_size(20000):
        device = doc.get("deviceId") or "unknown-device"
        if device not in index:  # dodana med izvozom
            continue
        emails.setdefault(device, doc.get("userEmail") or "unknown")
        stamp = doc.get("deviceTimestamp") or doc.get("receivedAt") or doc["_id"].generation_time.replace(tzinfo=None)
        acc = doc.get("accelerometer") or {}
        loc = doc.get("location") or {}
        rows.extend((index[device], (stamp - EPOCH).total_seconds(), number(acc.get("x")), number(acc.get("y")),
                     number(acc.get("z")), number(loc.get("latitude")), number(loc.get("longitude"))))
        total += 1
        if len(rows) >= batch_rows * 7:
            flush()
    flush()
    return total, emails


def export(work, batch_rows, readers):
    start = time.time()
    readings = collection()
    devices = sorted(device or "unknown-device" for device in readings.distinct("deviceId"))
    count = readings.estimated_document_count()
    readers = max(1, min(readers, count // max(batch_rows, 1) or 1))
    with Pool(readers) as pool:
        bounds = pool.map(boundary, [(count * k // readers,) for k in range(1, readers)]) if readers > 1 else []
        limits = [None, *bounds, None]
        jobs = [(k, limits[k], limits[k + 1], str(work), batch_rows, devices) for k in range(readers)]
        results = pool.map(read_range, jobs)
    emails = {}
    for _, found in results:
        emails.update(found)
    with open(Path(work) / "devices.tsv", "w", encoding="utf-8") as handle:
        for device in devices:
            handle.write(f"{device}\t{emails.get(device, 'unknown')}\n")
    say(f"END {sum(total for total, _ in results)} {time.time() - start:.3f} {readers}")


def save(report_file):
    report = json.loads(Path(report_file).read_text(encoding="utf-8"))
    report["createdAt"] = datetime.now(timezone.utc)
    collection(ANALYSES).insert_one(report)
    print(f"[STATUS] Porocilo analize shranjeno v MongoDB ({ANALYSES}).", flush=True)


# ---- sinteticne meritve ----

STATES = {  # sum pospeska [g], hitrost [m/s], trajanje odseka [s]
    "mirovanje": (0.01, 0.0, (60, 600)),
    "hoja": (0.15, 1.1, (300, 1800)),
    "intenzivno": (0.45, 2.2, (60, 300)),
}


def generate_device(args):
    import numpy as np

    device, count, seed = args
    rng = np.random.default_rng(seed)
    rate = 2.0  # Hz, kot mobilna aplikacija (Accelerometer.setUpdateInterval(500))
    start = datetime(2026, 6, 1, 7, 0) + timedelta(minutes=int(rng.integers(0, 600)))
    lat, lon = rng.uniform(46.0, 46.5), rng.uniform(13.7, 15.6)
    heading = rng.uniform(0, 2 * math.pi)
    readings = collection()
    docs, i = [], 0
    while i < count:
        state = rng.choice(list(STATES), p=[0.25, 0.6, 0.15])
        noise, speed, (low, high) = STATES[state]
        n = min(count - i, int(rng.uniform(low, high) * rate))
        tilt = rng.normal(0, 0.2, 3) + [0, 0, 1]
        gravity = tilt / np.linalg.norm(tilt)
        acc = gravity + rng.normal(0, noise, (n, 3))
        fall = state == "hoja" and rng.random() < 0.05 and n > 80
        if fall:  # sunek in nato mirovanje (padec)
            at = int(rng.integers(0, n - 80))
            acc[at] = gravity * rng.uniform(3.0, 4.0)
            acc[at + 1:at + 80] = gravity + rng.normal(0, 0.01, (79, 3))
        for j in range(n):
            moving = speed * (0 if fall and at < j < at + 80 else 1)
            heading += rng.normal(0, 0.05)
            step = moving / rate
            lat += step * math.cos(heading) / 111320
            lon += step * math.sin(heading) / (111320 * math.cos(math.radians(lat)))
            stamp = start + timedelta(seconds=(i + j) / rate)
            location = None if rng.random() < 0.05 else {
                "latitude": lat + rng.normal(0, 3e-5), "longitude": lon + rng.normal(0, 3e-5)}
            docs.append({
                "deviceId": f"sintetika-{device:02d}",
                "userEmail": f"sintetika{device:02d}@hribovc.test",
                "accelerometer": {"x": float(acc[j, 0]), "y": float(acc[j, 1]), "z": float(acc[j, 2])},
                "location": location,
                "deviceTimestamp": stamp,
                "receivedAt": stamp + timedelta(milliseconds=150),
                "source": "synthetic",
            })
            if len(docs) >= 10000:
                readings.insert_many(docs, ordered=False)
                docs = []
        i += n
    if docs:
        readings.insert_many(docs, ordered=False)
    return count


def generate(count, devices):
    readings = collection()
    readings.create_index("deviceId")
    start = time.time()
    per_device = [count // devices + (1 if d < count % devices else 0) for d in range(devices)]
    with Pool(min(devices, os.cpu_count() or 2)) as pool:
        done = sum(pool.map(generate_device, [(d, n, 1000 + d) for d, n in enumerate(per_device) if n]))
    print(f"Dodanih sinteticnih meritev: {done} ({devices} naprav), {time.time() - start:.1f} s. "
          f"Skupaj v bazi: {readings.estimated_document_count()}")


def clear():
    deleted = collection().delete_many({"source": "synthetic"}).deleted_count
    print(f"Izbrisanih sinteticnih meritev: {deleted}")


if __name__ == "__main__":
    command, args = sys.argv[1], sys.argv[2:]
    if command == "export":
        export(Path(args[0]), int(args[1]), int(args[2]) if len(args) > 2 else int(os.getenv("EXPORT_READERS", "4")))
    elif command == "save":
        save(args[0])
    elif command == "generate":
        generate(int(args[0]), int(args[1]) if len(args) > 1 else 20)
    elif command == "clear":
        clear()
    else:
        sys.exit(f"Neznan ukaz: {command}")
