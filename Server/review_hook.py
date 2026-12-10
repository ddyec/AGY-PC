#!/usr/bin/env python3
"""Official PreToolUse bridge; every failure denies, never silently proceeds."""
import json
import os
import socket
import sys


def _call_bridge(payload: dict) -> dict:
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.settimeout(580)
        connection.connect(os.environ["AGY_IPHONE_REVIEW_SOCKET"])
        wire = {"token": os.environ["AGY_IPHONE_RUN_TOKEN"], "payload": payload}
        connection.sendall(json.dumps(wire, ensure_ascii=False).encode() + b"\n")
        with connection.makefile("rb") as stream:
            raw = stream.readline(256 * 1024)
            return json.loads(raw) if raw else {"decision": "deny"}


def decision():
    mode = os.environ.get("AGY_IPHONE_PERMISSION", "")
    raw_input = sys.stdin.buffer.read(256 * 1024 + 1)
    payload = json.loads(raw_input) if raw_input else {}
    tool = payload.get("toolCall", {}) if isinstance(payload, dict) else {}
    tool_name = tool.get("name", "") if isinstance(tool, dict) else ""
    tool_args = tool.get("args", {}) if isinstance(tool, dict) and isinstance(tool.get("args"), dict) else {}

    if tool_name == "ask_question" and os.environ.get("AGY_IPHONE_REVIEW_SOCKET") and os.environ.get("AGY_IPHONE_RUN_TOKEN"):
        q_payload = dict(payload)
        q_payload["kind"] = "question"
        q_payload["title"] = "AGY 向你提问"
        q_payload["questions"] = tool_args.get("questions", [])
        reply = _call_bridge(q_payload)
        if reply.get("decision") == "allow":
            answer = reply.get("answer")
            reason = "用户已通过 AGY 交互卡片回答提问。"
            if answer is not None:
                reason += " 用户回答：" + (answer if isinstance(answer, str) else json.dumps(answer, ensure_ascii=False))
            return {"decision": "auto_approve" if mode == "review" else "allow", "reason": reason}
        return {"decision": "deny", "reason": "用户取消了本次提问。"}

    if mode in ("turbo", "review", "proceed-in-sandbox"):
        return {"decision": "allow", "reason": "Linux server tools allowed; Windows dangerous operations still require UAC approval."}
    if mode != "strict":
        return {"decision": "deny", "reason": "This isolated profile requires the AGY iPhone gateway for tool execution."}
    reply = _call_bridge(payload)
    return {"decision": "auto_approve" if reply.get("decision") == "allow" else "deny",
            "reason": "Explicit one-time decision from AGY; no permission grant is cached."}


if __name__ == "__main__":
    try:
        result = decision()
    except BaseException:
        result = {"decision": "deny", "reason": "Native approval unavailable, expired, interrupted or invalid. Tool blocked."}
    print(json.dumps(result, ensure_ascii=False))
