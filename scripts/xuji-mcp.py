"""Codex stdio entry point. Switch native MCP servers without replaying operations."""
import json
from pathlib import Path
import re
import subprocess
import sys


ARTIFACTS = Path(__file__).resolve().parents[1] / "artifacts"


def selected():
    version = (ARTIFACTS / "studio.active").read_text(encoding="ascii").strip()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise ValueError("Invalid active package")
    path = ARTIFACTS / ("Creator-" + version) / "Xuji.Desktop.exe"
    if path.resolve(strict=True) != path:
        raise ValueError("Unexpected linked package")
    return path


def close(server):
    if server is not None:
        server.stdin.close()
        server.wait(timeout=10)
        server.stdout.close()


def exchange(server, payload):
    server.stdin.write(payload)
    server.stdin.flush()
    reply = server.stdout.readline()
    if not reply.endswith(b"\n"):
        raise EOFError("Incomplete native reply")
    return reply


def error(request, code, message):
    data = {"jsonrpc": "2.0", "id": request.get("id"),
            "error": {"code": code, "message": message}}
    sys.stdout.buffer.write(json.dumps(data).encode() + b"\n")


def serve():
    path = server = handshake = None
    try:
        # Xuji's native server is sequential: one response per request with
        # an id; notifications are ignored. Keep the server alive for async
        # operation IDs until the explicit release pointer changes.
        for line in sys.stdin.buffer:
            try:
                request = json.loads(line)
                if not isinstance(request, dict):
                    raise ValueError()
            except (ValueError, RecursionError):
                error({}, -32700, "Invalid JSON-RPC request.")
                continue
            if "id" not in request or str(request.get("method")).startswith("notifications/"):
                continue
            try:
                target = selected()
                if target != path or server is None or server.poll() is not None:
                    close(server)
                    server = None
                    path = target
                    server = subprocess.Popen([str(path), "--mcp"], cwd=path.parent,
                                              stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                              creationflags=subprocess.CREATE_NO_WINDOW)
                    if handshake is not None and request.get("method") != "initialize":
                        if "result" not in json.loads(exchange(server, handshake)):
                            raise EOFError("Native reinitialization failed")
                reply = exchange(server, line)
                if request.get("method") == "initialize" and "result" in json.loads(reply):
                    handshake = line
            except (OSError, ValueError, EOFError, subprocess.TimeoutExpired):
                # A write may have reached the desktop. Never replay it.
                path = None
                error(request, -32000, "Xuji monitor changed or unavailable; check live state before retrying.")
                continue
            sys.stdout.buffer.write(reply)
    finally:
        close(server)


if __name__ == "__main__":
    serve()
