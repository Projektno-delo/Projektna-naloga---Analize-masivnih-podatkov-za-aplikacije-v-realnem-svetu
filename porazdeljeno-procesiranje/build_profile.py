"""Iz fotografij ob registraciji naredi ORV profil data/users/<profil>.npz.

  build_profile.py <profil> <mapa_fotografij> <mapa_augmentiranih> <mapa_users>

'samples' so obrazi z originalnih fotografij (iz njih se uci SVM), 'augmented_samples'
pa obrazi z augmentiranih (dodatno jih uporablja samo prijava z obrazom).
"""
import json
import os
import sys
from pathlib import Path

import cv2
import numpy as np

sys.path.insert(0, os.getenv("ORV_DIR", "/orv"))
from face_name_preview import prepare_face

MIN_FACES = 5
# Prijava primerja obraz z vsakim vzorcem, zato jih ne shranimo neomejeno.
MAX_AUGMENTED = 30

SECOND_CHECK = cv2.CascadeClassifier(cv2.data.haarcascades + "haarcascade_frontalface_alt2.xml")
EYES = [
    cv2.CascadeClassifier(cv2.data.haarcascades + name)
    for name in ("haarcascade_eye_tree_eyeglasses.xml", "haarcascade_eye.xml")
]


def looks_like_face(face):
    """Drugo preverjanje izreza: ORV detektor vcasih kot obraz vrne cev, majico ali nos."""
    crop = (face * 255).astype(np.uint8)
    padded = cv2.copyMakeBorder(crop, 40, 40, 40, 40, cv2.BORDER_REPLICATE)
    if len(SECOND_CHECK.detectMultiScale(padded, 1.05, 2, minSize=(100, 100))) == 0:
        return False
    upper = crop[: int(crop.shape[0] * 0.65)]
    return any(len(eyes.detectMultiScale(upper, 1.05, 2, minSize=(20, 20), maxSize=(90, 90))) for eyes in EYES)


def faces_in(folder):
    faces = []
    for path in sorted(folder.rglob("*.jpg")):
        image = cv2.imread(str(path))
        if image is None:
            continue
        face, _ = prepare_face(image)
        if face is not None and looks_like_face(face):
            faces.append(face)
    return faces


def main():
    profile, photos, augmented, users = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3]), Path(sys.argv[4])
    originals = faces_in(photos)
    print(f"[PROFIL] Obraz zaznan na {len(originals)} od {len(list(photos.glob('*.jpg')))} fotografij.")
    if len(originals) < MIN_FACES:
        sys.exit(
            f"Obraz mora biti zaznan vsaj na {MIN_FACES} fotografijah. "
            "Poskusi znova: boljsa svetloba, glavo obracaj samo rahlo."
        )

    extra = faces_in(augmented)
    if len(extra) > MAX_AUGMENTED:
        extra = [extra[i] for i in np.linspace(0, len(extra) - 1, MAX_AUGMENTED).astype(int)]

    users.mkdir(parents=True, exist_ok=True)
    target = users / f"{profile}.npz"
    temporary = users / f"{profile}.tmp"
    with open(temporary, "wb") as handle:
        np.savez_compressed(
            handle,
            samples=np.array(originals, dtype=np.float32),
            augmented_samples=np.array(extra, dtype=np.float32).reshape((-1, *originals[0].shape)),
            username=profile,
            source="registracija",
        )
    os.replace(temporary, target)  # ORV API nikoli ne vidi napol zapisane datoteke
    print(f"[PROFIL] Shranjen profil: {len(originals)} originalnih in {len(extra)} augmentiranih vzorcev.")
    print(json.dumps({"faces": len(originals), "augmented_faces": len(extra)}))


if __name__ == "__main__":
    main()
