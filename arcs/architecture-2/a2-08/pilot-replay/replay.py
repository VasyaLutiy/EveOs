"""Replay one fixed timeline. Suggestions never feed back into game state."""
import argparse
import json
import math
import statistics
import time
from dataclasses import dataclass
from pathlib import Path


# The sole export boundary for private decisions.jsonl. Never forward whole views.
SIGNALS = {
    "distanceM": "target_distance_m", "ownMps": "own_speed_mps",
    "closingMps": "target_closing_mps", "shieldPct": "shield_pct",
    "shieldLeftSec": "shield_time_left_s", "propulsion": "mwd_or_ab_active",
    "scram": "scrambler_active", "web": "web_active", "weapon": "weapon_active",
    "orderActive": "order_active",
}


@dataclass(frozen=True)
class Frame:
    n: int
    at: int
    ready: int
    target: int | None
    stopped: bool
    signals: dict


def number(value):
    if type(value) not in (int, float) or not math.isfinite(value):
        return None
    return round(value, 1)


def read_frame(row):
    view = row["view"]
    signals = view["signals"]
    values = {key: number(signals.get(field)) for key, field in SIGNALS.items()}
    bounded = "shield_pct" in view.get("atMost", [])
    values["shieldMaxPct"] = values["shieldPct"] if bounded else None
    if bounded:
        values["shieldPct"] = None
    target = view.get("target")
    if (type(target) is not int or view.get("issue") is not None
            or sum(c.get("active") is True for c in row.get("cards") or []) != 1):
        target = None
    n, at, age = row["n"], row["atMs"], row["ageMs"]
    if any(type(i) is not int or i < 0 for i in (n, at, age)):
        raise ValueError("invalid frame clock")
    return Frame(n, at, at + age, target, view.get("stop") is not None, values)


def recording(path):
    frames = []
    with path.open(encoding="utf-8-sig") as stream:
        for line in stream:
            event = json.loads(line)
            if event.get("type") == "end":
                break
            if event.get("type") == "frame":
                frames.append(read_frame(event))
                if frames[-1].stopped:
                    break
    return frames


def example():
    # Synthetic observations in seconds. No ship, name, fit or tactical threshold.
    distances = [9000, 7800, 5600, 3500, 2800, 3200, 4100, 5000, 5400, None, None]
    frames = []
    for i, distance in enumerate(distances):
        signals = dict.fromkeys(SIGNALS)
        signals.update(distanceM=distance, shieldPct=100 - i * 7, shieldMaxPct=None,
                       closingMps=distances[i-1] - distance if i and distance else None)
        frames.append(Frame(i+1, i*1000, i*1000+200, 1 if distance else None,
                            i == len(distances)-1, signals))
    return frames


def packet(frames, source, plan):
    # Work backwards through this uninterrupted contact only.
    history = []
    for row in reversed(frames):
        if row.ready > source.ready or row.n > source.n:
            continue
        if row.stopped or row.target != source.target or source.at - row.at >= 4000:
            break
        history.append(row)
    samples = []
    for back in (3000, 2000, 1000, 0):
        row = next((f for f in history if f.at <= source.at - back), None)
        if row and (not samples or samples[-1]["offsetMs"] != row.at - source.at):
            samples.append(dict(row.signals, offsetMs=row.at - source.at))
    return dict(frame=source.n, ageMs=source.ready - source.at, plan=plan, samples=samples)


def allowed(answer, plan, alternative):
    return answer in ({"op": "stay", "tactic": plan},
                      {"op": "switch", "tactic": alternative})


def assess(frames, source, when, ttl):
    # Even a transient gap invalidates an old reply if the same slot reappears.
    seen = [f for f in frames if f.ready <= when and f.n >= source.n]
    last = seen[-1]
    if last.stopped:
        reason = "stopped"
    elif when > frames[-1].ready:
        reason = "end_of_recording"
    elif any(f.target is None for f in seen):
        reason = "lost"
    elif any(f.target != source.target for f in seen):
        reason = "target_changed"
    elif when - source.at > ttl:
        reason = "expired"
    elif last.signals["distanceM"] is None or source.signals["distanceM"] is None:
        reason = "distance_unknown"
    else:
        reason = "candidate"
    return reason, last


