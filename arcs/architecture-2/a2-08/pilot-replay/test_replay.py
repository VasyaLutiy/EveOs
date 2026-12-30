"""Offline contract tests. No login, Codex process or wall-clock sleeps."""
from dataclasses import replace
import json
import tempfile
import unittest
from pathlib import Path

from pilot import Pilot
from replay import example, packet, read_frame, recording, replay, summary


SWITCH = {"op": "switch", "tactic": "B"}


class Timeline(unittest.TestCase):
    def setUp(self):
        self.frames = example()
        self.calls = []

    def play(self, events=(1,), delay=1600, turn=2400, ttl=4000, answer=SWITCH):
        def decide(data):
            self.calls.append(data)
            return answer, delay, turn
        return list(replay(self.frames, list(events), "A", "B", ttl, decide))

    def test_two_clocks_and_future_frame(self):
        row, = self.play(delay=1850)
        self.assertEqual((1850, 2400, 2050), (row["decisionMs"], row["turnMs"], row["ageMs"]))
        # Capture #3 happened before the reply but was not yet read.
        self.assertEqual((2, 4), (row["latestFrame"], row["nextFrame"]))
        self.assertEqual(1, len(self.calls[0]["samples"]))

    def test_pending_slot_until_full_turn_finishes(self):
        rows = self.play((1, 2, 3), delay=500)
        self.assertEqual([1, 3], [x["frame"] for x in self.calls])
        self.assertEqual("superseded", rows[1]["skipped"])
        self.assertEqual(600, self.calls[1]["ageMs"])
        self.assertEqual("A", self.calls[1]["plan"])  # even after a switch
        self.assertEqual(1, summary(rows)["skipped"])

    def test_lost_before_reply_and_stopped_after(self):
        row, = self.play((9,))
        self.assertEqual(("lost", "stopped"), (row["atReply"], row["atNextRead"]))

    def test_transient_loss_and_slot_reuse(self):
        for target, reason in [(None, "lost"), (2, "target_changed")]:
            self.frames[1] = replace(self.frames[1], target=target)
            row, = self.play(delay=2200)
            self.assertEqual(reason, row["atReply"])
            self.assertEqual(1, len(packet(self.frames, self.frames[2], "A")["samples"]))

    def test_expiry_includes_capture_and_queue(self):
        rows = self.play((1, 3), delay=100, turn=2800, ttl=900)
        self.assertEqual("candidate", rows[0]["atReply"])
        self.assertEqual("expired", rows[0]["atNextRead"])
        self.assertEqual("expired", rows[1]["skipped"])
        self.assertEqual(1, len(self.calls))
        self.assertEqual("expired", self.play(ttl=1700)[0]["atReply"])

    def test_stop_during_turn_discards_pending(self):
        rows = self.play((9, 10), delay=2200)
        self.assertEqual("stopped", rows[0]["atReply"])
        self.assertEqual("stopped", rows[1]["skipped"])
        self.assertEqual(1, len(self.calls))

    def test_end_is_not_inferred_contact(self):
        self.frames = self.frames[:2]
        row, = self.play()
        self.assertEqual("end_of_recording", row["atReply"])
        self.assertIsNone(row["nextReadyMs"])

    def test_decline_untrusted_answers_without_echo(self):
        for bad in (None, {"op": "stay", "tactic": "B"}, dict(SWITCH, extra=True),
                    dict(SWITCH, tactic="unknown"), {"op": "switch", "plan": "B"}):
            row, = self.play(answer=bad)
            self.assertEqual("invalid", row["atReply"])
            self.assertIsNone(row["decision"])
            self.assertEqual(0, summary([row])["valid"])

    def test_unknown_distance_and_event_order(self):
        self.frames[0].signals["distanceM"] = None
        self.assertEqual("distance_unknown", self.play()[0]["skipped"])
        self.assertEqual([], self.calls)
        for order in ((3, 1), (1, 1), (42,)):
            with self.assertRaises(ValueError):
                self.play(order)

    def test_numeric_export_and_upper_bound(self):
        event = dict(type="frame", n=5, atMs=2500, ageMs=100,
                     cards=[dict(active=True, name="secret")],
                     view=dict(target=32, issue=None, stop=None, atMost=["shield_pct"],
                               signals=dict(shield_pct=21, shield_time_left_s=7.2,
                                            target_distance_m=4200, extra=345,
                                            own_speed_mps="secret", weapon_active=True)))
        row = read_frame(event)
        data = packet([row], row, "A")
        self.assertNotIn("secret", json.dumps(data))
        self.assertNotIn("target", data)
        sample, = data["samples"]
        self.assertIsNone(sample["shieldPct"])
        self.assertEqual(21, sample["shieldMaxPct"])
        self.assertEqual(7.2, sample["shieldLeftSec"])
        self.assertEqual(4200, sample["distanceM"])
        self.assertIsNone(sample["ownMps"])
        self.assertIsNone(sample["weapon"])
        self.assertNotIn("extra", sample)
        event["cards"].append(dict(active=True))
        self.assertIsNone(read_frame(event).target)

    def test_no_second_fight_after_end(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "record"
            path.write_text('{"type":"end"}' + "\n" + '{"type":"frame"}', encoding="utf-8")
            self.assertEqual([], recording(path))


class IsolatedTransport(unittest.TestCase):
    def client(self, mode, messages):
        client = Pilot(mode, "A", "B")
        client.thread = "thread"
        client.schema = {}
        client.rpc = lambda *args: {"turn": {"id": "turn"}}
        client.send = lambda msg: None
        for msg in messages:
            client.inbox.put(msg)
        client.inbox.put(None)
        return client

    def test_reject_foreign_or_duplicate_call(self):
        params = dict(threadId="thread", turnId="turn", tool="record_decision", arguments=SWITCH)
        call = dict(id=1, method="item/tool/call", params=params)
        for messages in ([call, call], [dict(call, params=dict(params, tool="other"))],
                         [dict(call, params=dict(params, turnId="old"))]):
            with self.assertRaises(RuntimeError):
                self.client("tool", messages).decide({})
        with self.assertRaises(RuntimeError):
            self.client("json", [call]).decide({})

    def test_no_untrusted_text_on_invalid_json(self):
        item = dict(type="agentMessage", text="bad input")
        messages = [dict(method="item/completed", params=dict(threadId="thread", turnId="turn", item=item)),
                    dict(method="turn/completed", params=dict(threadId="thread",
                                                             turn=dict(id="turn", status="completed")))]
        answer, _, _ = self.client("json", messages).decide({})
        self.assertIsNone(answer)


if __name__ == "__main__":
    unittest.main()
