"""Opt-in Codex transport for replay only. No MCP, game access or action dispatch."""
import json
import os
from pathlib import Path
import queue
import subprocess
import tempfile
import threading
import time


MODEL = "gpt-6.3-astra"
ROLE = """Ты пилот в EVE Online. Это повтор дуэли на записи. Каждый совет независим,
предыдущие ответы не меняют ход боя. Старайся сохранить корабль и урон по противнику.
Фит и оружие противника неизвестны. Рефлекс управляет модулями. Условия манёвров
заданы до боя. Оцени дистанцию, её изменение, свою скорость, щит и модули.
samples идут от старых к новым. closingMps > 0 означает сближение. null — неизвестно.
shieldPct — показание, shieldMaxPct — верхняя граница, shieldLeftSec — прогноз.
Оставь текущий план при недостатке данных. Дай ровно одно из разрешённых решений."""
DISABLED = """apps plugins shell_tool unified_exec multi_agent multi_agent_v2 memories
external_agent_memory_import browser_use browser_use_external computer_use
image_generation view_image hooks""".split()


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


class Pilot:
    def __init__(self, mode, plan, alternative, brief=""):
        self.mode = mode
        self.plan = plan
        self.alternative = alternative
        self.brief = brief
        self.inbox = queue.Queue()
        self.seq = 0
        self.process = None

    def __enter__(self):
        start = time.monotonic()
        self.folder = tempfile.TemporaryDirectory()
        try:
            cli = Path(os.environ["LOCALAPPDATA"]) / "Programs/OpenAI/Codex/bin/codex.exe"
            cmd = [str(cli), "app-server", "--stdio", "--forced-login-method", "chatgpt"]
            for feature in DISABLED:
                cmd += ["--disable", feature]
            cmd += ["-c", "mcp_servers.node_repl={command='disabled',enabled=false}",
                    "-c", "web_search='disabled'", "-c", "project_doc_max_bytes=0"]
            env = os.environ.copy()
            for key in ("OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL", "OPENROUTER_API_KEY",
                        "WAVESPEED_API_KEY", "EVE_BRIDGE_KEY", "CODEX_THREAD_ID", "CODEX_SESSION_ID",
                        "CODEX_HOME"):
                env.pop(key, None)
            self.process = subprocess.Popen(
                cmd, cwd=self.folder.name, env=env, creationflags=subprocess.CREATE_NO_WINDOW,
                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                text=True, encoding="utf-8")
            self.reader = threading.Thread(target=self.receive, daemon=True)
            self.reader.start()
            self.connect()
            self.setup_ms = round(1000 * (time.monotonic() - start))
            return self
        except BaseException:
            self.__exit__(None, None, None)
            raise

    def __exit__(self, *_):
        if self.process:
            self.process.stdin.close()
            try:
                self.process.wait(timeout=4)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
            self.reader.join(timeout=2)
            self.process.stdout.close()
        self.folder.cleanup()

    def receive(self):
        try:
            for line in self.process.stdout:
                self.inbox.put(json.loads(line))
        finally:
            self.inbox.put(None)

    def send(self, obj):
        self.process.stdin.write(json.dumps(obj, allow_nan=False) + "\n")
        self.process.stdin.flush()

    def read(self, deadline):
        try:
            msg = self.inbox.get(timeout=max(0, deadline - time.monotonic()))
        except queue.Empty:
            raise TimeoutError("Codex did not finish in time") from None
        require(msg is not None, "Codex disconnected")
        require(msg.get("method") != "model/rerouted", "model changed")
        return msg

    def rpc(self, method, params):
        self.seq += 1
        self.send(dict(id=self.seq, method=method, params=params))
        end = time.monotonic() + 25
        while True:
            msg = self.read(end)
            if "id" in msg:
                require(msg["id"] == self.seq and "method" not in msg and "result" in msg,
                        "unexpected response to " + method)
                return msg["result"]

    def connect(self):
        init = self.rpc("initialize", dict(clientInfo=dict(name="eveos_replay", version="1.0.0"),
                                           capabilities=dict(experimentalApi=True)))
        require(init["userAgent"].split()[0].split("/")[-1] == "0.180.0", "untested CLI version")
        self.send({"method": "initialized"})
        account = self.rpc("account/read", {"refreshToken": False}).get("account") or {}
        require(account.get("type") == "chatgpt", "ChatGPT login required")
        models = self.rpc("model/list", dict(includeHidden=True, limit=200))["data"]
        require(any(m.get("model") == MODEL and any(
            e["reasoningEffort"] == "low" for e in m["supportedReasoningEfforts"])
                    for m in models), "model or effort unavailable")

        choices = [dict(op="stay", tactic=self.plan), dict(op="switch", tactic=self.alternative)]
        self.schema = dict(type="object", additionalProperties=False, required=["op", "tactic"],
                           properties=dict(op=dict(type="string", enum=["stay", "switch"]),
                                           tactic=dict(type="string", enum=[self.plan, self.alternative])))
        tools = []
        rules = "Верни только JSON по схеме. Инструментов нет."
        if self.mode == "tool":
            tools.append(dict(type="function", name="record_decision", inputSchema=self.schema,
                              description="Записать совет на стенде без исполнения."))
            rules = "Один раз вызови record_decision. После квитанции ответь ОК."
        reply = self.rpc("thread/start", dict(
            cwd=self.folder.name, model=MODEL, modelProvider="openai", serviceTier="priority",
            ephemeral=True, isolatedDynamicTools=True, allowProviderModelFallback=False,
            environments=[], sandbox="read-only", approvalPolicy="never", dynamicTools=tools,
            baseInstructions=ROLE + "\n" + self.brief + "\n" + json.dumps(choices),
            developerInstructions=rules))
        thread = reply["thread"]
        require(reply.get("isolatedDynamicTools") is True and thread.get("ephemeral") is True
                and not thread.get("turns") and not thread.get("parentThreadId")
                and not reply.get("instructionSources") and reply.get("modelProvider") == "openai"
                and reply.get("model") == MODEL and reply["sandbox"]["type"] == "readOnly"
                and reply["approvalPolicy"] == "never", "unexpected thread configuration")
        self.thread = thread["id"]

    def decide(self, payload):
        args = dict(threadId=self.thread, model=MODEL, effort="low", serviceTier="priority",
                    input=[dict(type="text", text=json.dumps(payload, allow_nan=False))])
        if self.mode == "json":
            args["outputSchema"] = self.schema
        start = time.monotonic()
        turn = self.rpc("turn/start", args)["turn"]["id"]
        answer = elapsed = None
        while True:
            msg = self.read(start + 35)
            method, p = msg.get("method"), msg.get("params", {})
            if "id" in msg:
                require(self.mode == "tool" and method == "item/tool/call" and elapsed is None
                        and p["threadId"] == self.thread and p["turnId"] == turn
                        and p["tool"] == "record_decision" and not p.get("namespace"),
                        "unexpected tool or duplicate decision")
                answer = p["arguments"]
                elapsed = time.monotonic() - start
                self.send(dict(id=msg["id"], result=dict(success=True, contentItems=[
                    dict(type="inputText", text="Записано.")])))
                continue
            if p.get("threadId") != self.thread:
                continue
            if method == "item/completed":
                item = p["item"]
                require(item["type"] in ("userMessage", "reasoning", "agentMessage", "dynamicToolCall"),
                        "unexpected Codex item")
                if (self.mode == "json" and item["type"] == "agentMessage"
                        and item.get("phase") != "commentary"):
                    require(p["turnId"] == turn and elapsed is None, "mismatched or duplicate answer")
                    try:
                        answer = json.loads(item["text"])
                    except json.JSONDecodeError:
                        answer = None
                    elapsed = time.monotonic() - start
            if method == "turn/completed":
                result = p["turn"]
                require(result["id"] == turn and result["status"] == "completed", "turn failed")
                require(elapsed is not None, "missing decision")
                return answer, round(1000 * elapsed), round(1000 * (time.monotonic() - start))
