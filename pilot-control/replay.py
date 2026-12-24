"""Replay only. No mouse, network, model or wall clock."""
import argparse
import json
from dataclasses import dataclass, field

from recordings import HERE, HOME, SHIP, SOURCES, STAR

ACTIONS = {"undock": "Undock", "menu": "Меню звезды", "warp": "Warp 0 м",
           "select": "Выбор станции", "dock": "Dock"}
# Ordered evidence. A sent command never by itself advances the confirmed stage.
STEPS = [
    ("origin", {"station": HOME, "ship": SHIP, "hangar": True}, "Astero 317 в исходном ангаре"),
    ("undock", None, None),
    ("space", {"space": True}, "Корабль в космосе"),
    ("menu", None, None),
    ("zero", {"star": STAR, "distance_m": 0}, "В меню звезды виден пункт 0 м"),
    ("warp", None, None),
    ("warping", {"warping_to": STAR}, "Начат варп к Simbeloud – Star"),
    ("select", None, None),
    ("near", {"near": STAR}, "Корабль у звезды, завершение варпа проверяется"),
    ("selected", {"selected": HOME}, "Выбрана исходная станция"),
    ("arrival", {"stopped_warp": True}, "Варп завершён у звезды, выбрана исходная станция"),
    ("dock", None, None),
    ("return", {"warping_to": HOME}, "Идёт варп к исходной станции"),
    ("station", {"station": HOME}, "Название станции совпало, проверяем ангар"),
    ("docked", {"hangar": True, "ship": SHIP}, "Astero 317 в ангаре исходной станции"),
]


@dataclass
class Card:
    run: str
    phase: int = 0
    frame: int = 0
    ordinal: int = 0
    at: int = -1
    observed: int | None = None
    fact: str = "Нет подтверждённых наблюдений"
    action: str | None = None
    outcome: str | None = None
    status: str = "running"
    reason: str | None = None
    evidence: dict = field(default_factory=dict)
    seen: dict = field(default_factory=dict)

    def stop(self, reason, status="uncertain"):
        self.reason, self.status = reason, status

    def apply(self, event):
        if self.status != "running":
            return
        first, last = SOURCES[self.run]
        call = event["call"]
        if event["run"] != self.run:
            return self.stop("foreign_run")
        if call in self.seen:
            if self.seen[call] != event:
                self.stop("conflicting_duplicate")
            return
        if call != first + len(self.seen) or call > last:
            return self.stop("event_gap")
        if event["ordinal"] <= self.ordinal or not self.at <= event["at"] <= event["received"]:
            return self.stop("invalid_order")
        self.seen[call] = event
        self.ordinal, self.at = event["ordinal"], event["at"]
        action = event.get("action")
        frame = event["frame"]
        if event["tool"] == "click":
            if action not in ACTIONS:
                return self.stop("unknown_action")
            self.action, self.outcome = action, "unknown"
            if event.get("released") is not True:
                return self.stop("release_unknown")
            if event["status"] == "rejected":
                if (event.get("sent") is False and event.get("inputs") == event.get("attempts") == 0
                        and frame is None and event.get("reason") == "stale_frame"):
                    self.outcome = "rejected"
                    return self.stop("stale_frame", "blocked")
                return self.stop("input_uncertain")
            if (event["status"] != "captured" or event.get("sent") is not True
                    or not event.get("inputs") or event.get("reason") is not None):
                return self.stop("input_uncertain")
            self.outcome = "sent"
            if event["source"] != self.frame or action != STEPS[self.phase][0]:
                return self.stop("unverified_action")
            self.phase += 1
        elif action or event["status"] != "observed":
            return self.stop("invalid_result")
        if event["tool"] == "get_window" and frame is None and not event.get("facts"):
            return
        if type(frame) is not int or frame <= self.frame:
            return self.stop("missing_or_old_frame")
        self.frame = frame
        facts = event.get("facts", {})
        if not facts:
            return
        # A crop can confirm multiple adjacent facts, but cannot skip a required action.
        used = set()
        while self.phase < len(STEPS):
            key, expected, label = STEPS[self.phase]
            if not expected or not expected.items() <= facts.items():
                break
            self.evidence[key] = frame
            self.observed, self.fact = self.at, label
            used.update(expected)
            self.phase += 1
        if used != facts.keys():
            return self.stop("unexpected_observation")

    def finish(self):
        if self.status != "running":
            return
        if self.phase != len(STEPS) or max(self.seen, default=0) != SOURCES[self.run][1]:
            return self.stop("missing_evidence")
        self.status = "done"

    def snapshot(self, now):
        return dict(run=self.run, mode="replay", owner="none", status=self.status,
                    reason=self.reason, origin=HOME if "origin" in self.evidence else None,
                    action=self.action, outcome=self.outcome, fact=self.fact,
                    age_ms=None if self.observed is None else now-self.observed,
                    evidence=dict(self.evidence))


def load(name):
    data = json.loads((HERE / (name + ".json")).read_text(encoding="utf8"))
    if data["run"] != name:
        raise ValueError("wrong_recording")
    return data


def simulate(data, *, drop=None, delay=None, until=None):
    """Virtual delivery clock. Out-of-order delivery deliberately fails closed."""
    card = Card(data["run"])
    delay = delay or {}
    if any(ms < 0 for ms in delay.values()):
        raise ValueError("negative_delay")
    end = data["end"]
    now = end if until is None else min(until, end)
    queue = sorted(((e["received"] + delay.get(e["call"], 0), e)
                    for e in data["events"] if e["call"] != drop), key=lambda x: x[0])
    for when, event in queue:
        if when > now:
            break
        card.apply(event)
    if now == end:
        card.finish()
    return card.snapshot(now)


def summary(s):
    parts = [s["status"], s["fact"]]
    if s["age_ms"] is not None:
        parts.append(f"наблюдению {s['age_ms']/1000:.1f} с")
    if s["action"]:
        result = {"sent": "ввод отправлен", "rejected": "ввод отклонён",
                  "unknown": "исход неизвестен"}[s["outcome"]]
        parts.append(ACTIONS[s["action"]] + " — " + result)
    if s["reason"]:
        parts.append(s["reason"])
    return " · ".join(parts)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description="EveOS · Статус по записи")
    cli.add_argument("run", nargs="?", choices=SOURCES)
    cli.add_argument("--at", type=float, help="секунды от начала записи")
    cli.add_argument("--drop", type=int, help="пропустить вызов по номеру")
    cli.add_argument("--delay", type=int, nargs=2, metavar=("CALL", "MS"))
    cli.add_argument("--json", action="store_true")
    args = cli.parse_args()
    if args.at is not None and args.at < 0 or args.delay and args.delay[1] < 0:
        cli.error("Время должно быть неотрицательным")
    cards = []
    for name in ([args.run] if args.run else SOURCES):
        recording = load(name)
        for call in (args.drop, args.delay[0] if args.delay else None):
            if call is not None and call not in {e["call"] for e in recording["events"]}:
                cli.error(f"В записи {name} нет вызова {call}")
        cards.append(simulate(recording, drop=args.drop,
                              delay=dict([args.delay]) if args.delay else None,
                              until=None if args.at is None else round(args.at*1000)))
    if args.json:
        print(json.dumps(cards, ensure_ascii=False, indent=2))
    else:
        for s in cards:
            print(s["run"], "·", summary(s))
