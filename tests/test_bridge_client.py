"""Unit tests for bridge/knockknock-remote against a mock HTTP bridge server."""

from __future__ import annotations

import importlib.machinery
import importlib.util
import io
import json
import os
import tempfile
import threading
import unittest
from contextlib import redirect_stderr, redirect_stdout
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, unquote, urlparse

BRIDGE_SCRIPT = Path(__file__).resolve().parent.parent / "bridge" / "knockknock-remote"


def _load_bridge_module():
    loader = importlib.machinery.SourceFileLoader("knockknock_remote", str(BRIDGE_SCRIPT))
    spec = importlib.util.spec_from_loader("knockknock_remote", loader)
    assert spec is not None
    mod = importlib.util.module_from_spec(spec)
    loader.exec_module(mod)
    return mod


kr = _load_bridge_module()


class MockBridgeState:
    def __init__(self, token: str) -> None:
        self.token = token
        self.alerts: dict[str, dict] = {}


def make_handler(state: MockBridgeState):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args) -> None:  # noqa: A002
            return

        def _send(self, code: int, body: object) -> None:
            raw = json.dumps(body).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def _check_auth(self) -> bool:
            auth = self.headers.get("Authorization", "")
            if auth != f"Bearer {state.token}":
                self._send(401, {"error": "unauthorized"})
                return False
            return True

        def do_GET(self) -> None:  # noqa: N802
            parsed = urlparse(self.path)
            if parsed.path == "/health":
                self._send(200, {"status": "ok", "version": "1.1.0"})
                return
            if not self._check_auth():
                return
            if parsed.path == "/alerts":
                qs = parse_qs(parsed.query)
                inc_def = qs.get("includeDeferred", ["0"])[0] in ("1", "true")
                items = [
                    a for a in state.alerts.values()
                    if inc_def or not a.get("delayMs")
                ]
                self._send(200, items)
                return
            self._send(404, {"error": "not found"})

        def do_PUT(self) -> None:  # noqa: N802
            if not self._check_auth():
                return
            parsed = urlparse(self.path)
            length = int(self.headers.get("Content-Length", "0"))
            body = json.loads(self.rfile.read(length).decode("utf-8"))
            if parsed.path.startswith("/alerts/") and len(parsed.path) > len("/alerts/"):
                body["id"] = unquote(parsed.path[len("/alerts/"):])
            state.alerts[body["id"]] = body
            self._send(200, {"ok": True, "id": body["id"]})

        def do_DELETE(self) -> None:  # noqa: N802
            if not self._check_auth():
                return
            parsed = urlparse(self.path)
            if parsed.path.startswith("/alerts/") and len(parsed.path) > len("/alerts/"):
                aid = unquote(parsed.path[len("/alerts/"):])
                removed = state.alerts.pop(aid, None) is not None
                self._send(200, {"ok": True, "removed": removed})
                return
            qs = parse_qs(parsed.query)
            if "source" in qs:
                src = qs["source"][0]
                to_del = [k for k, v in state.alerts.items() if v.get("source") == src]
                for k in to_del:
                    del state.alerts[k]
                self._send(200, {"ok": True, "removed": len(to_del)})
                return
            n = len(state.alerts)
            state.alerts.clear()
            self._send(200, {"ok": True, "removed": n})

    return Handler


class TestBridgeClient(unittest.TestCase):
    def setUp(self) -> None:
        self.token = "unit-test-token-abcdef123456"
        self.state = MockBridgeState(self.token)
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(self.state))
        self.port = self.server.server_address[1]
        self.url = f"http://127.0.0.1:{self.port}"
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def tearDown(self) -> None:
        self.server.shutdown()
        self.server.server_close()

    def test_health_set_list_clear_flow(self) -> None:
        out = io.StringIO()
        with redirect_stdout(out):
            rc = kr.main(["--url", self.url, "health"])
        self.assertEqual(rc, 0)
        self.assertIn('"ok"', out.getvalue())

        rc = kr.main([
            "set", "--url", self.url, "--token", self.token,
            "--id", "build-1", "--source", "ci", "--title", "Build done",
            "--detail", "mach-0", "--action", "Open Terminal",
            "--process", "WindowsTerminal,Antigravity",
            "--clear-on-focus", "--priority", "7",
        ])
        self.assertEqual(rc, 0)
        self.assertIn("build-1", self.state.alerts)
        self.assertEqual(self.state.alerts["build-1"]["activate"]["processNames"], ["WindowsTerminal", "Antigravity"])

        # Deferred alert
        rc = kr.main([
            "set", "--url", self.url, "--token", self.token,
            "--id", "defer-1", "--source", "antigravity", "--title", "Needs approval",
            "--delay-ms", "1500", "--priority", "9",
        ])
        self.assertEqual(rc, 0)

        out = io.StringIO()
        with redirect_stdout(out):
            rc = kr.main(["list", "--url", self.url, "--token", self.token])
        self.assertEqual(rc, 0)
        listed = json.loads(out.getvalue())
        self.assertEqual([x["id"] for x in listed], ["build-1"])

        out = io.StringIO()
        with redirect_stdout(out):
            rc = kr.main(["list", "--url", self.url, "--token", self.token, "--include-deferred"])
        self.assertEqual(rc, 0)
        listed_all = json.loads(out.getvalue())
        self.assertEqual(sorted(x["id"] for x in listed_all), ["build-1", "defer-1"])

        rc = kr.main(["clear", "--url", self.url, "--token", self.token, "--id", "defer-1"])
        self.assertEqual(rc, 0)
        self.assertNotIn("defer-1", self.state.alerts)

        rc = kr.main(["clear", "--url", self.url, "--token", self.token, "--source", "ci"])
        self.assertEqual(rc, 0)
        self.assertEqual(self.state.alerts, {})

    def test_token_file_and_fail_open(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tfile = Path(td) / "bridge-token"
            tfile.write_text(self.token + "\n", encoding="utf-8")
            rc = kr.main([
                "set", "--url", self.url, "--token-file", str(tfile),
                "--id", "tf-1", "--title", "From token file",
            ])
            self.assertEqual(rc, 0)
            self.assertIn("tf-1", self.state.alerts)

        # Unreachable port fails with rc=1 normally, rc=0 with --fail-open
        err = io.StringIO()
        with redirect_stderr(err):
            rc_strict = kr.main([
                "set", "--url", "http://127.0.0.1:1", "--token", self.token,
                "--timeout", "0.2", "--id", "x", "--title", "y",
            ])
        self.assertEqual(rc_strict, 1)

        rc_open = kr.main([
            "set", "--url", "http://127.0.0.1:1", "--token", self.token,
            "--timeout", "0.2", "--fail-open", "--id", "x", "--title", "y",
        ])
        self.assertEqual(rc_open, 0)


if __name__ == "__main__":
    unittest.main()
