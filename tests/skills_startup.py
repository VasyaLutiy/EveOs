"""Run after cmd_runners/flight/Run-Senior.cmd --build-skills. Test isolated copies, never change the live policy."""
import json
import shutil
import subprocess
import tempfile
from pathlib import Path


root = Path(__file__).resolve().parents[1]
launcher = (root / "cmd_runners/pilot/Resume-Astra-Mouse.cmd").read_text(encoding="utf8")
exe = next(line.split("%PROJECT%\\", 1)[1].rstrip('"') for line in launcher.splitlines()
           if line.startswith('set "SKILLS=%PROJECT%'))
config = json.loads((root / "pilot-control/permissions.json").read_text(encoding="utf-8-sig"))
with tempfile.TemporaryDirectory() as tmp:
    path = Path(tmp) / exe
    path.parent.mkdir()
    shutil.copyfile(root / exe, path)
    policy = Path(tmp) / "pilot-control/permissions.json"
    policy.parent.mkdir()

    def invoke(payload=""):
        return subprocess.run([path, "--skills-mcp"], input=payload, encoding="utf8",
                              capture_output=True, timeout=8)

    for invalid, reason in [(None, "FileNotFoundException"), ("{", "ArgumentException"),
                            ("[]", "permissions_format"),
                            (json.dumps(dict(config, senior=["future_permission"])),
                             "permissions_unknown_or_duplicate_senior")]:
        if invalid is not None:
            policy.write_text(invalid, encoding="utf8")
        failed = invoke()
        assert failed.returncode == 1 and not failed.stdout, failed
        assert failed.stderr.strip() == "STOP / pilot-control/permissions.json / "+reason, failed
    policy.write_text(json.dumps(config), encoding="utf8")
    good = invoke('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}\n'
                  '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}\n')
    assert good.returncode == 0 and not good.stderr, good
    hello, catalog = [json.loads(line)["result"] for line in good.stdout.splitlines()]
    assert hello["serverInfo"]["name"] == "EveOS.Skills"
    assert isinstance(catalog["tools"], list)
    print("PASS: missing, malformed and incompatible policy handled; normal MCP startup", hello["serverInfo"])
