"""Python del porazdeljenega iskanja hiperparametrov (klice ga grid_mpi).

  grid_tasks.py prepare <delovna_mapa>
  grid_tasks.py fit <train.npz> <prva_naloga> <korak> <rezultat>
  grid_tasks.py finish <delovna_mapa> <tocnosti> <procesi> <niti> <sekunde>

Ena naloga = ena kombinacija parametrov na enem delu (fold) krizne validacije.
"""
import json
import os
import sys
from pathlib import Path

import joblib
import numpy as np
from sklearn.model_selection import ParameterGrid, StratifiedKFold
from sklearn.svm import SVC

sys.path.insert(0, os.getenv("ORV_DIR", "/orv"))
import train_model

FOLDS = 3
COMBINATIONS = list(ParameterGrid(train_model.PARAM_GRID))


def prepare(work):
    train_model.USERS_DIR = Path(os.getenv("USERS_DIR", "/data/users"))
    X, y, label_map = train_model.load_dataset()
    print(f"[STATUS] Skupaj uspešno naloženo: {len(X)} vzorcev obrazov.")
    if len(label_map) < 2:
        sys.exit(f"Za ucenje SVM sta potrebna vsaj 2 uporabnika v data/users, najdenih: {len(label_map)}.")

    X_train, X_test, y_train, y_test, scaler = train_model.split_and_scale(X, y)
    np.savez(work / "train.npz", X=X_train, y=y_train)
    joblib.dump((X_test, y_test, scaler, label_map), work / "rest.pkl")


def fit(train_file, first, step, result):
    data = np.load(train_file)
    X, y = data["X"], data["y"]
    # Enaka delitev, kot jo naredi GridSearchCV(cv=3) za klasifikator.
    folds = list(StratifiedKFold(n_splits=FOLDS).split(X, y))

    lines = []
    for task in range(first, len(COMBINATIONS) * FOLDS, step):
        combination, fold = divmod(task, FOLDS)
        train, test = folds[fold]
        model = SVC(probability=True, **COMBINATIONS[combination]).fit(X[train], y[train])
        lines.append(f"{task} {float(model.score(X[test], y[test]))!r}\n")
    result.write_text("".join(lines))


def finish(work, scores_file, processes, threads, seconds):
    scores = np.full((len(COMBINATIONS), FOLDS), np.nan)
    for line in scores_file.read_text().split("\n"):
        if line:
            task, score = line.split()
            scores[divmod(int(task), FOLDS)] = float(score)
    if np.isnan(scores).any():
        sys.exit("Nekatere naloge nimajo rezultata.")

    means = np.array([np.average(row) for row in scores])
    best = int(np.argmax(means))  # ob enakih tocnostih prva, enako kot GridSearchCV
    params = COMBINATIONS[best]
    print(f"[STATUS] Najboljši hiperparametri: {params}")
    print(f"[STATUS] Najboljša cross-validation točnost: {means[best] * 100:.2f}%")

    data = np.load(work / "train.npz")
    X_test, y_test, scaler, label_map = joblib.load(work / "rest.pkl")
    model = SVC(probability=True, **params).fit(data["X"], data["y"])
    model_dir = Path(os.getenv("MODEL_DIR", "/data/model_mpi"))
    accuracy = train_model.evaluate_and_save(model, X_test, y_test, scaler, label_map, model_dir)

    report = {
        "best_params": params,
        "cv_accuracy": float(means[best]),
        "test_accuracy": float(accuracy),
        "users": list(label_map.values()),
        "train_samples": len(data["y"]),
        "test_samples": len(y_test),
        "processes": processes,
        "threads_per_process": threads,
        "search_seconds": seconds,
        "results": [
            {"params": p, "mean_accuracy": float(m), "fold_accuracy": row.tolist()}
            for p, m, row in zip(COMBINATIONS, means, scores)
        ],
    }
    (model_dir / "grid_search_report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")


if __name__ == "__main__":
    command, args = sys.argv[1], sys.argv[2:]
    if command == "prepare":
        prepare(Path(args[0]))
    elif command == "fit":
        fit(args[0], int(args[1]), int(args[2]), Path(args[3]))
    elif command == "finish":
        finish(Path(args[0]), Path(args[1]), int(args[2]), int(args[3]), float(args[4]))
    else:
        sys.exit(f"Neznan ukaz: {command}")
