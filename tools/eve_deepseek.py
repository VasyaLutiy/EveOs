"""Local Codex Responses bridge for the independent EveElite pilot."""
import datetime as dt
import getpass
import hmac
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile
import threading
import time
import tomllib
import uuid

PAID_PROXY_ENABLED = False
PROXY_DISABLED = "Paid WaveSpeed proxy disabled. Use the direct Codex launcher."

DEEPSEEK = "deepseek/deepseek-v4.1-flash-1214"
ASTRA = "openai/gpt-6.3-astra"
HAIKU = "anthropic/claude-haiku-5.5"
# WaveSpeed has returned both names for the same requested Astra route.
RESPONSE_MODELS = {
    ASTRA: {ASTRA, "gpt-6.3-astra", "sky-llm-2-6.3-astra"},
    DEEPSEEK: {DEEPSEEK, "deepseek-v4.1-flash-1214"},
    HAIKU: {HAIKU, "claude-haiku-5.5"},
}
MODEL = {"deepseek": DEEPSEEK, "astra": ASTRA, "haiku": HAIKU}[os.environ.get("WAVESPEED_MODE", "deepseek")]
LATEST_FRAME = MODEL == HAIKU and os.environ.get("EVEOS_LATEST_FRAME") == "1"
# Keep the provider ID stable so Codex can resume the same WaveSpeed pilot.
PROVIDER = "eve_deepseek"
NAMESPACES = ("mcp__eveos_mouse", "mcp__eveos_navigator")
REPO = Path(__file__).resolve().parents[1]
GESTURES = {"click", "hover", "drag", "scroll", "press_key", "shortcut", "type_bookmark"}
FRAME_GUIDANCE = (
    " This action consumes its source. Its returned image is for verification only. "
    "Before another gesture, request and inspect a new mcp__eveos_mouse__screenshot."
)
WINDOW_GUIDANCE = (
    " Negative desktop coordinates alone do not imply an off-screen window. "
    "Only when returning from chat for a new operator-requested game action, "
    "even if get_window reports active=true, use mcp__eveos_mouse__focus_game {} once "
    "instead of the initial screenshot. Verify active=true, cursor.insideClient=true "
    "and inspect the returned frame before input. On focus or geometry loss, stop "
    "and await a new operator request. Never automatically refocus or retry a gesture."
)


def chat_content(content):
    if isinstance(content, str):
        return content
    parts = []
    for block in content:
        if block["type"] in ("input_text", "output_text"):
            parts.append(dict(type="text", text=block["text"]))
        elif block["type"] == "input_image":
            image = {"url": block["image_url"]}
            if block.get("detail") in ("low", "high", "auto"):
                image["detail"] = block["detail"]
            parts.append(dict(type="image_url", image_url=image))
        else:
            raise ValueError("Unsupported Chat content. No request sent.")
    if all(p["type"] == "text" for p in parts):
        return "\n".join(p["text"] for p in parts)
    return parts


def chat_request(body):
    """Translate the restricted pilot history. Keep screenshots with their MCP result."""
    messages = []
    if body.get("instructions"):
        messages.append(dict(role="system", content=body["instructions"]))
    for item in body["input"]:
        if item.get("type") == "function_call":
            call = dict(type="function", id=item["call_id"],
                        function=dict(name=item["name"], arguments=item["arguments"]))
            if messages and messages[-1]["role"] == "assistant" and "tool_calls" not in messages[-1]:
                messages[-1]["tool_calls"] = [call]
            else:
                messages.append(dict(role="assistant", content=None, tool_calls=[call]))
        elif item.get("type") == "function_call_output":
            messages.append(dict(role="tool", tool_call_id=item["call_id"], content=chat_content(item["output"])))
        else:
            role = "system" if item["role"] == "developer" else item["role"]
            messages.append(dict(role=role, content=chat_content(item["content"])))
    request = dict(model=body["model"], messages=messages, stream=False)
    if body.get("tools"):
        request.update(tool_choice="auto", parallel_tool_calls=False,
                       tools=[dict(type="function", function={k: t[k] for k in ("name","description","parameters")})
                              for t in body["tools"]])
    return request