def replay(frames, events, plan, alternative, ttl, decide, clock=None):
    """With a real clock, wait against absolute deadlines. With no clock use virtual ms."""
    if not frames or any(a.at > b.at or a.ready > b.ready or a.n >= b.n or a.stopped
                         for a, b in zip(frames, frames[1:])):
        raise ValueError("expected one ordered fight")
    scheduled = [f for f in frames if f.n in events]
    if not scheduled or [f.n for f in scheduled] != events:
        raise ValueError("events must name existing frames in strictly ascending order")
    if plan == alternative or ttl <= 0:
        raise ValueError("expected different plans and a positive lifetime")
    now = scheduled[0].ready
    origin = clock() - now if clock else None
    i = 0
    while i < len(scheduled):
        due = scheduled[i].ready
        if clock:
            time.sleep(max(0, (origin + due - clock()) / 1000))
            now = max(due, clock() - origin)
        else:
            now = max(due, now)
        # A single pending slot. Acknowledging the tool can keep the turn busy.
        while i+1 < len(scheduled) and scheduled[i+1].ready <= now:
            yield dict(frame=scheduled[i].n, skipped="superseded")
            i += 1
        src = scheduled[i]
        i += 1
        state, _ = assess(frames, src, now, ttl)
        if state != "candidate":
            yield dict(frame=src.n, skipped=state)
            continue
        data = packet(frames, src, plan)
        data["ageMs"] = now - src.at
        answer, delay, occupied = decide(data)
        if not 0 <= delay <= occupied:
            raise ValueError("inconsistent decision clock")
        received = now + delay
        state, last = assess(frames, src, received, ttl)
        fresh = next((f for f in frames if f.at >= received and f.n > src.n), None)
        valid = allowed(answer, plan, alternative)
        yield dict(frame=src.n, captureMs=src.at, readyMs=src.ready, dispatchMs=now,
                   decisionMs=delay, turnMs=occupied, ageMs=received-src.at,
                   decision=answer if valid else None, atReply=state if valid else "invalid",
                   latestFrame=last.n, latestDistanceM=last.signals["distanceM"],
                   nextFrame=fresh.n if fresh else None, nextReadyMs=fresh.ready if fresh else None,
                   nextDistanceM=fresh.signals["distanceM"] if fresh else None,
                   atNextRead=assess(frames, src, fresh.ready, ttl)[0] if fresh else None)
        now += occupied


def summary(rows):
    answered = [r for r in rows if "decision" in r]
    valid = [r for r in answered if r["decision"] is not None]
    result = dict(requests=len(answered), valid=len(valid), skipped=len(rows)-len(answered),
                  candidates=sum(r["atReply"] == "candidate" for r in valid))
    if valid:
        result["medianMs"] = {k: statistics.median(r[k] for r in valid)
                              for k in ("decisionMs", "turnMs", "ageMs")}
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--mode", choices=("demo", "json", "tool"), default="demo")
    parser.add_argument("--log", type=Path, help="private decisions.jsonl, one fight")
    parser.add_argument("--events", type=int, nargs="+", help="frame numbers")
    parser.add_argument("--plan", default="Keep")
    parser.add_argument("--alternative", default="Orbit")
    parser.add_argument("--brief", default="", help="optional public scenario sent to the model")
    parser.add_argument("--ttl-ms", type=int, default=4000, help="experimental age limit")
    args = parser.parse_args()
    if args.log and not args.events:
        parser.error("choose --events for a recording")
    frames = recording(args.log) if args.log else example()
    events = args.events or [1, 2, 3, 6, 9]
    rows = []

    def run(decide, clock=None):
        for row in replay(frames, events, args.plan, args.alternative, args.ttl_ms, decide, clock):
            print(json.dumps(row), flush=True)
            rows.append(row)

    if args.mode == "demo":
        run(lambda data: (dict(op="stay", tactic=data["plan"]), 1600, 2400))
    else:
        from pilot import Pilot
        with Pilot(args.mode, args.plan, args.alternative, args.brief) as client:
            print(json.dumps(dict(mode=args.mode, setupMs=client.setup_ms)), flush=True)
            run(client.decide, lambda: time.monotonic_ns() // 1_000_000)
    print(json.dumps(summary(rows)))


if __name__ == "__main__":
    main()
