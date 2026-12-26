"""Augmentira slike s seznama. Uporaba: augment_chunk.py <seznam> <rezultat>"""
import os
import sys
from pathlib import Path

import cv2

sys.path.insert(0, os.getenv("ORV_DIR", "/orv"))
from augment_images import build_augmentations, is_low_light, read_image, safe_stem, write_image

INPUT_DIR = Path(os.getenv("INPUT_DIR", "/data/test_images"))
OUTPUT_DIR = Path(os.getenv("OUTPUT_DIR", "/data/augmented_mpi"))

# En proces MPI = eno jedro, sicer si procesi med seboj jemljejo jedra.
cv2.setNumThreads(1)

results = []
for relative in Path(sys.argv[1]).read_text().splitlines():
    source = INPUT_DIR / relative
    try:
        image = read_image(source)
    except ValueError as error:
        print(error, file=sys.stderr)
        continue

    low_light, _ = is_low_light(image, 85)
    augmentations = build_augmentations(image, low_light=low_light)
    for name, augmented in augmentations:
        write_image(OUTPUT_DIR / Path(relative).parent / f"{safe_stem(source)}__{name}.jpg", augmented)
    results.append(f"{relative}\t{len(augmentations)}\n")

Path(sys.argv[2]).write_text("".join(results))
