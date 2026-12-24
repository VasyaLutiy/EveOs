"""Local Codex/MCP round trip. Optional --live uses only synthetic data over WaveSpeed."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import tomllib
import unittest
from unittest.mock import patch
import uuid

from eve_deepseek import (ASTRA, DEEPSEEK, HAIKU, Bridge, MODEL, PROVIDER, chat_request, chat_response,
                          client_model, codex_env, events, options, prepare,
                          previous_session, register_servers, wave)

CLI = Path(os.environ["LOCALAPPDATA"])/"Programs/OpenAI/Codex/bin/codex.exe"
TILE = Path(__file__).with_name("fixture_deepseek.py").resolve()
NAME = "mcp__eveos_mouse__test_tile"
PROMPT = "Call test_tile exactly once, then respond with only the reference and the color in English."


def test_cli(key=None):
    records = []
    def forward(body):
        assert body["model"] == MODEL
        if len(records) >= 2 or [t["name"] for t in body.get("tools",[])] != [NAME]:
            raise AssertionError("Unexpected tools or step count")
        history = [i for i in body["input"] if i.get("type") in ("function_call", "function_call_output")]
        if records:
            assert len(history)==2 and history[0]["name"]==NAME
            assert history[0]["call_id"]==history[1]["call_id"]
            assert "P8" in str(history[1]) and "data:image/" in str(history[1])
        if key:
            # Exclude all machine-specific instructions and context from the synthetic test.
            fixture = dict(model=MODEL, store=False, stream=False, tools=body["tools"], tool_choice="auto",
                           parallel_tool_calls=False, reasoning={"effort":"low"},
                           input=[dict(role="user", content=PROMPT), *history])
            reply = wave(fixture,key)
            print("WaveSpeed",reply.get("model"),reply.get("status"),
                  [i["type"] for i in reply.get("output",[])],(reply.get("usage") or {}).get("cost"))
            return reply
        if not records:
            item = dict(type="function_call",name=NAME,call_id="call_1",arguments="{}")
        else:
            item = dict(type="message",role="assistant",content=[dict(type="output_text",text="P8 BLUE")])
        return dict(model=MODEL,status="completed",output=[item],
                    usage=dict(input_tokens=22,output_tokens=2,total_tokens=24,
                               input_tokens_details={"cached_tokens":0},output_tokens_details={"reasoning_tokens":0}))

    with tempfile.TemporaryDirectory() as tmp, Bridge(forward,records.append) as proxy:
        work = Path(tmp)/"work"
        home = Path(tmp)/"home"
        work.mkdir()
        home.mkdir()
        cfg = [f"mcp_servers.eveos_mouse.command='{sys.executable}'",
               f"mcp_servers.eveos_mouse.args=['-I','-B','{TILE}']"]
        cfg = register_servers(home, cfg)
        assert not cfg
        cmd = [CLI, "exec", "--skip-git-repo-check","--sandbox","read-only",*options(proxy,cfg),PROMPT]
        env = codex_env(home,proxy)
        result = subprocess.run(cmd, env=env,cwd=work,capture_output=True,timeout=120)
        out = result.stdout.decode(errors="replace").upper()
        print("Codex", result.returncode, "tools/images", [(r["tools"],r["images"]) for r in records])
        if result.returncode or len(records)!=2 or "P8" not in out or "BLUE" not in out:
            print(result.stderr.decode(errors="replace")[-1100:].replace(proxy.token,"[local key]"))
            raise AssertionError("Expected P8 BLUE")
        assert records[1]["images"]==1
        sid = previous_session(home,work.resolve())
        assert sid, "Isolated session not found"
        print("PASS. Codex -> local bridge -> synthetic MCP -> image -> P8 BLUE")
        if key:
            return
        switched = ASTRA if MODEL == DEEPSEEK else DEEPSEEK
        def continued(body):
            assert body["model"] == switched
            assert [t["name"] for t in body["tools"]] == [NAME]
            assert any(i.get("role")=="assistant" and "P8 BLUE" in str(i) for i in body["input"])
            return dict(model=switched,status="completed",output=[dict(type="message",role="assistant",
                        content=[dict(type="output_text",text="RESUMED")])])
        with patch("eve_deepseek.MODEL",switched), Bridge(continued,records.append) as second:
            cmd = [CLI, "exec","--skip-git-repo-check","--sandbox","read-only",*options(second,cfg),
                   "resume",sid,"Confirm the previous result."]
            resumed = subprocess.run(cmd,env=codex_env(home,second),cwd=work,capture_output=True,timeout=40)
            if resumed.returncode or b"RESUMED" not in resumed.stdout:
                print(resumed.stderr.decode(errors="replace")[-800:].replace(second.token,"[local key]"))
                raise AssertionError("Resume failed")
            assert records[-1]["model"] == switched
            print("PASS. Resume on a new loopback port with", switched)


class BridgeTests(unittest.TestCase):
    def test_haiku_chat_frames_and_usage(self):
        schema = dict(type="function", name=NAME, description="fixture", parameters={"type":"object"})
        image = "data:image/png;base64,AABB"
        req = chat_request(dict(model=HAIKU,tools=[schema],instructions="pilot",
            input=[dict(role="developer",content=[dict(type="input_text",text="rules")]),
                   dict(role="user",content=PROMPT),
                   dict(role="assistant",content=[dict(type="output_text",text="checking")]),
                   dict(type="function_call",call_id="c1",name=NAME,arguments="{}"),
                   dict(type="function_call_output", call_id="c1", output=[
                       dict(type="input_text",text="P8"),dict(type="input_image",image_url=image)])]))
        self.assertEqual([m["role"] for m in req["messages"]],["system","system","user","assistant","tool"])
        self.assertEqual(req["messages"][3]["tool_calls"][0]["id"],req["messages"][4]["tool_call_id"])
        self.assertEqual(req["messages"][4]["content"][1]["image_url"]["url"],image)
        self.assertFalse(req["parallel_tool_calls"])
        choice = dict(finish_reason="tool_calls",message=req["messages"][3])
        reply = dict(model=HAIKU, choices=[choice],usage=dict(prompt_tokens=385,completion_tokens=17,
                     total_tokens=402,cost=0.000047,prompt_tokens_details=dict(cached_tokens=0)))
        data = chat_response(reply)
        self.assertNotIn("output_tokens_details",data["usage"])
        self.assertEqual(data["usage"]["input_tokens"],385)
        self.assertEqual(data["usage"]["cost"],0.000047)
        names = {NAME: ("mcp__eveos_mouse","test_tile")}
        with patch("eve_deepseek.MODEL",HAIKU):
            self.assertIn(b'"call_id": "c1"',events(data,names))
            for invalid in (dict(reply,choices=[dict(choice,finish_reason="length")]),
                            dict(reply,choices=[choice,choice]),dict(reply,model=ASTRA),
                            dict(reply,error={"code":"failed"})):
                with self.assertRaises(ValueError):
                    events(chat_response(invalid),names)

    def test_station_selection_frame_is_verification_only(self):
        schema = dict(type="function", name="click", parameters={
            "properties":{"waitAfterMs":{"maximum":3000}}})
        spec = dict(type="namespace", name="mcp__eveos_mouse", tools=[schema])
        call = dict(type="function_call", namespace=spec["name"], name="click",
                    call_id="pick", arguments='{"sourceFrameId":9}')
        blocks = [dict(type="input_text",text="Wall time: 1.28 seconds"),
                  dict(type="input_text",text='{"status":"captured","frameId":10}'),
                  dict(type="input_image",image_url="selected"),
                  dict(type="input_image",image_url="overview")]
        result = dict(type="function_call_output", call_id="pick", output=blocks)
        req = dict(model=client_model(), tools=[spec], input=[call,result])
        before = json.dumps(req)
        for _ in range(2):
            body,_ = prepare(req)
            self.assertEqual(len(body["input"]),2)
            self.assertEqual(body["input"][0]["arguments"],call["arguments"])
            annotated = body["input"][1]["output"]
            self.assertEqual(annotated[:-1],blocks)
            self.assertIn("frameId=10 is verification only",annotated[-1]["text"])
            self.assertIn("mcp__eveos_mouse__screenshot",annotated[-1]["text"])
            self.assertIn("3000 ms",body["tools"][0]["description"])
            self.assertEqual(json.dumps(req),before)
        for other in (dict(call,name="screenshot"),dict(call,name="focus_game"),
                      dict(call,call_id="other"),dict(call,namespace="mcp__eveos_navigator")):
            self.assertEqual(prepare(dict(req,input=[other,result]))[0]["input"][1],result)
        rejected = dict(result,output=[dict(type="input_text",text='{"status":"rejected","reason":"stale_frame"}')])
        self.assertEqual(prepare(dict(req,input=[call,rejected]))[0]["input"][1],rejected)

    def test_wavespeed_astra_response_names(self):
        name = "mcp__eveos_mouse__get_window"
        names = {name: ("mcp__eveos_mouse","get_window")}
        call = dict(type="function_call", status="completed", name=name, call_id="call_1", arguments="{}")
        reply = dict(model="sky-llm-2-6.3-astra", status="completed", output=[call])
        with patch("eve_deepseek.MODEL", ASTRA):
            for model in (ASTRA, "gpt-6.3-astra", reply["model"]):
                stream = events(dict(reply,model=model),names)
                self.assertIn(b'"name": "get_window"', stream)
                self.assertIn(b'"model": "wavespeed/astra"', stream)
            for invalid in (dict(reply,model=DEEPSEEK),dict(reply,model=reply["model"]+"-other"),
                            dict(reply,status="incomplete",incomplete_details={"reason":"max_output_tokens"}),
                            dict(reply,error={"code":"failed"}),dict(reply,output=[dict(call,status="in_progress")]),
                            dict(reply,output=[call,call])):
                with self.assertRaises(ValueError):
                    events(invalid,names)
        with patch("eve_deepseek.MODEL", DEEPSEEK), self.assertRaisesRegex(ValueError,"Unexpected response model"):
            events(reply,names)

    def test_window_guidance_on_resume(self):
        window = dict(type="function", name="get_window", description="Window.", parameters={})
        spec = dict(type="namespace", name="mcp__eveos_mouse", tools=[window])
        old = dict(type="function_call", namespace=spec["name"], name="screenshot",
                   call_id="call_1", arguments="{}")
        result = dict(type="function_call_output", call_id="call_1", output="wrong_foreground_client")
        req = dict(model=client_model(), tools=[spec], input=[old, result])
        self.assertEqual(prepare(req)[0]["tools"][0]["description"], "Window.")
        focus = dict(window, name="focus_game")
        req["input"].append(dict(type="additional_tools", tools=[dict(spec, tools=[focus])]))
        for _ in range(2):
            body, _ = prepare(req)
            description = body["tools"][0]["description"]
            self.assertTrue(description.startswith("Window."))
            self.assertEqual(description.count("mcp__eveos_mouse__focus_game"), 1)
            self.assertIn("even if get_window reports active=true", description)
            self.assertIn("Never automatically refocus", description)
            self.assertEqual(len(body["input"]), 2)
            self.assertEqual(body["input"][0]["name"], "mcp__eveos_mouse__screenshot")
            self.assertEqual(body["input"][1], result)
        self.assertEqual(window["description"], "Window.")

    def test_mcp_registration_preserves_tool_decisions(self):
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            path = home / "config.toml"
            path.write_bytes(b'[windows]\r\nsandbox = "unelevated"\r\n')
            mouse = "mcp_servers.eveos_mouse."
            args = [mouse+"command='C:\\test path\\Mouse.exe'", mouse+"args=['--mouse','--debug']"]
            self.assertEqual(register_servers(home,args), [])
            with path.open("a",encoding="utf-8") as f:
                f.write('\n[mcp_servers.eveos_mouse.tools.click]\napproval_mode = "prompt"\n')
            before = path.read_bytes()
            self.assertEqual(register_servers(home,args), [])
            self.assertEqual(register_servers(home,[args[0],mouse+"args=['--mouse']"]),
                             [mouse+'args=["--mouse"]'])
            self.assertEqual(before,path.read_bytes())
            nav = "mcp_servers.eveos_navigator.command='Navigator.exe'"
            self.assertEqual(register_servers(home,args+[nav]), [])
            data = tomllib.loads(path.read_text(encoding="utf-8"))
            self.assertEqual(data["windows"]["sandbox"],"unelevated")
            self.assertEqual(data["mcp_servers"]["eveos_mouse"]["tools"],{"click":{"approval_mode":"prompt"}})
            self.assertNotIn("tools", data["mcp_servers"]["eveos_navigator"])

    def test_env(self):
        with patch.dict(os.environ, {"WAVESPEED_API_KEY":"dummy","OPENAI_API_KEY":"dummy"}):
            with Bridge(None,None) as proxy:
                env = codex_env("home", proxy)
                self.assertNotIn("WAVESPEED_API_KEY",env)
                self.assertNotIn("OPENAI_API_KEY",env)

    def test_roundtrip(self):
        test_cli()

    def test_allowlist(self):
        schema = {"type":"function","name":"test_tile","parameters":{"type":"object"}}
        spec = dict(name="mcp__eveos_mouse",type="namespace",tools=[schema])
        req = dict(model=client_model(),input=[],tools=[schema,spec,dict(spec,name="other")])
        body,names = prepare(req)
        self.assertEqual(list(names), [NAME])
        self.assertEqual(len(body["tools"]),1)
        call = dict(type="function_call",name=NAME,call_id="call_",arguments="{}")
        for items in ([call,call],[dict(call,name="exec_command")]):
            with self.assertRaises(ValueError):
                events(dict(model=MODEL,status="completed",output=items),names)

    def test_private_home(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            folder = root/"sessions/2026/12/20"
            folder.mkdir(parents=True)
            path = folder/"rollout-1.jsonl"
            info = dict(id=str(uuid.uuid4()),cwd=str(root),model_provider="openai")
            path.write_text(json.dumps(dict(payload=info)))
            self.assertIsNone(previous_session(root,root.resolve()))
            info.update(model_provider=PROVIDER)
            path.write_text(json.dumps(dict(payload=info)))
            self.assertEqual(previous_session(root,root.resolve()),info["id"])


if __name__ == "__main__":
    if "--live" in sys.argv:
        test_cli(os.environ["WAVESPEED_API_KEY"])
    else:
        unittest.main()
