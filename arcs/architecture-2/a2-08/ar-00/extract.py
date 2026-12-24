"""Extract the historical W-Q-W episode. No simulator or game input."""

import csv
from datetime import datetime
from pathlib import Path

HERE = Path(__file__).resolve().parent
LOG = HERE.parents[2] / "combat-reflexes" / "movement" / "live-45.log"


def episode(log=LOG, first=39, last=76):
    observed = planned = origin = None
    for line in log.read_text(encoding="utf-8-sig").splitlines():
        stamp, _, event = line.partition(" ")
        if event.startswith("pve selected="):
            if observed is not None:
                raise ValueError("Unpaired observation")
            head, contacts = event.split(" contacts=")
            observed = datetime.fromisoformat(stamp.rstrip("Z"))
            fields = dict(token.split("=", 1) for token in head.split()[1:])
        elif event.startswith("pve frame="):
            if observed is None or planned is not None:
                raise ValueError("Unpaired plan")
            planned = dict(token.split("=", 1) for token in event.split()[1:])
        elif event.startswith("combat frame="):
            result = dict(token.split("=", 1) for token in event.split()[1:])
            if planned is None or result["frame"] != planned["frame"]:
                raise ValueError("Frame mismatch")
            frame = int(result["frame"])
            if first <= frame <= last:
                origin = origin or observed
                finished = datetime.fromisoformat(stamp.rstrip("Z"))
                yield dict(frame=frame, observed_ms=round((observed-origin).total_seconds()*1000),
                           result_ms=round((finished-origin).total_seconds()*1000),
                           **fields, contacts=contacts, choice=planned["choice"], result=result["result"],
                           capture_ms=result["captureMs"], analysis_ms=result["analysisMs"],
                           decision_input_ms=result["decisionAndInputMs"])
            observed = planned = None


def main():
    rows = list(episode())
    actions = [(r["frame"], r["result"]) for r in rows if r["result"] in ("Q", "W", "E", "confirmed")]
    if len(rows) != 32 or rows[0]["frame"] != 39 or actions != [
        (42, "W"), (44, "confirmed"), (65, "Q"), (67, "confirmed"), (74, "W"), (76, "confirmed")
    ]:
        raise ValueError("Unexpected flight 45 episode")
    last_frame = last_ms = -1
    for row in rows:
        if row["frame"] <= last_frame or not last_ms <= row["observed_ms"] <= row["result_ms"]:
            raise ValueError("Non-chronological episode")
        last_frame, last_ms = row["frame"], row["result_ms"]
    with (HERE / "flight-45.csv").open("w", encoding="utf-8", newline="") as output:
        writer = csv.DictWriter(output, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    print(f"Flight 45: {len(rows)} observations, {last_ms} ms, W-Q-W confirmed")


if __name__ == "__main__":
    main()
