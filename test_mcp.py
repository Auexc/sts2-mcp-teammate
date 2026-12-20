"""Smoke test for the live Sts2McpTeammate native Streamable HTTP MCP server."""
import argparse
import json
import urllib.request
import urllib.error

BASE = "http://127.0.0.1:15529"


def post_mcp(payload: dict, session_id: str | None = None):
    data = json.dumps(payload).encode("utf-8")
    headers = {
        "Content-Type": "application/json",
        "Accept": "application/json, text/event-stream",
    }
    if session_id:
        headers["Mcp-Session-Id"] = session_id
    req = urllib.request.Request(f"{BASE}/mcp", data=data, headers=headers, method="POST")
    with urllib.request.urlopen(req, timeout=10) as resp:
        body = resp.read().decode("utf-8")
        return resp.status, dict(resp.headers), json.loads(body) if body else None


def main(check_only=False):
    print(f"[1] GET {BASE}/health")
    with urllib.request.urlopen(f"{BASE}/health", timeout=5) as r:
        print("   ", r.status, r.read().decode("utf-8"))

    print(f"[2] POST {BASE}/mcp initialize")
    status, headers, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 1,
        "method": "initialize",
        "params": {
            "protocolVersion": "2025-03-26",
            "capabilities": {},
            "clientInfo": {"name": "smoke-test", "version": "0.1.0"},
        },
    })
    sid = headers.get("Mcp-Session-Id") or headers.get("mcp-session-id")
    print(f"    status={status} session={sid}")
    print("   ", json.dumps(body, ensure_ascii=False))

    print(f"[3] POST {BASE}/mcp notifications/initialized")
    status, _, _ = post_mcp({"jsonrpc": "2.0", "method": "notifications/initialized"}, sid)
    print(f"    status={status}")

    try:
        check_tools(sid, check_only)
    finally:
        if sid:
            req = urllib.request.Request(f"{BASE}/mcp", headers={"Mcp-Session-Id": sid}, method="DELETE")
            with urllib.request.urlopen(req, timeout=5) as resp:
                print(f"Closed test session: {resp.status}")


def check_tools(sid, check_only):
    print(f"[4] POST {BASE}/mcp tools/list")
    status, _, body = post_mcp({"jsonrpc": "2.0", "id": 2, "method": "tools/list", "params": {}}, sid)
    tools = [t["name"] for t in body["result"]["tools"]]
    print(f"    status={status} tools({len(tools)}): {tools}")

    print(f"[5] POST {BASE}/mcp tools/call sts2_status")
    status, _, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 3,
        "method": "tools/call",
        "params": {"name": "sts2_status", "arguments": {}},
    }, sid)
    print(f"    status={status} result={body['result']['content'][0]['text']}")

    if body.get("result", {}).get("isError") or "sts2_local_model" not in tools:
        raise RuntimeError("Unexpected teammate MCP response")
    if check_only:
        return

    print(f"[6] POST {BASE}/mcp tools/call sts2_chat_send")
    status, _, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 4,
        "method": "tools/call",
        "params": {
            "name": "sts2_chat_send",
            "arguments": {
                "message": "冒烟测试消息：游戏内悬浮聊天窗连接正常！",
                "tag": "测试",
                "auto_expand": True,
            },
        },
    }, sid)
    print(f"    status={status} result={body['result']['content'][0]['text']}")

    print(f"[7] POST {BASE}/mcp tools/call sts2_chat_read")
    status, _, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 5,
        "method": "tools/call",
        "params": {
            "name": "sts2_chat_read",
            "arguments": {"limit": 10, "include_system": True},
        },
    }, sid)
    print(f"    status={status} result={body['result']['content'][0]['text']}")

    print(f"[8] POST {BASE}/mcp tools/call sts2_inspect_mods")
    status, _, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 6,
        "method": "tools/call",
        "params": {"name": "sts2_inspect_mods", "arguments": {}},
    }, sid)
    print(f"    status={status} result={body['result']['content'][0]['text']}")

    print(f"[9] POST {BASE}/mcp tools/call sts2_claim_session")
    status, _, body = post_mcp({
        "jsonrpc": "2.0",
        "id": 7,
        "method": "tools/call",
        "params": {"name": "sts2_claim_session", "arguments": {}},
    }, sid)
    print(f"    status={status} result={body['result']['content'][0]['text']}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("base", nargs="?", default=BASE)
    parser.add_argument("--check", action="store_true", help="check status without sending chat or claiming control")
    args = parser.parse_args()
    BASE = args.base.rstrip("/")
    main(args.check)