def chat_response(data):
    usage = data.get("usage") or {}
    result = dict(model=data.get("model"), status="incomplete", output=[], error=data.get("error"),
                  usage=dict(input_tokens=usage.get("prompt_tokens"), output_tokens=usage.get("completion_tokens"),
                             total_tokens=usage.get("total_tokens"), cost=usage.get("cost")))
    # Codex accepts missing details but requires their counter if the object is present.
    for source, target, counter in (("prompt_tokens_details", "input_tokens_details", "cached_tokens"),
                                    ("completion_tokens_details", "output_tokens_details", "reasoning_tokens")):
        details = usage.get(source) or {}
        if isinstance(details.get(counter), int):
            result["usage"][target] = {counter: details[counter]}
    choices = data.get("choices") or []
    if len(choices) != 1 or result["error"]:
        return result
    choice = choices[0]
    msg = choice.get("message") or {}
    calls = msg.get("tool_calls") or []
    finish = choice.get("finish_reason")
    if (msg.get("role") != "assistant" or finish != ("tool_calls" if calls else "stop")
            or msg.get("function_call") or msg.get("refusal")):
        result["incomplete_details"] = {"reason": finish}
        return result
    if msg.get("content"):
        result["output"].append(dict(type="message", role="assistant",
                                     content=[dict(type="output_text",text=msg["content"])]))
    for call in calls:
        if call.get("type") != "function" or not call.get("id"):
            return result
        fn = call["function"]
        result["output"].append(dict(type="function_call", name=fn["name"], arguments=fn["arguments"],
                                     call_id=call["id"], status="completed"))
    result["status"] = "completed"
    return result


def wave(body, key):
    if not PAID_PROXY_ENABLED:
        raise RuntimeError(PROXY_DISABLED)
    chat = body["model"] == HAIKU
    path = "/v1/chat/completions" if chat else "/v1/responses"
    request = chat_request(body) if chat else body
    conn = http.client.HTTPSConnection("llm.wavespeed.ai", timeout=150)
    try:
        conn.request("POST", path, json.dumps(request).encode(),
                     {"Authorization": "Bearer " + key, "Content-Type": "application/json"})
        r = conn.getresponse()
        data = r.read(8_000_000)
        if r.status != 200:
            raise ValueError(f"WaveSpeed HTTP {r.status}. Check access, credit and model compatibility.")
        reply = json.loads(data)
        return chat_response(reply) if chat else reply
    finally:
        conn.close()


def client_model():
    # Codex switches to deferred code-mode tools for the native GPT slug.
    # The bridge needs direct MCP namespaces and sends the full slug upstream.
    return "wavespeed/astra" if MODEL == ASTRA else MODEL


def annotate_result(output):
    """Label a completed gesture's verification frame, preserving Codex's original blocks."""
    if not isinstance(output, list) or not any(b.get("type") == "input_image" for b in output):
        return output
    for block in output:
        if block.get("type") != "input_text":
            continue
        try:
            meta = json.loads(block["text"])
        except (ValueError, KeyError, TypeError):
            continue
        if not isinstance(meta, dict) or meta.get("status") != "captured" or type(meta.get("frameId")) is not int:
            continue
        note = (f"EveOS bridge: frameId={meta['frameId']} is verification only. "
                "It cannot be a sourceFrameId. Inspect the result. If another gesture is required, "
                "first call mcp__eveos_mouse__screenshot and inspect its new frame. Never replay input.")
        return [*output, dict(type="input_text", text=note)]
    return output


def keep_latest_frame(history):
    """Trim only older mouse images in the outbound copy. A frame may have several regions."""
    mouse_calls = {i["call_id"] for i in history if i.get("type") == "function_call"
                   and i["name"].startswith("mcp__eveos_mouse__")}
    seen = False
    for item in reversed(history):
        if item.get("type") != "function_call_output" or item["call_id"] not in mouse_calls:
            continue
        blocks = item["output"]
        if not isinstance(blocks, list) or not any(b.get("type") == "input_image" for b in blocks):
            continue
        if seen:
            item["output"] = [b for b in blocks if b.get("type") != "input_image"] + [
                dict(type="input_text", text="[Earlier EveOS frame omitted. No longer usable for input.]")]
        seen = True


