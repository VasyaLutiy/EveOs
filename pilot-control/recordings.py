"""Offline, local extraction of two reviewed Codex turns and their EveOS calls."""
import json
from datetime import datetime
from pathlib import Path

HERE = Path(__file__).resolve().parent
SHIP = "Astero 317"
HOME = "Simbeloud VI - Moon 1 - Freedom Extension Storage"
STAR = "Simbeloud - Star"
# First and last call numbers used by the offline replay.
SOURCES = {
    "roundtrip": (1, 21),
    "stale": (4, 14),
}
# Manual review of the archived MCP crops. Keys are local to each recording.
ACTIONS = {
    "roundtrip": {3: "undock", 8: "menu", 10: "warp", 14: "select", 18: "dock"},
    "stale": {6: "undock", 8: "menu", 10: "warp", 13: "select", 14: "dock"},
}
FACTS = {
    "roundtrip": {
        1: {"station": HOME, "ship": SHIP, "hangar": True},
        6: {"space": True},
        8: {"star": STAR, "distance_m": 0},
        10: {"warping_to": STAR},
        15: {"near": STAR, "selected": HOME},
        16: {"stopped_warp": True},
        19: {"warping_to": HOME},
        20: {"station": HOME},
        21: {"hangar": True, "ship": SHIP},
    },
    "stale": {
        2: {"station": HOME, "ship": SHIP, "hangar": True},
        4: {"space": True},
        6: {"star": STAR, "distance_m": 0},
        8: {"warping_to": STAR},
        10: {"near": STAR, "selected": HOME},
    },
}


def require(ok, label):
    if not ok:
        raise ValueError(label)


def millis(utc):
    return int(datetime.fromisoformat(utc.replace("Z", "+00:00")).timestamp() * 1000)


def local_source(name):
    file = HERE.parent / ".local" / "recordings.json"
    if not file.is_file():
        raise FileNotFoundError("Archive extraction requires .local/recordings.json")
    entry = json.loads(file.read_text(encoding="utf-8-sig"))[name]
    for key in ("thread", "turn", "run"):
        require(isinstance(entry[key], str) and entry[key].strip(), "missing_" + key)
    require(0 < entry["low"] <= entry["high"], "invalid_ordinal_range")
    return entry


def codex_calls(path, source):
    thread, turn = source["thread"], source["turn"]
    low, high = source["low"], source["high"]
    session = None
    calls = []
    with path.open("rb") as stream:
        for line in stream:
            # Avoid decoding unrelated turns of multi-gigabyte local rollouts.
            if b"2026-12-20T" not in line[:48]:
                continue
            row = json.loads(line)
            n = row["ordinal"]
            if not low <= n <= high:
                continue
            q = row["payload"]
            if not q.get("turn_id", "").startswith(turn):
                continue
            if n == high and q["type"] == "task_complete":
                return calls, millis(row["timestamp"])
            if q.get("type") != "item_completed" or q["item"]["type"] != "McpToolCall":
                continue
            item = q["item"]
            require(q["thread_id"].startswith(thread) and item["server"] == "eveos_mouse",
                    "unexpected_thread_or_server")
            meta = json.loads(item["result"]["content"][0]["text"])
            if "content" in meta:
                meta = json.loads(meta["content"][0]["text"])
            session = session or meta["sessionId"]
            require(session and session == meta["sessionId"], "session_changed")
            args = item["arguments"]
            require(args.get("sessionId", session) == session, "foreign_source")
            calls.append((n, millis(row["timestamp"]), item["tool"], args, meta))
    raise ValueError("missing_turn_end")


def extract(name, rollout, diagnostics):
    source = local_source(name)
    run = source["run"]
    first, last = SOURCES[name]
    calls, end = codex_calls(rollout, source)
    expected = list(range(first, last + 1))
    starts, finishes = {}, {}
    with diagnostics.open("rb") as stream:
        for seq, line in enumerate(stream, 1):
            d = json.loads(line)
            require(d["seq"] == seq and d["runId"].startswith(run), "journal_gap_or_wrong_run")
            if d["event"] not in ("call.start", "call.finish") or d["callId"] not in expected:
                continue
            entries = starts if d["event"] == "call.start" else finishes
            require(d["callId"] not in entries, "duplicate_call")
            entries[d["callId"]] = d
            if list(finishes) == expected:
                break
    require(list(starts) == list(finishes) == expected and len(calls) == len(expected),
            "incomplete_recording")
    zero = millis(starts[first]["utc"])
    events = []
    for i, (ordinal, received, tool, args, meta) in zip(expected, calls):
        a, b = starts[i], finishes[i]
        frame = b.get("frameId")
        at = millis(b["utc"])
        action = ACTIONS[name].get(i)
        require(a["tool"] == b["tool"] == tool and (tool == "click") == bool(action),
                "tool_mismatch")
        require(abs(received - at) <= 100 and b["delivery"] == "written", "delivery_mismatch")
        for key in ("frameId", "inputEvents", "reason", "status"):
            default = {"inputEvents": 0, "status": "observed"}.get(key)
            require(meta.get(key, default) == b.get(key, default), "mismatch_" + key)
        if action:
            require(a["sourceFrameId"] == args["sourceFrameId"] == meta["sourceFrameId"]
                    and a["x"] == args["x"] and a["y"] == args["y"], "gesture_mismatch")
        require(b["status"] in ("observed", "captured", "rejected")
                and b.get("reason") in (None, "stale_frame"), "unknown_result")
        event = dict(run=name, call=i, ordinal=ordinal, tool=tool, at=at-zero,
                     received=max(at, received)-zero, frame=frame, status=b["status"])
        if action:
            event.update(action=action, source=a["sourceFrameId"], sent=b["inputCompleted"],
                         inputs=b["inputEvents"], attempts=b["inputAttempts"],
                         released=b["releaseSucceeded"], reason=b.get("reason"))
        if frame in FACTS[name]:
            event["facts"] = FACTS[name][frame]
        events.append(event)
    return {"run": name, "end": end-zero, "events": events}


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", choices=SOURCES)
    parser.add_argument("rollout", type=Path)
    parser.add_argument("diagnostics", type=Path)
    options = parser.parse_args()
    data = extract(options.name, options.rollout, options.diagnostics)
    print(json.dumps(data, ensure_ascii=False, indent=2))
