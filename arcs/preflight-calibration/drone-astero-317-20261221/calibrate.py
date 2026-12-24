"""Build the small-font OCR alphabet offline. Run with opencv-python-headless."""
import base64
import json
from pathlib import Path

import cv2

root = Path(__file__).resolve().parent
metadata = json.loads((root / "calibration.json").read_text(encoding="utf-8"))


def read(name):
    return cv2.imread(str(root / name), cv2.IMREAD_GRAYSCALE)


# Only the text itself, no window borders, positions, ship or expected totals.
# The tooltip covers the beginning of "Drones", but leaves both suffixes.
bay = read("baseline.png")
active = read("idle.png")
launch = read("launch-transition.png")
three = read("returning-three.png")
two = read("returning-two.png")
templates = {
    "bay": bay[55:68, 90:152],
    "space": bay[78:91, 90:163],
    "empty": bay[98:111, 60:102],
    "idle": active[104:117, 149:169],
    "idleIcon": active[104:117, 59:71],
    "Warrior I": active[104:117, 102:147],
    "end1": active[55:68, 158:164],
    "end2": bay[55:68, 165:171],
    "slash": bay[78:91, 168:174],
    "endSpace": bay[78:91, 180:186],
    # Subpixel phases differ between columns, even within one header.
    "0a": bay[55:68, 159:165],
    "0b": bay[78:91, 163:169],
    "1a": bay[55:68, 152:158],
    "2a": two[78:91, 163:169],
    "3a": three[78:91, 163:169],
    "4a": active[78:91, 163:169],
    "4b": bay[78:91, 174:180],
    "6a": active[55:68, 152:158],
    "7a": three[55:68, 152:158],
    "8a": two[55:68, 152:158],
    "9a": launch[55:68, 152:158],
}


def locate(image, key):
    scores = cv2.matchTemplate(image, templates[key], cv2.TM_CCOEFF_NORMED)
    _, score, _, point = cv2.minMaxLoc(scores)
    if score < .90 or (scores >= .90).sum() != 1:
        raise ValueError((key, score, point))
    return point


for sample in metadata["samples"]:
    frame = read(sample["file"])
    x, y = locate(frame, "bay")
    xx, yy = locate(frame, "space")
    if x != xx or yy <= y:
        raise ValueError(sample["file"])
    print(sample["file"], "bay", (x, y), "space", (xx, yy))

out = root.parents[2] / "telemetry" / "drone-font-13.json"
out.write_text(json.dumps({key: base64.b64encode(value.tobytes()).decode("ascii")
                           for key, value in templates.items()}, indent=2) + "\n", encoding="ascii")
