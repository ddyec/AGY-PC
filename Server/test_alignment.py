import http.client
import json
import sqlite3
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.request
import uuid
from pathlib import Path

from gateway import Gateway, Server, Failure
from test_gateway import FAKE


CAPTURE_CLI = """#!/usr/bin/env python3
import json, pathlib, sys
if "models" in sys.argv:
    print("gemini-4-argon-medium\\tGemini 4 Argon (Medium)")
    sys.exit(0)
if "/usage" in sys.argv:
    print(json.dumps({"status": "SUCCESS", "command": {"data": {"groups": []}}}))
    sys.exit(0)
pathlib.Path(sys.argv[0]).with_name("captured_argv.json").write_text(json.dumps(sys.argv[1:]))
_ = sys.stdin.readline()
cid = "22222222-3333-4444-5555-666666666666"
print(json.dumps({"event": "init", "conversation_id": cid}), flush=True)
print(json.dumps({"event": "result", "result": {"status": "SUCCESS", "response": "ok", "conversation_id": cid}}), flush=True)
"""


class AlignmentTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name).resolve()
        self.project_a = self.root / "project-a"
        self.project_b = self.root / "project-b"
        self.project_a.mkdir()
        self.project_b.mkdir()
        self.profile_home = self.root / "profile-home"
        self.binary = self.root / "agy"
        self.binary.write_text(CAPTURE_CLI)
        self.binary.chmod(0o700)
        self.g = Gateway(self.root / "data", "k" * 48, str(self.binary), [self.root], profile_home=self.profile_home)

    def tearDown(self):
        for sid in list(self.g.active):
            self.g.stop(sid)
        deadline = time.monotonic() + 3
        while self.g.active and time.monotonic() < deadline:
            time.sleep(0.02)
        if self.g.hybrid:
            self.g.hybrid.close()
        if self.g.review:
            self.g.review.close()
        if self.g.review_directory:
            self.g.review_directory.cleanup()
        self.g.db.close()
        self.tmp.cleanup()

    def wait_idle(self, sid):
        deadline = time.monotonic() + 4
        while self.g.get(sid)["running"] and time.monotonic() < deadline:
            time.sleep(0.02)
        self.assertFalse(self.g.get(sid)["running"])
        return self.g.get(sid)

    def test_auto_mode_agent_sandbox_and_additional_dirs_passed_to_cli(self):
        s = self.g.create({
            "cwd": str(self.project_a),
            "mode": "auto",
            "approvalMode": "turbo",
            "additionalDirs": [str(self.project_a), str(self.project_b), str(self.project_b)],
            "sandbox": True,
            "agent": "code-reviewer",
        })
        self.assertEqual(s["mode"], "auto")
        self.assertEqual(s["additionalDirs"], [str(self.project_b)])
        self.assertTrue(s["sandbox"])
        self.assertEqual(s["agent"], "code-reviewer")

        (self.project_b / "extra.txt").write_bytes(b"extra-context")
        stream, name, _ = self.g.open_file(s["id"], str(self.project_b / "extra.txt"))
        with stream:
            self.assertEqual(name, "extra.txt")
            self.assertEqual(stream.read(), b"extra-context")

        self.g.submit(s["id"], {"text": "run aligned flags", "requestID": str(uuid.uuid4())})
        self.wait_idle(s["id"])

        argv = json.loads(self.binary.with_name("captured_argv.json").read_text())
        self.assertEqual(argv[argv.index("--mode") + 1], "auto")
        self.assertEqual(argv[argv.index("--agent") + 1], "code-reviewer")
        self.assertIn("--sandbox", argv)
        add_indices = [i for i, v in enumerate(argv) if v == "--add-dir"]
        self.assertEqual([argv[i + 1] for i in add_indices], [str(self.project_b)])
        settings_val = json.loads(argv[argv.index("--settings") + 1])
        self.assertTrue(settings_val["enableTerminalSandbox"])

        # Turning sandbox off omits --sandbox and sets enableTerminalSandbox=False.
        self.g.configure(s["id"], {"sandbox": False, "agent": ""})
        self.g.submit(s["id"], {"text": "second turn", "requestID": str(uuid.uuid4())})
        self.wait_idle(s["id"])
        argv2 = json.loads(self.binary.with_name("captured_argv.json").read_text())
        self.assertNotIn("--sandbox", argv2)
        self.assertNotIn("--agent", argv2)
        settings2 = json.loads(argv2[argv2.index("--settings") + 1])
        self.assertFalse(settings2["enableTerminalSandbox"])

    def test_validation_guards_and_empty_vs_started_cwd_configure(self):
        (self.root / "link-etc").symlink_to("/etc")
        for bad in [
            {"mode": "unsafe-mode"},
            {"agent": "--inject-flag"},
            {"agent": "bad space"},
            {"sandbox": "yes"},
            {"additionalDirs": ["/etc"]},
            {"additionalDirs": [str(self.root / "link-etc")]},
            {"additionalDirs": [str(self.project_b)] * 9},
        ]:
            with self.subTest(bad=bad), self.assertRaises(Failure):
                self.g.create({"cwd": str(self.project_a), **bad})

        empty = self.g.create({"cwd": str(self.project_a)})
        moved = self.g.configure(empty["id"], {"cwd": str(self.project_b), "additionalDirs": [str(self.project_a), str(self.project_b)]})
        self.assertEqual(moved["cwd"], str(self.project_b))
        self.assertEqual(moved["additionalDirs"], [str(self.project_a)])

        self.g.submit(empty["id"], {"text": "start", "requestID": str(uuid.uuid4())})
        self.wait_idle(empty["id"])
        with self.assertRaises(Failure) as err:
            self.g.configure(empty["id"], {"cwd": str(self.project_a)})
        self.assertEqual(err.exception.status, 409)

    def test_cli_conversation_discovery_and_resume(self):
        cid_main = str(uuid.uuid4())
        cid_sub = str(uuid.uuid4())
        cid_meta = str(uuid.uuid4())
        cli_dir = self.profile_home / ".gemini/antigravity-cli"
        cli_dir.mkdir(parents=True, exist_ok=True)
        db_path = cli_dir / "conversation_summaries.db"
        with sqlite3.connect(db_path) as cdb:
            cdb.execute(
                "CREATE TABLE conversation_summaries ("
                "conversation_id TEXT PRIMARY KEY, title TEXT, preview TEXT, step_count INTEGER, "
                "last_modified_time DATETIME, workspace_uris TEXT, status TEXT, source TEXT, "
                "project_id TEXT, agent_name TEXT, parent_conversation_id TEXT, nesting_depth INTEGER, killed NUMERIC)"
            )
            cdb.execute(
                "INSERT INTO conversation_summaries VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?)",
                (cid_main, "Main CLI Session", "Reviewed files", 4, "2026-11-15 09:00:00+00:00",
                 json.dumps([f"file://{self.project_a}"]), "IDLE", "cli", "", "", "", 0, 0),
            )
            cdb.execute(
                "INSERT INTO conversation_summaries VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?)",
                (cid_sub, "Hidden Subagent", "internal", 2, "2026-11-15 09:05:00+00:00",
                 json.dumps([f"file://{self.project_a}"]), "IDLE", "cli", "", "", cid_main, 1, 0),
            )
        meta_file = cli_dir / "cache/conversation_metadata.json"
        meta_file.parent.mkdir(parents=True, exist_ok=True)
        meta_file.write_text(json.dumps({
            "conversations": {
                cid_meta: {
                    "is_internal": False,
                    "last_modified_time": "2026-11-15T08:30:00Z",
                    "summary": {
                        "ID": cid_meta,
                        "Title": "Metadata Only Chat",
                        "Preview": "Older summary",
                        "NumSteps": 2,
                        "WorkspaceURIs": [f"file://{self.project_b}"],
                        "AgentName": "planner",
                        "Internal": False,
                    },
                }
            }
        }))

        logs_dir = cli_dir / "brain" / cid_main / ".system_generated/logs"
        logs_dir.mkdir(parents=True, exist_ok=True)
        (logs_dir / "transcript.jsonl").write_text("\n".join([
            json.dumps({"step_index": 0, "type": "USER_INPUT", "content": "Inspect build\n\n[Connected build execution capability]\nignore helper text"}),
            json.dumps({"step_index": 1, "type": "PLANNER_RESPONSE", "thinking": "Check manifest first", "content": ""}),
            json.dumps({"step_index": 2, "type": "PLANNER_RESPONSE", "thinking": "", "content": "Build looks healthy."}),
        ]) + "\n")

        listed = self.g.list_cli_conversations()
        self.assertEqual([c["conversationID"] for c in listed], [cid_main, cid_meta])
        self.assertEqual(listed[1]["agent"], "planner")
        filtered = self.g.list_cli_conversations(query_text="Metadata")
        self.assertEqual([c["conversationID"] for c in filtered], [cid_meta])

        with self.assertRaises(Failure) as nf:
            self.g.create({"conversationID": str(uuid.uuid4())})
        self.assertEqual(nf.exception.status, 404)

        resumed = self.g.create({"cwd": str(self.project_a), "conversationID": cid_main})
        self.assertEqual(resumed["conversationID"], cid_main)
        self.assertEqual(resumed["name"], "Main CLI Session")
        self.assertEqual(len(resumed["messages"]), 2)
        self.assertEqual(resumed["messages"][0]["text"], "Inspect build")
        self.assertEqual(resumed["messages"][1]["text"], "Build looks healthy.")
        self.assertEqual(resumed["messages"][1]["steps"][0]["thinking"], "Check manifest first")

        self.g.submit(resumed["id"], {"text": "continue here", "requestID": str(uuid.uuid4())})
        self.wait_idle(resumed["id"])
        argv = json.loads(self.binary.with_name("captured_argv.json").read_text())
        self.assertEqual(argv[argv.index("--conversation") + 1], cid_main)

    def test_http_capabilities_conversations_and_since_revision(self):
        server = Server(("127.0.0.1", 0), self.g)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        host, port = "127.0.0.1", server.server_port
        headers = {"Authorization": "Bearer " + self.g.key}
        try:
            def call(method, path, body=None):
                conn = http.client.HTTPConnection(host, port, timeout=4)
                try:
                    raw = json.dumps(body).encode() if body is not None else b""
                    h = dict(headers)
                    if body is not None:
                        h["Content-Type"] = "application/json"
                    conn.request(method, path, body=raw if body is not None else None, headers=h)
                    resp = conn.getresponse()
                    data = resp.read()
                    return resp.status, data
                finally:
                    conn.close()

            status_code, raw_status = call("GET", "/v1/status")
            self.assertEqual(status_code, 200)
            caps = json.loads(raw_status)["capabilities"]
            for key in ("autoMode", "additionalDirs", "sandbox", "cliHistory", "customAgent", "incrementalSync"):
                self.assertTrue(caps[key], f"missing capability {key}")

            code, raw_convs = call("GET", "/v1/conversations")
            self.assertEqual(code, 200)
            self.assertEqual(json.loads(raw_convs), {"conversations": []})

            code, raw_sess = call("POST", "/v1/sessions", {"mode": "auto"})
            self.assertEqual(code, 201)
            session = json.loads(raw_sess)
            sid, rev = session["id"], session["revision"]

            code, empty_body = call("GET", f"/v1/sessions/{sid}?since_revision={rev}")
            self.assertEqual(code, 304)
            self.assertEqual(empty_body, b"")

            code, bad_body = call("GET", f"/v1/sessions/{sid}?since_revision=abc")
            self.assertEqual(code, 400)

            code, sse_idle = call("GET", f"/v1/sessions/{sid}/events?since_revision={rev}")
            self.assertEqual(code, 200)
            self.assertEqual(sse_idle, b"")

            code, changed = call("PATCH", f"/v1/sessions/{sid}", {"sandbox": True})
            self.assertEqual(code, 200)
            new_rev = json.loads(changed)["revision"]
            self.assertGreater(new_rev, rev)

            code, full = call("GET", f"/v1/sessions/{sid}?since_revision={rev}")
            self.assertEqual(code, 200)
            self.assertTrue(json.loads(full)["sandbox"])
        finally:
            server.shutdown()
            server.server_close()
            thread.join(2)

    def test_result_ingest_deduplicates_concatenated_steps_only(self):
        s = self.g.create({})
        s["messages"] = [{"id": "u", "role": "user", "text": "go"}, {"id": "a", "role": "assistant", "text": "", "tools": [], "steps": []}]
        self.g.save(s)
        sid = s["id"]
        self.g.ingest(sid, {"event": "step_update", "step_update": {"step_index": 0, "step_type": "agent_response", "text_delta": "先检查"}})
        self.g.ingest(sid, {"event": "step_update", "step_update": {"step_index": 1, "step_type": "tool", "tool_name": "read_file", "state": "DONE", "tool_info": {"output": "ok"}}})
        self.g.ingest(sid, {"event": "step_update", "step_update": {"step_index": 2, "step_type": "agent_response", "text_delta": "再修改"}})
        self.g.ingest(sid, {"event": "result", "result": {"status": "SUCCESS", "response": "先检查\n\n再修改"}})
        ans = self.g.get(sid)["messages"][-1]
        self.assertEqual(ans["text"], "再修改")
        self.assertEqual(ans["finalText"], "再修改")
        self.g.ingest(sid, {"event": "result", "result": {"status": "SUCCESS", "response": "最终答复"}})
        ans2 = self.g.get(sid)["messages"][-1]
        self.assertEqual(ans2["text"], "最终答复")
        self.assertEqual(ans2["finalText"], "最终答复")


if __name__ == "__main__":
    unittest.main()
