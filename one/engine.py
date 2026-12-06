"""
engine.py -- thread-safe aggregation of Remote ID and video-link contacts.

The engine is deliberately transport-agnostic.  BLE, Wi-Fi and demo
producers all feed it the same decoded ODID messages; it merges them into
one contact per aircraft, keeps a short track, records video candidates
and exposes an immutable JSON snapshot for the dashboard.
"""

from __future__ import annotations

import datetime as _dt
import threading
import time
from collections import deque
from typing import Any, Callable, Iterable

import ble_devices
import device_profile
import geo
import odid
import rf_activity
import video_links

ALERT_COOLDOWN = 180.0
DRONE_STALE_AFTER = 45.0
VIDEO_STALE_AFTER = 120.0
BLE_STALE_AFTER = 300.0
MAX_FEED = 250
MAX_LOG = 200
MAX_TRACK = 180


def now_iso(ts: float | None = None) -> str:
    return _dt.datetime.fromtimestamp(
        ts if ts is not None else time.time(), _dt.timezone.utc
    ).isoformat(timespec="seconds")


def _iso_to_ts(value: str) -> float:
    try:
        return _dt.datetime.fromisoformat(value).timestamp()
    except Exception:
        return time.time()


class DetectorEngine:
    def __init__(
        self,
        alert_sink: Callable[[str, str], Any] | None = None,
        alerts_enabled: bool = False,
        demo: bool = False,
    ) -> None:
        self._lock = threading.RLock()
        self._alert_sink = alert_sink
        self.alerts_enabled = alerts_enabled
        self.demo = demo

        self._drones: dict[str, dict[str, Any]] = {}
        self._transport_index: dict[str, str] = {}
        self._video: dict[str, dict[str, Any]] = {}
        self._ble_devices: dict[str, dict[str, Any]] = {}
        self._acoustic: dict[str, Any] = {}
        self._acoustic_active = False
        self._acoustic_events: deque[dict[str, Any]] = deque(maxlen=50)
        self._rf_activity: dict[str, Any] = rf_activity.channel_activity([])
        self._feed: deque[dict[str, Any]] = deque(maxlen=MAX_FEED)
        self._log: deque[dict[str, Any]] = deque(maxlen=MAX_LOG)

        self._self_position: dict[str, Any] = {
            "latitude": None,
            "longitude": None,
            "altitude_m": None,
            "fix_quality": 0,
            "fix_name": "no fix",
            "satellites": None,
            "hdop": None,
            "speed_mps": None,
            "course_deg": None,
            "source": None,
            "valid": False,
            "updated": None,
            "updated_ts": None,
        }

        self.started_at = time.time()
        self.counters = {
            "odid_messages": 0,
            "ble_advertisements": 0,
            "ble_remote_id_hits": 0,
            "wifi_scans": 0,
            "wifi_networks": 0,
            "wifi_remote_id_hits": 0,
            "alerts_sent": 0,
            "alerts_failed": 0,
            "acoustic_blocks": 0,
            "acoustic_detections": 0,
        }
        self.status: dict[str, Any] = {
            "ble": {"state": "idle", "error": None, "last_seen": None, "devices": 0, "hits": 0, "candidates": 0},
            "wifi": {"state": "idle", "error": None, "last_scan": None, "networks": 0, "hits": 0, "channels": 0, "five_ghz": 0},
            "streams": {"state": "idle", "error": None, "last_scan": None, "count": 0},
            "acoustic": {
                "state": "idle",
                "error": None,
                "device": None,
                "sample_rate": None,
                "score": None,
                "active": False,
                "f0_hz": None,
                "level_db": None,
                "confidence": None,
                "updated": None,
            },
            "gps": {
                "state": "idle",
                "error": None,
                "port": None,
                "fix": False,
                "satellites": None,
                "fix_name": None,
            },
            "alerts": {"enabled": alerts_enabled, "sent": 0, "failed": 0, "error": None},
            "demo": demo,
        }

    # ------------------------------------------------------------------
    # Logging / status
    # ------------------------------------------------------------------

    def log(self, message: str, level: str = "info") -> None:
        entry = {"ts": now_iso(), "level": level, "message": message}
        with self._lock:
            self._log.append(entry)
        if level == "error":
            print(f"[!] {message}", flush=True)
        elif level == "warn":
            print(f"[~] {message}", flush=True)
        else:
            print(f"[+] {message}", flush=True)

    def set_status(self, component: str, **fields: Any) -> None:
        with self._lock:
            target = self.status.setdefault(component, {})
            target.update(fields)

    def set_alert_sink(self, sink: Callable[[str, str], Any] | None) -> None:
        with self._lock:
            self._alert_sink = sink

    def set_alert_result(self, ok: bool, error: str | None = None) -> None:
        with self._lock:
            if ok:
                self.counters["alerts_sent"] += 1
                self.status["alerts"]["sent"] = self.counters["alerts_sent"]
                self.status["alerts"]["error"] = None
            else:
                self.counters["alerts_failed"] += 1
                self.status["alerts"]["failed"] = self.counters["alerts_failed"]
                self.status["alerts"]["error"] = error

    # ------------------------------------------------------------------
    # Own position (GPS)
    # ------------------------------------------------------------------

    def update_self_position(self, fix: dict[str, Any], source: str = "GPS") -> None:
        """Publish the laptop's own position from a parsed NMEA fix."""
        if not fix:
            return
        timestamp = time.time()
        valid = bool(fix.get("valid")) and fix.get("latitude") is not None
        with self._lock:
            self._self_position.update(
                {
                    "latitude": fix.get("latitude"),
                    "longitude": fix.get("longitude"),
                    "altitude_m": fix.get("altitude_m"),
                    "fix_quality": fix.get("fix_quality", 0),
                    "fix_name": fix.get("fix_name", "no fix"),
                    "satellites": fix.get("satellites"),
                    "hdop": fix.get("hdop"),
                    "speed_mps": fix.get("speed_mps"),
                    "course_deg": fix.get("course_deg"),
                    "source": source,
                    "valid": valid,
                    "updated": now_iso(timestamp),
                    "updated_ts": timestamp,
                }
            )
            self.status["gps"].update(
                {
                    "state": "fix" if valid else "no-fix",
                    "error": None,
                    "port": source,
                    "fix": valid,
                    "satellites": fix.get("satellites"),
                    "fix_name": fix.get("fix_name"),
                }
            )

    def self_position(self) -> dict[str, Any]:
        with self._lock:
            return dict(self._self_position)

    # ------------------------------------------------------------------
    # Drone ingestion
    # ------------------------------------------------------------------

    def ingest_message(
        self,
        message: dict[str, Any],
        source: str,
        address: str | None = None,
        rssi: int | None = None,
        name: str | None = None,
        channel: int | None = None,
        band: str | None = None,
        frequency_mhz: float | None = None,
    ) -> str | None:
        """Merge one decoded leaf ODID message and return the contact key."""
        if not message:
            return None
        source = source.upper()
        transport_key = f"{source}:{address or 'unknown'}"
        timestamp = time.time()

        with self._lock:
            key = self._ensure_contact(transport_key, source, address, timestamp)
            key = self._promote_with_basic_id(key, message)

            record = self._drones.get(key)
            if record is None:
                return None

            record["last_seen_ts"] = timestamp
            record["last_seen"] = now_iso(timestamp)
            record["message_count"] += 1
            record["sources"].setdefault(source, {})
            transport = record["sources"][source]
            transport.update(
                {
                    "address": address,
                    "name": name,
                    "rssi": rssi,
                    "channel": channel,
                    "band": band,
                    "frequency_mhz": frequency_mhz,
                    "last_seen": now_iso(timestamp),
                }
            )
            record["transport"] = address or record.get("transport")
            record["rssi"] = rssi if rssi is not None else record.get("rssi")
            record["name"] = name or record.get("name")

            msg_type = message.get("type")
            if msg_type is not None:
                record["message_types"].add(msg_type)
                if message.get("type_name"):
                    record["types"].add(message["type_name"])

            self._apply_message(record, message, timestamp)
            self.counters["odid_messages"] += 1
            if source == "BLE":
                self.counters["ble_remote_id_hits"] += 1
                self.status["ble"]["hits"] = self.counters["ble_remote_id_hits"]
            elif source in ("WIFI", "WI-FI"):
                self.counters["wifi_remote_id_hits"] += 1
                self.status["wifi"]["hits"] = self.counters["wifi_remote_id_hits"]

            summary = odid.summarize(message)
            self._feed.appendleft(
                {
                    "ts": now_iso(timestamp),
                    "source": source,
                    "address": address,
                    "name": name,
                    "rssi": rssi,
                    "type": msg_type,
                    "type_name": message.get("type_name"),
                    "summary": summary,
                    "contact": key,
                    "raw": message.get("raw"),
                }
            )
            if message.get("type") == odid.ODID_MSG_BASIC_ID:
                self._maybe_alert(record, timestamp)
            return key

    def _ensure_contact(
        self, transport_key: str, source: str, address: str | None, timestamp: float
    ) -> str:
        key = self._transport_index.get(transport_key)
        if key and key in self._drones:
            return key
        key = transport_key
        self._transport_index[transport_key] = key
        self._drones[key] = {
            "id": key,
            "uas_id": None,
            "ua_type": None,
            "ua_type_name": None,
            "id_type": None,
            "id_type_name": None,
            "operator_id": None,
            "self_id": None,
            "description_type": None,
            "first_seen": now_iso(timestamp),
            "first_seen_ts": timestamp,
            "last_seen": now_iso(timestamp),
            "last_seen_ts": timestamp,
            "message_count": 0,
            "message_types": set(),
            "types": set(),
            "sources": {},
            "transport": address,
            "rssi": None,
            "name": None,
            "remote_id": True,
            "demo": source == "DEMO",
            "track": deque(maxlen=MAX_TRACK),
            "alerted_at": None,
            "last_alert_ts": 0.0,
            "auth_type": None,
            "system": {},
            "location": {},
        }
        return key

    def _promote_with_basic_id(self, key: str, message: dict[str, Any]) -> str:
        if message.get("type") != odid.ODID_MSG_BASIC_ID:
            return key
        uas_id = (message.get("uas_id") or "").strip()
        if not uas_id:
            return key
        desired = f"uas:{uas_id}"
        if desired == key:
            return key

        current = self._drones.get(key)
        if current is None:
            return key

        existing = self._drones.get(desired)
        if existing is None:
            current["id"] = desired
            del self._drones[key]
            self._drones[desired] = current
            for transport_key, value in list(self._transport_index.items()):
                if value == key:
                    self._transport_index[transport_key] = desired
            return desired

        # A second transport already learned the same Basic ID: merge.
        existing["first_seen_ts"] = min(existing["first_seen_ts"], current["first_seen_ts"])
        existing["first_seen"] = now_iso(existing["first_seen_ts"])
        if current["last_seen_ts"] > existing["last_seen_ts"]:
            existing["last_seen_ts"] = current["last_seen_ts"]
            existing["last_seen"] = current["last_seen"]
        existing["message_count"] += current["message_count"]
        existing["message_types"].update(current["message_types"])
        existing["types"].update(current["types"])
        existing["sources"].update(current["sources"])
        existing["track"].extend(current["track"])
        for field in ("operator_id", "self_id", "location", "system", "rssi", "name"):
            if not existing.get(field) and current.get(field):
                existing[field] = current[field]
        del self._drones[key]
        for transport_key, value in list(self._transport_index.items()):
            if value == key:
                self._transport_index[transport_key] = desired
        return desired

    def _apply_message(
        self, record: dict[str, Any], message: dict[str, Any], timestamp: float
    ) -> None:
        msg_type = message.get("type")
        if msg_type == odid.ODID_MSG_BASIC_ID:
            record["uas_id"] = message.get("uas_id") or record.get("uas_id")
            record["ua_type"] = message.get("ua_type")
            record["ua_type_name"] = message.get("ua_type_name")
            record["id_type"] = message.get("id_type")
            record["id_type_name"] = message.get("id_type_name")
        elif msg_type == odid.ODID_MSG_LOCATION:
            location = {
                key: message.get(key)
                for key in (
                    "latitude",
                    "longitude",
                    "altitude_geo_m",
                    "altitude_baro_m",
                    "height_m",
                    "height_type_name",
                    "speed_horizontal_mps",
                    "speed_vertical_mps",
                    "direction_deg",
                    "status",
                    "status_name",
                    "timestamp_s",
                )
            }
            record["location"] = location
            if abs(location.get("latitude") or 0) > 1e-6 or abs(
                location.get("longitude") or 0
            ) > 1e-6:
                track = record["track"]
                if not track or timestamp - track[-1]["ts"] >= 1.0:
                    track.append(
                        {
                            "ts": timestamp,
                            "lat": location.get("latitude"),
                            "lon": location.get("longitude"),
                            "alt": location.get("altitude_geo_m"),
                            "speed": location.get("speed_horizontal_mps"),
                        }
                    )
        elif msg_type == odid.ODID_MSG_SYSTEM:
            record["system"] = {
                key: message.get(key)
                for key in (
                    "operator_latitude",
                    "operator_longitude",
                    "operator_altitude_geo_m",
                    "operator_location_type_name",
                    "classification_type_name",
                    "category",
                    "class",
                    "area_radius_m",
                    "area_ceiling_m",
                    "area_floor_m",
                    "timestamp",
                )
            }
        elif msg_type == odid.ODID_MSG_OPERATOR_ID:
            record["operator_id"] = message.get("operator_id")
        elif msg_type == odid.ODID_MSG_SELF_ID:
            record["self_id"] = message.get("description")
            record["description_type"] = message.get("description_type_name")
        elif msg_type == odid.ODID_MSG_AUTH:
            record["auth_type"] = message.get("auth_type_name")

    def _maybe_alert(self, record: dict[str, Any], timestamp: float) -> None:
        if self.demo or not self.alerts_enabled or self._alert_sink is None:
            return
        if timestamp - record["last_alert_ts"] < ALERT_COOLDOWN:
            return
        record["last_alert_ts"] = timestamp
        record["alerted_at"] = now_iso(timestamp)

        ident = record.get("uas_id") or record.get("id")
        location = record.get("location") or {}
        parts = [f"Remote ID contact: {ident}"]
        if record.get("ua_type_name"):
            parts.append(record["ua_type_name"])
        if record.get("operator_id"):
            parts.append(f"operator {record['operator_id']}")
        if location.get("latitude") is not None:
            parts.append(
                f"{location['latitude']}, {location['longitude']} "
                f"at {location.get('altitude_geo_m')} m"
            )
            self_pos = self._self_position
            if self_pos.get("valid") and self_pos.get("latitude") is not None:
                try:
                    distance = geo.haversine_m(
                        self_pos["latitude"],
                        self_pos["longitude"],
                        location["latitude"],
                        location["longitude"],
                    )
                    parts.append(f"{distance:.0f} m away")
                except Exception:
                    pass
        parts.append(f"source {', '.join(sorted(record.get('sources', {})))}")
        body = " | ".join(parts)
        try:
            self._alert_sink("Shadow Drone Detector", body)
        except Exception as error:  # pragma: no cover - sink handles its own errors
            self.set_alert_result(False, str(error))

    # ------------------------------------------------------------------
    # Wi-Fi BSS + video ingestion
    # ------------------------------------------------------------------

    def ingest_bss(self, bss: dict[str, Any]) -> dict[str, Any] | None:
        """Ingest one Wi-Fi BSS: Remote ID messages and video fingerprint."""
        with self._lock:
            self.counters["wifi_networks"] += 1

        for message in bss.get("remote_id_messages", []):
            self.ingest_message(
                message,
                "Wi-Fi",
                address=bss.get("bssid"),
                rssi=bss.get("rssi_dbm"),
                name=bss.get("ssid") or None,
                channel=bss.get("channel"),
                band=bss.get("band"),
                frequency_mhz=bss.get("frequency_mhz"),
            )

        candidate = video_links.classify_bss(bss)
        if candidate:
            self.record_video(candidate, source="Wi-Fi")
        return candidate

    def record_video(
        self, candidate: dict[str, Any], source: str = "Wi-Fi"
    ) -> None:
        timestamp = time.time()
        key = candidate.get("key") or candidate.get("label") or "unknown"
        with self._lock:
            existing = self._video.get(key)
            if existing is None:
                item = dict(candidate)
                item.update(
                    {
                        "first_seen": now_iso(timestamp),
                        "first_seen_ts": timestamp,
                        "last_seen": now_iso(timestamp),
                        "last_seen_ts": timestamp,
                        "sightings": 1,
                        "source": source,
                    }
                )
                self._video[key] = item
                self._log.appendleft(
                    {
                        "ts": now_iso(timestamp),
                        "level": "info",
                        "message": f"Video link candidate: {item.get('label')} "
                        f"({item.get('ssid') or item.get('peer')})",
                    }
                )
            else:
                existing.update(
                    {
                        "last_seen": now_iso(timestamp),
                        "last_seen_ts": timestamp,
                        "rssi_dbm": candidate.get("rssi_dbm", existing.get("rssi_dbm")),
                        "score": max(existing.get("score", 0), candidate.get("score", 0)),
                        "confidence": candidate.get(
                            "confidence", existing.get("confidence")
                        ),
                        "reasons": sorted(
                            set(existing.get("reasons", []))
                            | set(candidate.get("reasons", []))
                        ),
                    }
                )
                existing["sightings"] = existing.get("sightings", 1) + 1

    def record_streams(self, streams: Iterable[dict[str, Any]]) -> None:
        timestamp = time.time()
        with self._lock:
            self.counters["streams"] = 0
            for candidate in streams:
                self.record_video(candidate, source="Local")
            self.status["streams"]["last_scan"] = now_iso(timestamp)
            self.status["streams"]["count"] = len(
                [item for item in self._video.values() if item.get("kind") == "local-stream"]
            )

    # ------------------------------------------------------------------
    # BLE device classification, acoustic hints, RF activity
    # ------------------------------------------------------------------

    def record_ble_device(self, device: dict[str, Any]) -> dict[str, Any] | None:
        """Store every BLE advertiser, flagging drone-adjacent devices."""
        address = str(device.get("address") or "").strip()
        if not address:
            return None
        timestamp = time.time()
        profile = ble_devices.classify_ble_device(
            name=device.get("name"),
            manufacturer_data=device.get("manufacturer_data"),
            service_uuids=device.get("service_uuids"),
            rssi=device.get("rssi"),
        )
        rssi = device.get("rssi")
        demo = bool(device.get("demo"))
        flagged = profile["score"] > 0 or profile["class"] != "other"
        fields = {
            key: profile[key]
            for key in (
                "class",
                "label",
                "vendor",
                "score",
                "confidence",
                "reasons",
                "services",
                "company_ids",
            )
        }
        with self._lock:
            existing = self._ble_devices.get(address)
            if existing is None:
                item = {
                    "address": address,
                    "name": (device.get("name") or "").strip() or None,
                    "rssi_dbm": rssi,
                    "first_seen": now_iso(timestamp),
                    "first_seen_ts": timestamp,
                    "last_seen": now_iso(timestamp),
                    "last_seen_ts": timestamp,
                    "sightings": 1,
                    "demo": demo,
                    **fields,
                }
                self._ble_devices[address] = item
                if flagged:
                    summary = item.get("name") or item.get("label")
                    self._feed.appendleft(
                        {
                            "ts": now_iso(timestamp),
                            "source": "DEMO" if demo else "BLE",
                            "summary": f"{item['label']}: {summary}",
                            "type_name": "BLE advertiser",
                            "address": address,
                            "rssi": rssi,
                        }
                    )
                    self._log.appendleft(
                        {
                            "ts": now_iso(timestamp),
                            "level": "info",
                            "message": f"BLE {item['label']}: {summary} ({address})",
                        }
                    )
            else:
                existing["last_seen"] = now_iso(timestamp)
                existing["last_seen_ts"] = timestamp
                existing["sightings"] = existing.get("sightings", 1) + 1
                if rssi is not None:
                    existing["rssi_dbm"] = rssi
                if device.get("name"):
                    existing["name"] = device["name"]
                if profile["score"] >= existing.get("score", 0):
                    existing.update(fields)
                item = existing
            self.status["ble"]["candidates"] = sum(
                1
                for record in self._ble_devices.values()
                if record.get("score", 0) > 0 or record.get("class") != "other"
            )
            return dict(item)

    def update_acoustic(
        self, result: dict[str, Any], device: str | None = None
    ) -> None:
        """Publish one microphone analysis block and flag rising detections."""
        timestamp = time.time()
        with self._lock:
            self.counters["acoustic_blocks"] += 1
            item = dict(result)
            item["device"] = device
            item["updated"] = now_iso(timestamp)
            item["updated_ts"] = timestamp
            self._acoustic = item
            self.status["acoustic"].update(
                {
                    "state": "listening",
                    "score": item.get("score"),
                    "active": bool(item.get("active")),
                    "f0_hz": item.get("f0_hz"),
                    "level_db": item.get("level_db"),
                    "confidence": item.get("confidence"),
                    "updated": item["updated"],
                }
            )
            was_active = self._acoustic_active
            self._acoustic_active = bool(item.get("active"))
            if self._acoustic_active and not was_active:
                self.counters["acoustic_detections"] += 1
                event = {
                    "ts": now_iso(timestamp),
                    "score": item.get("score"),
                    "confidence": item.get("confidence"),
                    "f0_hz": item.get("f0_hz"),
                    "harmonics_hz": item.get("harmonics_hz"),
                    "snr_db": item.get("snr_db"),
                    "device": device,
                }
                self._acoustic_events.appendleft(event)
                self._feed.appendleft(
                    {
                        "ts": event["ts"],
                        "source": "MIC",
                        "summary": (
                            f"Acoustic drone hint: {item.get('f0_hz')} Hz blade tone, "
                            f"score {item.get('score')}/10"
                        ),
                        "type_name": "Microphone analysis",
                        "address": device,
                        "rssi": None,
                    }
                )
                self._log.appendleft(
                    {
                        "ts": event["ts"],
                        "level": "warn",
                        "message": (
                            f"Acoustic drone hint on {device or 'microphone'}: "
                            f"f0 {item.get('f0_hz')} Hz, score {item.get('score')}/10"
                        ),
                    }
                )

    def update_rf_activity(self, networks: Iterable[dict[str, Any]]) -> None:
        """Rebuild the per-channel Wi-Fi activity map from one scan."""
        rows = list(networks)
        activity = rf_activity.channel_activity(rows)
        with self._lock:
            self._rf_activity = activity
            self.status["wifi"]["channels"] = activity.get("channels_seen", 0)
            self.status["wifi"]["five_ghz"] = activity.get("five_ghz", 0)
            self.status["wifi"]["adhoc"] = activity.get("adhoc", 0)

    # ------------------------------------------------------------------
    # Housekeeping and snapshot
    # ------------------------------------------------------------------

    def prune(self) -> None:
        timestamp = time.time()
        with self._lock:
            for key, item in list(self._video.items()):
                if timestamp - item.get("last_seen_ts", timestamp) > VIDEO_STALE_AFTER:
                    del self._video[key]
            for address, item in list(self._ble_devices.items()):
                if timestamp - item.get("last_seen_ts", timestamp) > BLE_STALE_AFTER:
                    del self._ble_devices[address]
            # Contacts are kept for the whole session so the operator can
            # review them; only their "stale" flag changes.

    def snapshot(self) -> dict[str, Any]:
        timestamp = time.time()
        with self._lock:
            drones = []
            for record in self._drones.values():
                item = {
                    key: value
                    for key, value in record.items()
                    if key
                    not in (
                        "message_types",
                        "types",
                        "track",
                        "first_seen_ts",
                        "last_seen_ts",
                        "last_alert_ts",
                    )
                }
                item["types"] = sorted(record["types"])
                item["track"] = [
                    {"ts": point["ts"], "lat": point["lat"], "lon": point["lon"], "alt": point["alt"]}
                    for point in record["track"]
                ]
                item["sources"] = dict(record["sources"])
                self_pos = self._self_position
                loc = item.get("location") or {}
                if (
                    self_pos.get("valid")
                    and self_pos.get("latitude") is not None
                    and loc.get("latitude") is not None
                    and loc.get("longitude") is not None
                ):
                    try:
                        item.update(
                            geo.position_delta(
                                self_pos["latitude"],
                                self_pos["longitude"],
                                self_pos.get("altitude_m"),
                                loc["latitude"],
                                loc["longitude"],
                                loc.get("altitude_geo_m"),
                            )
                        )
                    except Exception:
                        pass
                item["active"] = timestamp - record["last_seen_ts"] <= DRONE_STALE_AFTER
                item["age_s"] = round(timestamp - record["last_seen_ts"], 1)
                item["profile"] = device_profile.drone_profile(item)
                drones.append(item)
            drones.sort(key=lambda item: item.get("last_seen", ""), reverse=True)

            video = []
            for record in self._video.values():
                item = dict(record)
                item["profile"] = device_profile.video_profile(item)
                video.append(item)
            video.sort(key=lambda item: item.get("last_seen", ""), reverse=True)

            ble_devices = []
            for record in self._ble_devices.values():
                item = {
                    key: value
                    for key, value in record.items()
                    if key not in ("first_seen_ts", "last_seen_ts")
                }
                item["active"] = (
                    timestamp - record.get("last_seen_ts", timestamp) <= BLE_STALE_AFTER
                )
                item["age_s"] = round(
                    timestamp - record.get("last_seen_ts", timestamp), 1
                )
                item["profile"] = device_profile.ble_profile(item)
                ble_devices.append(item)
            ble_devices.sort(
                key=lambda item: (
                    item.get("score", 0) > 0,
                    item.get("score", 0),
                    item.get("last_seen", ""),
                ),
                reverse=True,
            )
            ble_devices = ble_devices[:80]

            acoustic = dict(self._acoustic)
            acoustic["events"] = list(self._acoustic_events)
            acoustic["profile"] = device_profile.acoustic_profile(acoustic)
            rf = dict(self._rf_activity)

            active = [item for item in drones if item["active"]]
            status = {
                component: dict(value) if isinstance(value, dict) else value
                for component, value in self.status.items()
            }
            self_pos = dict(self._self_position)
            self_pos["age_s"] = (
                round(timestamp - self_pos["updated_ts"], 1)
                if self_pos.get("updated_ts")
                else None
            )
            stats = {
                "drones_total": len(drones),
                "drones_active": len(active),
                "video_candidates": len(video),
                "local_streams": len(
                    [item for item in video if item.get("kind") == "local-stream"]
                ),
                "wifi_video": len(
                    [item for item in video if item.get("kind") == "wifi-video"]
                ),
                "odid_messages": self.counters["odid_messages"],
                "ble_remote_id_hits": self.counters["ble_remote_id_hits"],
                "wifi_remote_id_hits": self.counters["wifi_remote_id_hits"],
                "alerts_sent": self.counters["alerts_sent"],
                "gps_fix": bool(self_pos.get("valid")),
                "ble_devices": len(ble_devices),
                "ble_candidates": sum(
                    1
                    for item in ble_devices
                    if item.get("score", 0) > 0 or item.get("class") != "other"
                ),
                "acoustic_blocks": self.counters["acoustic_blocks"],
                "acoustic_detections": self.counters["acoustic_detections"],
                "acoustic_score": acoustic.get("score"),
                "acoustic_active": bool(acoustic.get("active")),
                "rf_channels": rf.get("channels_seen", 0),
                "rf_five_ghz": rf.get("five_ghz", 0),
                "rf_adhoc": rf.get("adhoc", 0),
                "rf_strongest_rssi": rf.get("strongest_rssi"),
                "uptime_s": round(timestamp - self.started_at, 1),
            }

            ranged = [
                item for item in drones if item.get("distance_m") is not None
            ]
            if ranged:
                closest = min(ranged, key=lambda item: float(item["distance_m"]))
                meters = (closest.get("profile") or {}).get("meters") or {}
                proximity = meters.get("proximity") or {}
                stats["closest_id"] = closest.get("uas_id") or closest.get("id")
                stats["closest_range_m"] = round(float(closest["distance_m"]), 1)
                stats["closest_range_label"] = (meters.get("range") or {}).get("label")
                stats["closest_proximity_pct"] = proximity.get("pct")
                stats["closest_proximity_label"] = proximity.get("label")
                stats["closest_bearing_deg"] = closest.get("bearing_deg")
                stats["closest_compass"] = closest.get("compass")
                stats["closest_gauge"] = meters.get("gauge")
            else:
                stats["closest_id"] = None
                stats["closest_range_m"] = None
                stats["closest_range_label"] = None
                stats["closest_proximity_pct"] = None
                stats["closest_proximity_label"] = None
                stats["closest_bearing_deg"] = None
                stats["closest_compass"] = None
                stats["closest_gauge"] = None

            return {
                "app": "Shadow Drone Detector",
                "brand": "Shadow Striker Services",
                "version": "1.0.0",
                "generated_at": now_iso(timestamp),
                "demo": self.demo,
                "alerts_enabled": self.alerts_enabled,
                "stats": stats,
                "status": status,
                "self": self_pos,
                "drones": drones,
                "video": video,
                "ble_devices": ble_devices,
                "acoustic": acoustic,
                "rf": rf,
                "feed": list(self._feed),
                "log": list(self._log),
            }

    def export(self) -> dict[str, Any]:
        snapshot = self.snapshot()
        with self._lock:
            snapshot["raw_feed"] = list(self._feed)
        return snapshot


__all__ = ["DetectorEngine", "now_iso", "DRONE_STALE_AFTER", "VIDEO_STALE_AFTER"]
