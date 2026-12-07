"""The current 5D box, fed by Remote ID and by the Windows radar."""

from __future__ import annotations

import hashlib
import threading
import time
from typing import Any

_KINDS = {
    "submarine": ("sub", "sub.jpg", "sea", 0.16),
    "sea": ("water vehicle", "boat.jpg", "sea", 0.16),
    "land": ("vehicle", "hmmwv.jpg", "ground", 0.50),
    "weather-balloon": ("sky object", "balloon.jpg", "air", 0.84),
    "jet": ("aircraft", "f16.jpg", "air", 0.84),
    "airplane": ("aircraft", "cessna.jpg", "air", 0.84),
    "drone-mesh": ("drone", "mesh.jpg", "air", 0.84),
    "drone": ("drone", "mavic.jpg", "air", 0.84),
}

_UA_KIND = {
    1: "airplane",
    3: "airplane",
    6: "airplane",
    8: "weather-balloon",
    9: "weather-balloon",
    10: "weather-balloon",
}


def classify_name(text: str | None) -> str | None:
    name = (text or "").lower()
    if not name:
        return None
    if any(mark in name for mark in ("submarine", "u-boat", "uboat", "ssn-", "ssbn")) or _token(name, "sub"):
        return "submarine"
    if any(mark in name for mark in ("boat", "ship", "vessel", "yacht", "harbor", "harbour")):
        return "sea"
    if any(mark in name for mark in ("hmmwv", "humvee", "tank", "stryker", "bradley", "truck")):
        return "land"
    if any(mark in name for mark in ("balloon", "aerostat", "airship", "blimp")):
        return "weather-balloon"
    if any(mark in name for mark in ("f-16", "f16", "fighter", "jet")):
        return "jet"
    if any(mark in name for mark in ("cessna", "airplane", "aircraft", "plane")):
        return "airplane"
    if "mesh" in name:
        return "drone-mesh"
    if any(mark in name for mark in ("dji", "mavic", "drone", "uas", "skydio", "autel")):
        return "drone"
    return None


def _token(name: str, word: str) -> bool:
    padded = f" {name.replace('-', ' ').replace('_', ' ')} "
    return f" {word} " in padded


