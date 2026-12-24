import json
import unittest

from demo import build, timeline
from recordings import HOME, HERE, SOURCES
from replay import Card, load, simulate


class StatusTests(unittest.TestCase):
    def test_demo_uses_current_snapshots(self):
        self.assertEqual((HERE / "demo.html").read_text(encoding="utf8"), build())
        self.assertEqual(timeline("roundtrip", 20)[-1][1], "uncertain")

    def test_success(self):
        s = simulate(load("roundtrip"))
        self.assertEqual((s["status"], s["origin"], s["reason"]), ("done", HOME, None))
        self.assertEqual(s["evidence"]["station"], 20)
        self.assertEqual(s["evidence"]["docked"], 21)
        self.assertEqual(s["owner"], "none")

    def test_t03_t18_click_is_not_dock(self):
        data = load("roundtrip")
        s = simulate(data, until=60000)
        self.assertEqual((s["status"], s["action"], s["outcome"]), ("running", "dock", "sent"))
        self.assertNotIn("docked", s["evidence"])
        self.assertEqual(s, simulate(data, until=60000))
        self.assertEqual(s["age_ms"] + 1000, simulate(data, until=61000)["age_ms"])
        self.assertNotIn("docked", simulate(data, until=82000)["evidence"])

    def test_t08_rejection_retains_observation(self):
        s = simulate(load("stale"))
        self.assertEqual((s["status"], s["reason"], s["outcome"]),
                         ("blocked", "stale_frame", "rejected"))
        self.assertEqual(s["evidence"]["selected"], 10)
        self.assertNotIn("arrival", s["evidence"])
        self.assertNotIn("docked", s["evidence"])

    def test_t09_every_lost_call(self):
        for name in SOURCES:
            data = load(name)
            for event in data["events"]:
                with self.subTest(name=name, call=event["call"]):
                    self.assertEqual(simulate(data, drop=event["call"])["status"], "uncertain")

    def test_t09_delayed_observation_keeps_original_time(self):
        data = load("roundtrip")
        self.assertNotIn("docked", simulate(data, until=86000, delay={21: 2000})["evidence"])
        self.assertEqual(simulate(data), simulate(data, delay={21: 2000}))
        self.assertEqual(simulate(data, delay={21: 8000})["status"], "uncertain")
        self.assertEqual(simulate(data, delay={19: 12000})["reason"], "event_gap")

    def test_t10_wrong_or_missing_evidence(self):
        for i, changes in [(1, {"ship": "Astero 318"}), (8, {"distance_m": 10000}),
                           (10, {"warping_to": "other"}), (15, {"selected": "other"}),
                           (20, {"station": "other"}), (21, {"ship": "Astero 318"})]:
            data = load("roundtrip")
            data["events"][i-1]["facts"].update(changes)
            self.assertEqual(simulate(data)["status"], "uncertain")
        for e in load("roundtrip")["events"]:
            if "facts" in e:
                data = load("roundtrip")
                data["events"][e["call"]-1].pop("facts")
                data["status"] = "done"
                self.assertEqual(simulate(data)["status"], "uncertain")

    def test_source_and_session(self):
        for call, change in [(21, {"run": "stale"}), (21, {"frame": 1}),
                             (18, {"source": 16}), (18, {"released": False}),
                             (18, {"sent": False}), (18, {"frame": None})]:
            data = load("roundtrip")
            data["events"][call-1].update(change)
            self.assertEqual(simulate(data)["status"], "uncertain")

    def test_possible_input_is_not_a_clean_rejection(self):
        for key in ("inputs", "attempts", "sent"):
            data = load("stale")
            data["events"][-1][key] = 1
            s = simulate(data)
            self.assertEqual((s["status"], s["outcome"]), ("uncertain", "unknown"))

    def test_duplicate_and_conflict(self):
        data = load("roundtrip")
        data["events"].insert(2, data["events"][1].copy())
        self.assertEqual(simulate(data), simulate(load("roundtrip")))
        data["events"][2]["frame"] = 44
        self.assertEqual(simulate(data)["reason"], "conflicting_duplicate")

    def test_rebuild_does_not_replay_input(self):
        data = load("roundtrip")
        card = Card("roundtrip")
        for event in data["events"][:18]:
            card.apply(event)
        card.finish()
        self.assertEqual(card.status, "uncertain")
        self.assertEqual(card.outcome, "sent")
        self.assertEqual(simulate(json.loads(json.dumps(data)))["status"], "done")

    def test_t15_text_only(self):
        for name in SOURCES:
            data = load(name)
            for e in data["events"]:
                self.assertFalse({"x", "y", "sessionId", "arguments", "content"} & e.keys())
                s = simulate(data, until=e["received"])
                self.assertEqual(s["owner"], "none")
                self.assertNotIn("DO_NOT_FORWARD", json.dumps(s))
            for word in ("data:image", "base64", "image_url", "call_id", "sessionId"):
                self.assertNotIn(word, json.dumps(data))
            data["events"][1]["raw"] = "DO_NOT_FORWARD"
            self.assertNotIn("DO_NOT_FORWARD", json.dumps(simulate(data)))


if __name__ == "__main__":
    unittest.main()
