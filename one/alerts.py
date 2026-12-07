"""
alerts.py -- optional ntfy push notifications.

Alerts are opt-in.  The default topic can be overridden with
SHADOW_NTFY_TOPIC / SHADOW_NTFY_SERVER or the --ntfy-topic / --ntfy-server
flags.  Delivery runs on a background thread so a slow network never
blocks the radio scanners.
"""

from __future__ import annotations

import logging
import os
import threading
import urllib.parse
import urllib.request
from typing import Any

LOG = logging.getLogger("shadow-drone-detector.alerts")

DEFAULT_SERVER = os.environ.get("SHADOW_NTFY_SERVER", "https://ntfy.sh").rstrip("/")
DEFAULT_TOPIC = os.environ.get("SHADOW_NTFY_TOPIC", "shadowstriker-tasks-9k4x7p")


class NtfyAlerter:
    def __init__(
        self,
        engine: Any,
        topic: str = DEFAULT_TOPIC,
        server: str = DEFAULT_SERVER,
    ) -> None:
        self.engine = engine
        self.topic = topic.strip()
        self.server = server.rstrip("/")
        self._threads: list[threading.Thread] = []
        self._lock = threading.Lock()

    @property
    def url(self) -> str:
        return f"{self.server}/{urllib.parse.quote(self.topic, safe='')}"

    def send(self, title: str, body: str) -> None:
        if not self.topic:
            self.engine.set_alert_result(False, "no ntfy topic configured")
            return
        thread = threading.Thread(
            target=self._deliver, args=(title, body), name="ntfy-alert", daemon=True
        )
        with self._lock:
            self._threads = [item for item in self._threads if item.is_alive()]
            self._threads.append(thread)
        thread.start()

    def _deliver(self, title: str, body: str) -> None:
        request = urllib.request.Request(
            self.url,
            data=body.encode("utf-8", errors="replace"),
            method="POST",
            headers={
                "Title": title.encode("ascii", "replace").decode("ascii"),
                "Priority": "high",
                "Tags": "helicopter,warning",
                "User-Agent": "ShadowDroneDetector/1.0",
            },
        )
        try:
            with urllib.request.urlopen(request, timeout=8) as response:
                response.read(256)
                if not 200 <= response.status < 300:
                    raise RuntimeError(f"ntfy returned HTTP {response.status}")
            self.engine.set_alert_result(True)
            LOG.info("Alert delivered to %s", self.url)
        except Exception as error:
            LOG.warning("Alert delivery failed: %s", error)
            self.engine.set_alert_result(False, str(error))


__all__ = ["NtfyAlerter", "DEFAULT_TOPIC", "DEFAULT_SERVER"]
