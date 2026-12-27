import numpy as np
import os
import joblib
from pathlib import Path
from sklearn.model_selection import train_test_split, GridSearchCV
from sklearn.svm import SVC
from sklearn.metrics import accuracy_score, confusion_matrix, classification_report
from sklearn.preprocessing import StandardScaler

BASE_DIR = Path(__file__).resolve().parent
DATA_DIR = BASE_DIR / "data"
USERS_DIR = DATA_DIR / "users"

def load_dataset():
    X, y = [], []
    label_map = {}
    current_label = 0

    if not USERS_DIR.exists():
        return np.array(X), np.array(y), label_map
    
    for npz_file in USERS_DIR.glob("*.npz"):
        data = np.load(npz_file, allow_pickle=True)
        samples = data["samples"]
        username = str(data["username"])
        
        label_map[current_label] = username
        
        for sample in samples:
            X.append(sample.flatten())  
            y.append(current_label)
            
        current_label += 1

    return np.array(X), np.array(y), label_map

# Mreza parametrov in pomozni funkciji si delita zaporedno in MPI ucenje.
PARAM_GRID = {
    'C': [0.1, 1, 10, 100],
    'gamma': ['scale', 'auto', 0.001, 0.01],
    'kernel': ['rbf', 'linear']
}

def split_and_scale(X, y):
    X_train, X_test, y_train, y_test = train_test_split(
        X, y, test_size=0.2, random_state=42, stratify=y
    )
    print(f"[INFO] Podatki razdeljeni: {len(X_train)} za učenje, {len(X_test)} za test.")

    print("[INFO] Normalizacija podatkov z StandardScaler...")
    scaler = StandardScaler()
    X_train = scaler.fit_transform(X_train)
    X_test = scaler.transform(X_test)
    print("[STATUS] Normalizacija uspešno izvedena!")
    return X_train, X_test, y_train, y_test, scaler

def evaluate_and_save(model, X_test, y_test, scaler, label_map, model_dir):
    y_pred = model.predict(X_test)
    acc = accuracy_score(y_test, y_pred)
    print(f"[EVALVACIJA] Točnost modela na testnih podatkih: {acc * 100:.2f}%")
    print("[EVALVACIJA] Confusion matrix:")
    print(confusion_matrix(y_test, y_pred))
    print("[EVALVACIJA] Classification report:")
    print(classification_report(y_test, y_pred, target_names=list(label_map.values())))

    model_dir.mkdir(parents=True, exist_ok=True)

    joblib.dump(model, model_dir / "svm_model.pkl")
    joblib.dump(label_map, model_dir / "label_map.pkl")
    joblib.dump(scaler, model_dir / "scaler.pkl")
    print("[STATUS] Model, scaler in label_map uspešno shranjeni!")
    return acc

if __name__ == "__main__":
    X, y, label_map = load_dataset()
    print(f"[STATUS] Skupaj uspešno naloženo: {len(X)} vzorcev obrazov.")
    
    if len(X) == 0:
        print("[OPOZORILO] Ni podatkov za trening! Preveri mapo z uporabniki.")
    else:
        X_train, X_test, y_train, y_test, scaler = split_and_scale(X, y)
        
        print("[INFO] Optimizacija hiperparametrov z GridSearchCV...")
        grid_search = GridSearchCV(SVC(probability=True), PARAM_GRID, cv=3, scoring='accuracy', verbose=1)
        grid_search.fit(X_train, y_train)
        model = grid_search.best_estimator_
        print(f"[STATUS] Najboljši hiperparametri: {grid_search.best_params_}")
        print(f"[STATUS] Najboljša cross-validation točnost: {grid_search.best_score_ * 100:.2f}%")
        
        evaluate_and_save(model, X_test, y_test, scaler, label_map, BASE_DIR / "model")
