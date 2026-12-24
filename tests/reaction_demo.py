"""Offline JSON-RPC loopback. A scripted reply has no LLM reasoning latency."""
import base64
import json
import os
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path


def check(ok, why):
    if not ok:
        raise ValueError(why)


def run(p, folder):
    serial = 0

    def rpc(method, **params):
        nonlocal serial
        serial += 1
        data = dict(jsonrpc="2.0", id=serial, method=method, params=params)
        p.stdin.write(json.dumps(data) + "\n")
        p.stdin.flush()
        line = p.stdout.readline()
        check(line, 'demo process closed')
        reply = json.loads(line)
        check(reply.get("id") == serial and "result" in reply, "RPC error " + line[:150])
        return reply["result"]

    def call(name="reaction_test", **args):
        r = rpc("tools/call", name=name, arguments=args)
        check(not r.get("isError"), str(r)[:300])
        return json.loads(r["content"][0]["text"]), r["content"][1:]

    rpc("initialize", protocolVersion="2025-06-18")
    tools = rpc("tools/list")["tools"]
    check(any(t["name"] == "reaction_test" for t in tools), "missing catalog entry")
    call("screenshot")
    for mode in ("numbers", "overview", "full"):
        data, images = call(action="start", mode=mode, count=100)
        for n in range(1, 101):
            check(data["sequence"] == n and data["inputEvents"] == 0 and "frameId" not in data, "packet")
            check(len(images) == int(mode != "numbers"), "images")
            if images:
                jpg = base64.b64decode(images[0]["data"], validate=True)
                check(jpg.startswith(b"\xff\xd8") and jpg.endswith(b"\xff\xd9"), "jpeg")
                pos = jpg.index(b"\xff\xc0")
                check((int.from_bytes(jpg[pos+7:pos+9],"big"), int.from_bytes(jpg[pos+5:pos+7],"big")) ==
                      ((544,146) if mode=="overview" else (1920,1008)), "image geometry")
            data, images = call(action="answer", sequence=n, ticket=data["ticket"],
                                decision="E" if n%2 else "unknown", mwd=bool(n%2))
        check(data["status"]=="complete" and data["usable"]==50 and data["answered"]==100
              and data["completeTelemetry"]==0, "completion")
        log = folder/"EveOS"/"Logs"/"Reaction"/(data["id"]+".jsonl")
        rows = [json.loads(line) for line in log.read_text(encoding="utf-8-sig").splitlines()]
        check(len(rows)==100 and all(r["inputEvents"]==0 and r["boundary"]=="mcp_stdout" and
              r["cycleMs"]>=r["ageMs"]>=r["responseMs"]>=0 and "ticket" not in r for r in rows), "log")
        for key in ("cycleMs","responseMs","ageMs"):
            xs=sorted(r[key] for r in rows)
            for stat,value in [("median",statistics.median(xs)),("p95",xs[94]),("max",xs[-1])]:
                check(abs(data[key][stat]-value)<1e-5,stat)
        print(mode, "100 scripted replies, ms", {k:round(v,3) for k,v in data["cycleMs"].items()},flush=True)


with tempfile.TemporaryDirectory() as root:
    with subprocess.Popen([sys.argv[1]], env=dict(os.environ,LOCALAPPDATA=root),
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8") as demo:
        try:
            run(demo,Path(root))
        finally:
            demo.stdin.close()
        check(demo.wait(timeout=10)==0, "demo exit")