def prepare(body):
    if body.get("model") != client_model() or body.get("previous_response_id"):
        raise ValueError(f"Expected {client_model()} and a complete history.")
    tools, names, history = [], {}, []
    specs = list(body.get("tools", []))
    for item in body["input"]:
        if item["type"] == "additional_tools":
            specs.extend(item["tools"])
    for spec in specs:
        ns = spec.get("name")
        if spec.get("type") != "namespace" or ns not in NAMESPACES:
            continue
        for tool in spec.get("tools", []):
            if tool["type"] != "function":
                continue
            name = ns + "__" + tool["name"]
            if name not in names:
                names[name] = (ns, tool["name"])
                description = tool.get("description", "")
                if ns == "mcp__eveos_mouse" and tool["name"] in GESTURES:
                    description += FRAME_GUIDANCE
                    wait = tool["parameters"].get("properties", {}).get("waitAfterMs", {})
                    if "maximum" in wait:
                        description += f" waitAfterMs maximum: {wait['maximum']} ms."
                tools.append(dict(type="function", name=name, description=description,
                                  parameters=tool["parameters"], strict=False))
    # Attach the handoff rule to the tool used before choosing the first frame.
    # This also reaches resumed sessions without editing their history or profile.
    if "mcp__eveos_mouse__focus_game" in names:
        for tool in tools:
            if tool["name"] == "mcp__eveos_mouse__get_window":
                tool["description"] += WINDOW_GUIDANCE
    gestures = set()
    for item in body["input"]:
        kind = item["type"]
        if kind == "message":
            history.append(dict(role=item["role"], content=item["content"]))
        elif kind == "function_call":
            ns = item.get("namespace")
            if ns not in NAMESPACES:
                raise ValueError("Unexpected tool history in pilot session.")
            if ns == "mcp__eveos_mouse" and item["name"] in GESTURES:
                gestures.add(item["call_id"])
            history.append(dict(type=kind, name=ns+"__"+item["name"],
                                arguments=item["arguments"], call_id=item["call_id"]))
        elif kind == "function_call_output":
            output = item["output"]
            if item["call_id"] in gestures:
                output = annotate_result(output)
                gestures.remove(item["call_id"])
            history.append(dict(type=kind, call_id=item["call_id"], output=output))
        elif kind not in ("reasoning", "additional_tools"):
            raise ValueError("Unsupported history item. No request sent.")
    if LATEST_FRAME:
        keep_latest_frame(history)
    upstream = dict(model=MODEL, input=history, store=False, stream=False,
                    reasoning={"effort":"low"}, parallel_tool_calls=False)
    instructions = body.get("instructions") or ""
    if MODEL in (ASTRA, HAIKU):
        # Existing profiles can still include the original DeepSeek launch description.
        instructions += f"\nТекущая модель тестового сеанса через WaveSpeed — {MODEL}. Упоминания DeepSeek в профиле относятся к предыдущему запуску."
    if MODEL == HAIKU and "mcp__eveos_mouse__click" in names:
        instructions += (
            "\nТолько по поручению оператора. Если на свежем screenshot проверена цель и пункт "
            "Warp to Within (0 m) уже показывает запрошенную дистанцию 0 м, выбери саму строку "
            "левым кликом без hover и подменю. Не используй координаты из истории. "
            "Для hover запрещён operationId, для click он обязателен. Считай кадр израсходованным "
            "после любой попытки жеста, даже при ошибке аргументов. При отказе ввода остановись, "
            "сообщи причину и жди нового поручения. Не повторяй жест автоматически."
        )
    if instructions:
        upstream["instructions"] = instructions
    if tools:
        upstream.update(tools=tools, tool_choice="auto")
    return upstream, names


def response_meta(data):
    """Public protocol labels only. Never log response content or tool arguments."""
    def label(value):
        if value is None:
            return "missing"
        return value if isinstance(value, str) and re.fullmatch(r"[\w./:-]{1,100}", value, re.ASCII) else "invalid"
    details = data.get("incomplete_details")
    error = data.get("error")
    return dict(response_model=label(data.get("model")), status=label(data.get("status")),
                incomplete_reason=label(details.get("reason") if isinstance(details,dict) else None),
                error_code=label(error.get("code") if isinstance(error,dict) else None))


