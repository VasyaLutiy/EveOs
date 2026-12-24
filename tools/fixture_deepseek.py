"""Synthetic MCP server for the DeepSeek launcher checks. No desktop access."""
import base64
import json
import struct
import sys
import zlib


def tile():
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 96, 96, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress((b"\0" + b"\x00\x00\xff" * 96) * 96)) + chunk(b"IEND", b""))


def main():
    for line in sys.stdin:
        q = json.loads(line)
        if "id" not in q:
            continue
        method = q.get("method")
        if method == "initialize":
            result = dict(protocolVersion=q["params"]["protocolVersion"], capabilities={"tools": {}},
                          serverInfo=dict(name="synthetic", version="1.0"))
        elif method == "tools/list":
            result = dict(tools=[dict(name="test_tile", description="Get the test image. No arguments.",
                                      annotations=dict(readOnlyHint=True, destructiveHint=False, openWorldHint=False),
                                      inputSchema={"type": "object", "properties": {}})])
        elif method == "tools/call" and q["params"]["name"] == "test_tile":
            result = dict(content=[dict(type="text",text="Reference P8"),
                                   dict(type="image",mimeType="image/png",data=base64.b64encode(tile()).decode())])
        else:
            result = {}
        print(json.dumps({"jsonrpc": "2.0", "id": q["id"], "result": result}), flush=True)


if __name__ == "__main__":
    main()
