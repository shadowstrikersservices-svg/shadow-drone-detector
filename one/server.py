"""Local dashboard for the combined detector. Bind is 127.0.0.1 unless asked."""

from __future__ import annotations

import json
import mimetypes
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import urlparse

from engine import DetectorEngine
from radar_box import RadarBoard

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
DASHBOARD = HERE / "dashboard.html"
IMAGES = ROOT / "identifiers" / "images"
ALLOWED_IMAGES = {
    "mavic.jpg",
    "mesh.jpg",
    "balloon.jpg",
    "cessna.jpg",
    "f16.jpg",
    "hmmwv.jpg",
    "boat.jpg",
    "sub.jpg",
}


class RadarServer(ThreadingHTTPServer):
    def __init__(self, address: tuple[str, int], engine: DetectorEngine, board: RadarBoard) -> None:
        self.engine = engine
        self.board = board
        super().__init__(address, DashboardHandler)


class DashboardServer:
    def __init__(
        self,
        engine: DetectorEngine,
        board: RadarBoard,
        host: str = "127.0.0.1",
        port: int = 8765,
    ) -> None:
        self.engine = engine
        self.board = board
        self.host = host
        self.port = port
        self.address = f"http://{host}:{port}/"
        self._httpd: RadarServer | None = None
        self._thread: threading.Thread | None = None

    def start(self) -> None:
        self._httpd = RadarServer((self.host, self.port), self.engine, self.board)
        self.port = int(self._httpd.server_address[1])
        self.address = f"http://{self.host}:{self.port}/"
        self._thread = threading.Thread(target=self._httpd.serve_forever, name="dashboard", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        if self._httpd is not None:
            self._httpd.shutdown()
            self._httpd.server_close()


class DashboardHandler(BaseHTTPRequestHandler):
    server: RadarServer

    def log_message(self, fmt: str, *args: Any) -> None:
        return

    def do_GET(self) -> None:
        path = urlparse(self.path).path
        if path == "/api/state":
            self._send_json(self._state())
            return
        if path == "/api/export":
            body = self.server.engine.export()
            body["radar"] = self.server.board.view(body)
            self._send_json(body, attachment="shadow-drone-export.json")
            return
        if path.startswith("/images/"):
            name = path.rsplit("/", 1)[-1]
            file_path = IMAGES / name
            if name not in ALLOWED_IMAGES or not file_path.is_file():
                self.send_error(404)
                return
            data = file_path.read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "image/jpeg")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)
            return
        if path in ("/", "/index.html", "/dashboard.html"):
            data = DASHBOARD.read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)
            return
        self.send_error(404)

    def do_POST(self) -> None:
        path = urlparse(self.path).path
        length = int(self.headers.get("Content-Length") or 0)
        if length < 0 or length > 65536:
            self.send_error(413)
            return
        raw = self.rfile.read(length) if length else b"{}"
        try:
            payload = json.loads(raw.decode("utf-8") or "{}")
        except json.JSONDecodeError:
            self.send_error(400)
            return
        if not isinstance(payload, dict):
            self.send_error(400)
            return
        if path == "/api/settings":
            engine = self.server.engine
            board = self.server.board
            if "alerts" in payload:
                engine.alerts_enabled = bool(payload["alerts"])
                engine.set_status("alerts", enabled=engine.alerts_enabled)
            if "ping_speed" in payload or "echo_sensitivity" in payload:
                board.set_bars(payload.get("ping_speed"), payload.get("echo_sensitivity"))
            self._send_json(
                {
                    "alerts_enabled": engine.alerts_enabled,
                    "ping_speed": board.ping_speed,
                    "echo_sensitivity": board.echo_sensitivity,
                }
            )
            return
        if path == "/api/radar":
            self.server.board.note_current(payload)
            self._send_json({"ok": True})
            return
        self.send_error(404)

    def _state(self) -> dict[str, Any]:
        state = self.server.engine.snapshot()
        state["version"] = "1.6.0"
        state["radar"] = self.server.board.view(state)
        try:
            import local_area

            state["local"] = local_area.snapshot()
        except Exception:
            state["local"] = {
                "place": "Local area",
                "weather": "Weather unavailable",
                "events": "No listed events for this area",
            }
        return state

    def _send_json(self, payload: dict[str, Any], attachment: str | None = None) -> None:
        data = json.dumps(payload).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        if attachment:
            self.send_header("Content-Disposition", f'attachment; filename="{attachment}"')
        self.end_headers()
        self.wfile.write(data)


mimetypes.add_type("image/jpeg", ".jpg")