def events(data, names):
    meta = response_meta(data)
    if meta["response_model"] not in RESPONSE_MODELS[MODEL]:
        raise ValueError(f"Unexpected response model {meta['response_model']} (expected {MODEL}, status {meta['status']}). No action forwarded.")
    if data.get("status") != "completed" or data.get("error") or data.get("incomplete_details"):
        raise ValueError(f"Unexpected response status {meta['status']} (reason {meta['incomplete_reason']}, error {meta['error_code']}). No action forwarded.")
    items = []
    calls = 0
    for item in data.get("output", []):
        if item["type"] == "reasoning":
            continue
        if item["type"] == "function_call":
            if item.get("status","completed") != "completed":
                raise ValueError("Unexpected unfinished function call. No action forwarded.")
            calls += 1
            if calls > 1 or item.get("name") not in names:
                raise ValueError("Unknown or parallel tool calls. No action forwarded.")
            ns, name = names[item["name"]]
            if not isinstance(json.loads(item["arguments"]), dict):
                raise ValueError("Invalid arguments. No action forwarded.")
            items.append(dict(type="function_call", name=name, namespace=ns,
                              id="fc_"+uuid.uuid4().hex, call_id=item["call_id"],
                              arguments=item["arguments"], status="completed"))
        elif item["type"] == "message" and item.get("role") == "assistant":
            text = "".join(b.get("text", "") for b in item["content"] if b["type"] == "output_text")
            if text.strip():
                items.append(dict(type="message", role="assistant", id="msg_"+uuid.uuid4().hex,
                                  content=[dict(type="output_text",text=text,annotations=[])], status="completed"))
        else:
            raise ValueError("Unrecognized output. No action forwarded.")
    if not items:
        raise ValueError("Empty model response.")
    response = dict(id="resp_"+uuid.uuid4().hex, model=client_model(), object="response")
    result = [dict(type="response.created", response=dict(response, status="in_progress", output=[]))]
    for idx,item in enumerate(items):
        result.append(dict(type="response.output_item.done",output_index=idx,item=item))
    usage = data.get("usage") or {}
    if not all(isinstance(usage.get(k), int) for k in ("input_tokens","output_tokens","total_tokens")):
        usage = None
    result.append(dict(type="response.completed", response=dict(response, status="completed",
                                                               output=items,usage=usage)))
    return "".join("event: "+r["type"]+"\ndata: "+json.dumps(r)+"\n\n" for r in result).encode()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, code, mime, data):
        self.send_response(code)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_POST(self):
        if self.path != "/v1/responses":
            return self.send_error(404)
        if not hmac.compare_digest(self.headers.get("Authorization",""), "Bearer "+self.server.token):
            return self.send_error(401)
        try:
            length = int(self.headers.get("Content-Length", 0))
            if not 0 < length <= 128*1024*1024:
                return self.send_error(413)
            body, names = prepare(json.loads(self.rfile.read(length)))
            started = time.monotonic()
            data = self.server.forward(body)
            u = data.get("usage") or {}
            record = dict(utc=dt.datetime.now(dt.timezone.utc).isoformat(), seconds=round(time.monotonic()-started,3),
                          input=u.get("input_tokens"), cached=(u.get("input_tokens_details") or {}).get("cached_tokens"),
                          model=MODEL, output=u.get("output_tokens"), usd=u.get("cost"), tools=len(names),
                          vision="latest" if LATEST_FRAME else "full",
                          reasoning=(u.get("output_tokens_details") or {}).get("reasoning_tokens"),
                          images=sum(1 for item in body["input"] for b in (item.get("output") or item.get("content") or [])
                                     if isinstance(b,dict) and b.get("type") == "input_image"))
            record.update(response_meta(data))
            record["accepted"] = False
            try:
                encoded = events(data, names)
                record["accepted"] = True
            finally:
                self.server.record(record)
        except Exception as exc:
            message = str(exc) if type(exc) is ValueError else type(exc).__name__
            if not message.startswith(("WaveSpeed HTTP", "Unexpected", "Unsupported", "Unknown or", "Empty model")):
                message = "WaveSpeed bridge: " + type(exc).__name__
            return self.reply(400, "application/json", json.dumps({"error":{"message":message,"type":"invalid_request_error"}}).encode())
        self.reply(200, "text/event-stream", encoded)


