"""
ble_scan.py -- passive Bluetooth LE Remote ID receiver.

ASTM F3411 over BLE is carried as service data for the 16-bit UUID 0xFFFA:

    AD type 0x16 | UUID FFFA | app code 0x0D | counter | 25-byte message

The scanner is receive-only.  It never connects to a device.
"""

from __future__ import annotations

import asyncio
import logging
import threading
import time
from typing import Any

import odid
from engine import DetectorEngine, now_iso

LOG = logging.getLogger("shadow-drone-detector.ble")

ODID_UUID = odid.ODID_BLE_SERVICE_UUID
ODID_UUID_SHORT = "fffa"


def _service_value(service_data: dict[Any, Any]) -> bytes | None:
    for key, value in service_data.items():
        normalized = str(key).lower()
        if normalized == ODID_UUID or normalized.endswith(ODID_UUID_SHORT):
            if value:
                return bytes(value)
    return None


class BleRemoteIdScanner:
    def __init__(self, engine: DetectorEngine) -> None:
        self.engine = engine
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self._seen_devices: set[str] = set()
        self._dedupe: dict[tuple[str, str], float] = {}

    # ------------------------------------------------------------------
    # Lifecycle
    # ------------------------------------------------------------------

    def start(self) -> None:
        if self._thread and self._thread.is_alive():
            return
        self._thread = threading.Thread(
            target=self._thread_main, name="ble-remote-id", daemon=True
        )
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=5)

    def _thread_main(self) -> None:
        while not self._stop.is_set():
            try:
                asyncio.run(self._scan_forever())
            except Exception as error:
                message = f"BLE scanner error: {error}"
                LOG.warning(message)
                self.engine.set_status("ble", state="error", error=str(error))
                self.engine.log(message, "warn")
                self._stop.wait(5.0)

    async def _scan_forever(self) -> None:
        try:
            from bleak import BleakScanner
        except Exception as error:  # bleak missing or WinRT unavailable
            self.engine.set_status("ble", state="error", error=str(error))
            self.engine.log(f"BLE unavailable: {error}", "error")
            self._stop.set()
            return

        scanner = BleakScanner(detection_callback=self._on_detection)
        try:
            await scanner.start()
        except Exception as error:
            self.engine.set_status("ble", state="error", error=str(error))
            self.engine.log(f"Could not start BLE scan: {error}", "error")
            raise

        self.engine.set_status(
            "ble", state="scanning", error=None, last_seen=None
        )
        self.engine.log("BLE Remote ID scan started (service UUID 0xFFFA)", "info")
        try:
            while not self._stop.is_set():
                await asyncio.sleep(0.5)
        finally:
            try:
                await scanner.stop()
            except Exception:
                pass
            self.engine.set_status("ble", state="stopped")

    # ------------------------------------------------------------------
    # Advertisement handling
    # ------------------------------------------------------------------

    def _on_detection(self, device: Any, advertisement: Any) -> None:
        try:
            address = getattr(device, "address", None) or getattr(
                device, "name", None
            )
            if not address:
                return
            if address not in self._seen_devices:
                self._seen_devices.add(address)
                self.engine.set_status("ble", devices=len(self._seen_devices))
            self.engine.counters["ble_advertisements"] += 1

            name = getattr(advertisement, "local_name", None) or getattr(
                device, "name", None
            )
            rssi = getattr(advertisement, "rssi", None)
            try:
                self.engine.record_ble_device(
                    {
                        "address": str(address),
                        "name": name,
                        "rssi": rssi,
                        "manufacturer_data": getattr(advertisement, "manufacturer_data", None),
                        "service_uuids": getattr(advertisement, "service_uuids", None),
                    }
                )
            except Exception:
                LOG.debug("BLE classification failed", exc_info=True)

            service_data = getattr(advertisement, "service_data", None) or {}
            payload = _service_value(service_data)
            if not payload:
                return

            message = odid.decode_ble_service_data(payload)
            if not message:
                return

            now = time.time()
            signature = (
                str(address),
                message.get("raw", "") + ":" + str(message.get("counter")),
            )
            if now - self._dedupe.get(signature, 0.0) < 2.0:
                return
            self._dedupe[signature] = now
            if len(self._dedupe) > 512:
                cutoff = now - 30.0
                self._dedupe = {
                    key: stamp for key, stamp in self._dedupe.items() if stamp >= cutoff
                }

            flat = list(odid.flatten_messages(message))
            for leaf in flat:
                self.engine.ingest_message(
                    leaf,
                    "BLE",
                    address=str(address),
                    rssi=rssi,
                    name=name,
                )
            self.engine.set_status(
                "ble",
                last_seen=now_iso(now),
                state="scanning",
                error=None,
            )
        except Exception:
            LOG.debug("Failed to process BLE advertisement", exc_info=True)

    async def scan_once(self, seconds: float = 8.0) -> int:
        """Discover for a fixed time (used by --once and self-test)."""
        from bleak import BleakScanner

        found = [0]

        def callback(device: Any, advertisement: Any) -> None:
            before = self.engine.counters["ble_remote_id_hits"]
            self._on_detection(device, advertisement)
            if self.engine.counters["ble_remote_id_hits"] > before:
                found[0] += 1

        scanner = BleakScanner(detection_callback=callback)
        await scanner.start()
        try:
            await asyncio.sleep(seconds)
        finally:
            await scanner.stop()
        return found[0]


__all__ = ["BleRemoteIdScanner", "ODID_UUID"]