class RadarBoard:
    """Holds ping bars, the latest Windows radar post, and radio names for the box."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self.ping_speed = (6000 - 3000) / 4400
        self.echo_sensitivity = 0.55
        self.echo_detected = False
        self.echo_meters: float | None = None
        self.route = "AUX speaker and mic jack stay shared"
        self._networks: dict[str, dict[str, Any]] = {}
        self._current: dict[str, Any] | None = None
        self._current_at = 0.0

    def set_bars(self, ping_speed: float | None = None, echo_sensitivity: float | None = None) -> None:
        with self._lock:
            if ping_speed is not None:
                self.ping_speed = _clamp(ping_speed)
            if echo_sensitivity is not None:
                self.echo_sensitivity = _clamp(echo_sensitivity)

    def note(self, bss: dict[str, Any]) -> None:
        key = str(bss.get("bssid") or bss.get("ssid") or "")
        if not key:
            return
        with self._lock:
            self._networks[key] = dict(bss)

    def note_current(self, payload: dict[str, Any]) -> None:
        with self._lock:
            self._current = payload
            self._current_at = time.time()
            if payload.get("route"):
                self.route = str(payload["route"])
            if payload.get("pingSpeed") is not None:
                self.ping_speed = _clamp(payload["pingSpeed"])
            if payload.get("echoSensitivity") is not None:
                self.echo_sensitivity = _clamp(payload["echoSensitivity"])
            if "echoDetected" in payload:
                self.echo_detected = bool(payload.get("echoDetected"))
            if payload.get("echoRangeMeters") is not None:
                self.echo_meters = float(payload["echoRangeMeters"])

    def set_echo(self, detected: bool, meters: float | None) -> None:
        with self._lock:
            self.echo_detected = detected
            self.echo_meters = meters

    def view(self, snapshot: dict[str, Any]) -> dict[str, Any]:
        with self._lock:
            speed = self.ping_speed
            sensitivity = self.echo_sensitivity
            route = self.route
            echo_detected = self.echo_detected
            echo_meters = self.echo_meters
            networks = list(self._networks.values())
            current = self._current if time.time() - self._current_at < 8.0 else None

        contacts: list[dict[str, Any]] = []
        seen: set[str] = set()
        if current:
            for item in current.get("contacts") or []:
                card = _from_current(item)
                if card:
                    contacts.append(card)
                    seen.add(_key(card))
            if current.get("echoDetected") is not None:
                echo_detected = bool(current.get("echoDetected"))
            if current.get("echoRangeMeters") is not None:
                echo_meters = float(current["echoRangeMeters"])

        for drone in snapshot.get("drones") or []:
            card = _from_drone(drone, echo_detected, echo_meters)
            if card and _key(card) not in seen:
                contacts.append(card)
                seen.add(_key(card))

        if not current:
            named = {str(card.get("ssid") or "").lower() for card in contacts}
            for network in networks:
                card = _from_network(network, echo_detected, echo_meters)
                if card and _key(card) not in seen and str(card.get("ssid") or "").lower() not in named:
                    contacts.append(card)
                    seen.add(_key(card))

        return {
            "pingSpeed": round(speed, 3),
            "echoSensitivity": round(sensitivity, 3),
            "pingIntervalMs": round(6000 - speed * 4400),
            "sweepMs": round(7000 - speed * 5400),
            "echoDetected": echo_detected,
            "echoRangeMeters": echo_meters,
            "route": route,
            "contacts": contacts[:12],
        }


def _from_current(item: dict[str, Any]) -> dict[str, Any] | None:
    kind = str(item.get("kind") or "drone")
    word, photo, _domain, z = _KINDS.get(kind, _KINDS["drone"])
    word = item.get("word") or word
    photo = item.get("photo") or photo
    column = item.get("cellColumn")
    row = item.get("cellRow")
    if isinstance(column, int) and isinstance(row, int) and column >= 0 and row >= 0:
        x = column / 11.0
        y = row / 11.0
    else:
        x, y = _lane(str(item.get("ssid") or ""), str(item.get("bssid") or ""))
    domain = str(item.get("domain") or _domain)
    z = {"sea": 0.16, "ground": 0.50, "air": 0.84}.get(domain, z)
    return _card(
        kind=kind,
        word=str(word),
        photo=str(photo),
        ssid=str(item.get("ssid") or item.get("name") or ""),
        bssid=str(item.get("bssid") or ""),
        signal=item.get("signal"),
        range_m=item.get("rangeMeters"),
        domain=domain,
        pinned=bool(item.get("pinned")),
        why=str(item.get("why") or "current radar"),
        x=x,
        y=y,
        z=z,
    )


def _from_drone(drone: dict[str, Any], echo: bool, echo_meters: float | None) -> dict[str, Any] | None:
    name = str(drone.get("name") or drone.get("uas_id") or "")
    kind = classify_name(name) or _UA_KIND.get(int(drone.get("ua_type") or 0), "drone")
    word, photo, domain, z = _KINDS.get(kind, _KINDS["drone"])
    distance = drone.get("distance_m")
    x, y = _lane(name, str(drone.get("transport") or ""))
    pinned = bool(drone.get("remote_id")) and _agrees(distance, echo, echo_meters)
    return _card(
        kind=kind,
        word=word,
        photo=photo,
        ssid=name,
        bssid=str(drone.get("transport") or ""),
        signal=drone.get("rssi"),
        range_m=distance,
        domain=domain,
        pinned=pinned,
        why="Remote ID",
        x=x,
        y=y,
        z=z,
    )


def _from_network(network: dict[str, Any], echo: bool, echo_meters: float | None) -> dict[str, Any] | None:
    ssid = str(network.get("ssid") or "")
    kind = classify_name(ssid)
    if kind is None:
        return None
    word, photo, domain, z = _KINDS[kind]
    rssi = network.get("rssi_dbm")
    distance = _rssi_range(rssi)
    x, y = _lane(ssid, str(network.get("bssid") or ""))
    return _card(
        kind=kind,
        word="possible drone",
        photo=photo,
        ssid=ssid,
        bssid=str(network.get("bssid") or ""),
        signal=rssi,
        range_m=distance,
        domain=domain,
        pinned=_agrees(distance, echo, echo_meters),
        why="possible drone",
        x=x,
        y=y,
        z=z,
    )


def _card(**fields: Any) -> dict[str, Any]:
    reading = 1.0 if fields["pinned"] else 0.62
    fields["w"] = reading
    fields["reading"] = f"{reading:.2f}"
    if isinstance(fields.get("range_m"), (int, float)):
        fields["range_m"] = round(float(fields["range_m"]), 1)
    return fields


def _agrees(distance: Any, echo: bool, echo_meters: float | None) -> bool:
    if not echo or echo_meters is None or not isinstance(distance, (int, float)):
        return False
    return abs(float(distance) - float(echo_meters)) <= 80.0


def _rssi_range(rssi: Any) -> float | None:
    if not isinstance(rssi, (int, float)):
        return None
    return round(max(5.0, min(257.0, (abs(float(rssi)) - 30.0) * 4.0)), 1)


def _lane(ssid: str, bssid: str) -> tuple[float, float]:
    digest = hashlib.sha256(f"{ssid}|{bssid}".encode("utf-8")).digest()
    x = 0.16 + (digest[0] / 255.0) * 0.68
    y = 0.16 + (digest[1] / 255.0) * 0.68
    return x, y


def _key(card: dict[str, Any]) -> str:
    return f"{card.get('ssid')}|{card.get('bssid')}".lower()


def _clamp(value: Any) -> float:
    try:
        number = float(value)
    except (TypeError, ValueError):
        return 0.0
    return max(0.0, min(1.0, number))
