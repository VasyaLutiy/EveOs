"""Build the offline presentation from the same card snapshots as the CLI."""
import json
from recordings import HERE
from replay import ACTIONS, load, simulate


def timeline(name, drop=None):
    data = load(name)
    samples = []
    for at in [0, *(e["received"] for e in data["events"]), data["end"]]:
        s = simulate(data, drop=drop, until=at)
        samples.append([at, s["status"], s["reason"], s["fact"], s["age_ms"],
                        ACTIONS.get(s["action"]), s["outcome"], s["evidence"]])
    return samples


def build():
    cases = [timeline("roundtrip"), timeline("stale"), timeline("roundtrip", 20)]
    payload = json.dumps(cases, ensure_ascii=False).replace("<", r"\u003c")
    return (HERE / "demo.template.html").read_text(encoding="utf8").replace("/*DATA*/[]", payload)


if __name__ == "__main__":
    (HERE / "demo.html").write_text(build(), encoding="utf8")