class Bridge(ThreadingHTTPServer):
    def __init__(self, forward, record):
        super().__init__(("127.0.0.1", 0), Handler)
        self.forward = forward
        self.record = record
        self.token = secrets.token_hex(32)

    def __enter__(self):
        self.thread = threading.Thread(target=self.serve_forever, daemon=True)
        self.thread.start()
        return self

    def __exit__(self, *args):
        self.shutdown()
        self.thread.join()
        self.server_close()


def codex_env(home, bridge):
    env = os.environ.copy()
    for name in list(env):
        if name.upper().startswith(("WAVESPEED_", "OPENAI_", "OPENROUTER_", "CODEX_", "EVEOS_THREAD")):
            env.pop(name)
    env.update(CODEX_HOME=str(home), EVE_BRIDGE_KEY=bridge.token, NO_PROXY="127.0.0.1,localhost")
    return env


def options(bridge, mcp):
    prefix = f"model_providers.{PROVIDER}."
    values = [f"model='{client_model()}'", f"model_provider='{PROVIDER}'",
              prefix+"name='EveOS WaveSpeed'", prefix+f"base_url='http://127.0.0.1:{bridge.server_port}/v1'",
              prefix+"env_key='EVE_BRIDGE_KEY'", prefix+"wire_api='responses'",
              prefix+"supports_websockets=false", prefix+"request_max_retries=0", prefix+"stream_max_retries=0",
              prefix+"stream_idle_timeout_ms=180000", "model_reasoning_effort='low'",
              "features.incremental_tools=false", "features.shell_tool=false", "web_search='disabled'",
              "analytics.enabled=false", *mcp]
    return [arg for value in values for arg in ("-c",value)]


def settings():
    return [os.environ[k] for k in ("MCP_CMD","MCP_ARGS","NAV_CMD","NAV_ARGS")] + [
        "mcp_servers.eveos_mouse.tool_timeout_sec=45"]


def register_servers(home, config):
    """Codex can persist individual tool decisions only for servers present on disk."""
    path = home / "config.toml"
    original = path.read_bytes() if path.exists() else b""
    text = original.decode("utf-8-sig")
    registered = tomllib.loads(text).get("mcp_servers", {})
    wanted = tomllib.loads("\n".join(config))["mcp_servers"]
    additions = []
    overrides = []
    for server, values in wanted.items():
        if "mcp__"+server not in NAMESPACES or set(values) - {"command","args","tool_timeout_sec"}:
            raise ValueError("Unexpected pilot server setting")
        if server in registered:
            # Keep the user's persistent tool choices. Use launch flags for e.g. --debug.
            for key,value in values.items():
                if registered[server].get(key) != value:
                    overrides.append(f"mcp_servers.{server}.{key}="+json.dumps(value, ensure_ascii=False))
            continue
        additions.append(f"\n[mcp_servers.{server}]")
        additions.extend(f"{k} = "+json.dumps(v, ensure_ascii=False) for k,v in values.items())
    if additions:
        suffix = "\n".join(additions)+"\n"
        tomllib.loads(text+suffix)
        with tempfile.NamedTemporaryFile(dir=home, delete=False) as temp:
            temp.write(original+suffix.encode("utf-8"))
        staged = Path(temp.name)
        try:
            if (path.read_bytes() if path.exists() else b"") != original:
                raise SystemExit("Codex config was edited while starting. Launch again.")
            staged.replace(path)
        finally:
            staged.unlink(missing_ok=True)
    return overrides


def previous_session(home, root):
    for path in sorted((home/"sessions").glob("*/*/*/rollout-*.jsonl"), key=lambda p:p.stat().st_mtime, reverse=True):
        try:
            with path.open("rb") as f:
                info = json.loads(f.readline())["payload"]
            if info.get("model_provider") == PROVIDER and Path(info["cwd"]).resolve() == root:
                return str(uuid.UUID(info["id"]))
        except (ValueError, KeyError, OSError):
            continue
    return None


