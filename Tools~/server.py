"""Local stdio MCP for executing temporary C# in an open Unity/Tuanjie editor."""

from __future__ import annotations

import argparse
import json
import math
import os
import sys
import time
import uuid
from pathlib import Path
from typing import Any


PROTOCOL = 2
MCP_VERSIONS = {"2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"}


def publish(path: Path, value: dict[str, Any]) -> None:
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False), encoding="utf-8")
    os.replace(temporary, path)


def tool_result(value: dict[str, Any], is_error: bool = False) -> dict[str, Any]:
    return {
        "isError": is_error,
        "content": [{"type": "text", "text": json.dumps(value, ensure_ascii=False)}],
    }


class LightMcp:
    def __init__(self, project: Path) -> None:
        self.project = project.resolve()
        self.state_dir = self.project / "Library" / "CodexLightMcp"

    def status(self) -> dict[str, Any]:
        try:
            value = json.loads((self.state_dir / "status.json").read_text(encoding="utf-8"))
            if value.get("protocol") != PROTOCOL:
                return {"ready": False, "reason": "Editor host version differs. Wait for the editor to reload."}
            if Path(value["project"]).resolve() != self.project:
                return {"ready": False, "reason": "Editor host is for a different project."}
            if not value.get("ready") or abs(time.time() * 1000 - value["heartbeat"]) > 10000:
                value.update(ready=False, reason="Editor host heartbeat is stale. Open or focus the editor.")
            return value
        except (OSError, ValueError, KeyError, TypeError):
            return {"ready": False, "reason": "Editor host status unavailable. Open the project and wait for compilation."}

    def execute(self, script: str, summary: str, timeout: float) -> dict[str, Any]:
        if not isinstance(script, str) or not script.strip():
            raise ValueError("script must contain C# editor statements.")
        if not isinstance(summary, str):
            raise ValueError("summary must be a string.")
        if not math.isfinite(timeout) or not 1 <= timeout <= 300:
            raise ValueError("timeout_seconds must be between 1 and 300.")
        state = self.status()
        if not state.get("ready"):
            raise RuntimeError(state["reason"])

        directory = self.state_dir / "Requests" / uuid.uuid4().hex
        directory.mkdir(parents=True)
        response_path = directory / "response.json"
        source = f"""// Generated temporarily by CodexLightMcp.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using CodexLightMcp.Editor;

namespace CodexLightMcp.Editor
{{
    public static class TemporaryScript
    {{
        public static void Run()
        {{
{script}
        }}
    }}
}}
"""
        (directory / "Request.cs").write_text(source, encoding="utf-8")
        deadline = time.monotonic() + timeout
        publish(directory / "request.json", {
            "summary": summary,
            "deadline": int((time.time() + timeout) * 1000),
        })

        try:
            while time.monotonic() < deadline:
                if response_path.exists():
                    response = json.loads(response_path.read_text(encoding="utf-8"))
                    return response
                time.sleep(0.1)
            raise TimeoutError(
                "Editor request timed out. Queued scripts will not start after expiry; "
                "a script already executing may have made changes. Check before retrying."
            )
        finally:
            if response_path.exists():
                # Only remove this invocation's temporary files, never project assets.
                try:
                    for file in directory.iterdir():
                        if file.is_file():
                            file.unlink()
                    directory.rmdir()
                except OSError:
                    pass
            else:
                (directory / "cancel").touch()


TOOLS = [
    {
        "name": "tuanjie_editor_status",
        "description": "Check the open Unity/Tuanjie editor connection and whether it is busy.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "tuanjie_execute_editor_script",
        "description": (
            "Compile temporary synchronous C# statements separately from the project and execute "
            "them on the open Unity/Tuanjie editor main thread. UnityEditor and UnityEngine are "
            "in scope. Use CodexLightMcpHost.Report(value) to return output. Use actual editor "
            "serialization APIs for Unity resources and observe the project's rules."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "script": {"type": "string", "description": "C# statements inside a static void Run() method."},
                "summary": {"type": "string", "description": "Purpose of the operation."},
                "timeout_seconds": {"type": "number", "minimum": 1, "maximum": 300, "default": 60},
            },
            "required": ["script"],
        },
    },
]


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--project", required=True)
    args = parser.parse_args()
    bridge = LightMcp(Path(args.project))
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")

    for line in sys.stdin:
        request_id = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            if "id" not in request:
                continue  # JSON-RPC notifications have no response.
            method = request.get("method")
            params = request.get("params") or {}
            if method == "initialize":
                version = params.get("protocolVersion")
                value = {
                    "protocolVersion": version if version in MCP_VERSIONS else "2025-11-25",
                    "capabilities": {"tools": {}},
                    "serverInfo": {"name": "light-unity-mcp", "version": "0.3.0"},
                }
            elif method == "ping":
                value = {}
            elif method == "tools/list":
                value = {"tools": TOOLS}
            elif method == "tools/call":
                name = params.get("name")
                arguments = params.get("arguments") or {}
                if name == "tuanjie_editor_status":
                    value = tool_result(bridge.status())
                elif name == "tuanjie_execute_editor_script":
                    try:
                        response = bridge.execute(
                            arguments.get("script", ""),
                            arguments.get("summary", "Codex temporary editor script"),
                            float(arguments.get("timeout_seconds", 60)),
                        )
                        value = tool_result(response, not response.get("ok"))
                    except (OSError, ValueError, RuntimeError, TimeoutError) as exc:
                        value = tool_result({"ok": False, "error": str(exc)}, True)
                else:
                    raise LookupError(f"Unknown tool: {name}")
            else:
                raise LookupError(f"Unknown method: {method}")
            message = {"jsonrpc": "2.0", "id": request_id, "result": value}
        except Exception as exc:
            message = {
                "jsonrpc": "2.0",
                "id": request_id,
                "error": {"code": -32601 if isinstance(exc, LookupError) else -32603, "message": str(exc)},
            }
        print(json.dumps(message, ensure_ascii=False), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