def check(cli, root, config):
    """Collect tool definitions locally. No calls to MCP tools."""
    seen = {}
    def inspect(body):
        seen.update((t["name"], t["description"]) for t in body.get("tools", []))
        return dict(model=MODEL, status="completed", output=[dict(type="message", role="assistant",
                    content=[dict(type="output_text",text="OK")])])
    with tempfile.TemporaryDirectory() as tmp, Bridge(inspect, lambda row: None) as bridge:
        config = register_servers(Path(tmp), config)
        result = subprocess.run([cli, "exec","--ephemeral","--skip-git-repo-check","--sandbox","read-only",
                                 *options(bridge,config), "Local tool catalog check only."],
                                cwd=root, env=codex_env(tmp,bridge), capture_output=True, timeout=60)
        if result.returncode:
            print(result.stderr.decode(errors="replace")[-800:].replace(bridge.token,"[local key]"))
            return 1
    for ns in NAMESPACES:
        print(ns, sorted(n[len(ns)+2:] for n in seen if n.startswith(ns+"__")))
    if not {"mcp__eveos_mouse__screenshot","mcp__eveos_mouse__focus_game",
            "mcp__eveos_mouse__get_window","mcp__eveos_navigator__navigator"}.issubset(seen):
        print("Missing MCP tools. Check versions and startup permissions.")
        return 1
    if WINDOW_GUIDANCE not in seen["mcp__eveos_mouse__get_window"]:
        print("Missing focus instructions for get_window.")
        return 1
    print(MODEL, "config OK. Local check only, no game input or inference.")
    return 0


def main():
    if not PAID_PROXY_ENABLED:
        raise SystemExit(PROXY_DISABLED)
    cli = os.environ["CLI"]
    root = Path(os.environ.get("EVEOS_ROOT") or Path.home()/"EveElite").resolve(strict=True)
    config = settings()
    if os.environ.get("CHECK_ONLY"):
        return check(cli,root,config)
    base = Path(os.environ["LOCALAPPDATA"])/"EveOS"/"DeepSeek"
    home = base/"codex"
    home.mkdir(parents=True,exist_ok=True)
    config = register_servers(home, config)
    instructions = home/"AGENTS.md"
    if not instructions.exists():
        instructions.write_text((REPO/"AGENTS.md").read_text(encoding="utf-8").replace("(MCP.md#",f"({(REPO/'MCP.md').as_uri()}#") +
            "\nТы Младшая Астра (Astra Light), тестовый сеанс через WaveSpeed. Отвечай по-русски. "
            "Дождись задания оператора. Не запускай действия в игре при старте. Сначала проверь get_window. "
            "После focus_game проверь active, cursor.insideClient и кадр. Каждый жест требует свежего источника. "
            "При остановке, отмене, смене геометрии или потере фокуса прекрати ввод и сообщи причину. "
            "Не повторяй неясный результат. Вызывай один инструмент за раз.\n", encoding="utf-8")
    log = base/"usage.jsonl"
    def record(row):
        with log.open("a",encoding="utf-8") as f:
            f.write(json.dumps(row)+"\n")
    sid = None if os.environ.get("EVEOS_NEW_PILOT") == "1" else previous_session(home, root)
    print(MODEL, "via WaveSpeed. Paid API. Mouse images:", "latest frame only" if LATEST_FRAME else "full history")
    print("Workspace:", root, "\nSession:",sid or "new", "\nUsage:", log)
    key = os.environ.pop("WAVESPEED_API_KEY","").strip() or getpass.getpass("WaveSpeed API key (hidden): ").strip()
    if not key:
        raise SystemExit("No key provided.")
    with Bridge(lambda body: wave(body,key),record) as proxy:
        cmd = [cli] + (["resume"] if sid else []) + ["--cd",str(root),"--sandbox","read-only",*options(proxy,config)]
        if sid:
            cmd.append(sid)
        return subprocess.run(cmd,env=codex_env(home,proxy),cwd=root).returncode


if __name__ == "__main__":
    sys.exit(main())
