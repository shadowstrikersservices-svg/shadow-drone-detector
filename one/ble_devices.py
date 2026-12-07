"""
ble_devices.py -- classify every BLE advertiser, not just Remote ID.

The BLE radio already sees every advertisement; the Remote ID scanner only
decoded the 0xFFFA service data.  This module looks at the local name,
service UUIDs and manufacturer data of all advertisers to flag drone
controllers, FPV goggles, aircraft and Remote ID broadcasters.

Classification is a text/ID heuristic, not a fingerprint database: it is a
hint that a device is drone-adjacent, not proof of a model.  Manufacturer
company IDs are reported verbatim rather than mapped to brands, because the
same chipset appears in many products.
"""

from __future__ import annotations

import re
from typing import Any

ODID_UUID = "0000fffa-0000-1000-8000-00805f9b34fb"

# (regex, class, label, vendor, weight)
NAME_RULES: tuple[tuple[re.Pattern[str], str, str, str | None, int], ...] = tuple(
    (re.compile(pattern, re.IGNORECASE), kind, label, vendor, weight)
    for pattern, kind, label, vendor, weight in (
        (r"REMOTE[ _-]?ID", "remote-id", "Remote ID broadcaster", None, 5),
        (r"\b(GOGGLE|VRX|FPV[ _-]?GOGGLE|HEADSET)\b", "goggle", "FPV goggles", None, 5),
        (
            r"\b(RC[ _-]?N?\d?|CONTROLLER|REMOTE[ _-]?CONTROL|\bTX\b)\b",
            "controller",
            "Drone controller",
            None,
            4,
        ),
        (
            r"\b(DJI|MAVIC|PHANTOM|INSPIRE|MATRICE|AVATA|MINI[ _-]?\d|TELLO)\b",
            "drone",
            "DJI aircraft/controller",
            "DJI",
            4,
        ),
        (r"\b(AUTEL|EVO)\b", "drone", "Autel aircraft/controller", "Autel", 4),
        (r"\b(PARROT|BEBOP|ANAFI)\b", "drone", "Parrot aircraft", "Parrot", 4),
        (r"\b(SKYDIO)\b", "drone", "Skydio aircraft", "Skydio", 4),
        (r"\b(YUNEEC|TYPHOON)\b", "drone", "Yuneec aircraft", "Yuneec", 3),
        (r"\b(HUBSAN|FIMI|HOLY[ _-]?STONE)\b", "drone", "Consumer drone", None, 3),
        (r"\b(FPV|VTX|DRONE|QUAD|UAV)\b", "adjacent", "Drone-adjacent device", None, 2),
        (r"\b(ELRS|CROSSFIRE|TBS|TANGENT)\b", "controller", "RC link / transmitter", None, 3),
    )
)

MANUFACTURER_HINTS = tuple(
    (hint, label, vendor)
    for hint, label, vendor in (
        ("DJI", "DJI manufacturer data", "DJI"),
        ("MAVIC", "DJI aircraft manufacturer data", "DJI"),
        ("TELLO", "Ryze/DJI manufacturer data", "DJI"),
        ("AUTEL", "Autel manufacturer data", "Autel"),
        ("PARROT", "Parrot manufacturer data", "Parrot"),
        ("SKYDIO", "Skydio manufacturer data", "Skydio"),
        ("FPV", "FPV manufacturer data", None),
        ("ELRS", "ExpressLRS manufacturer data", None),
    )
)

REMOTE_ID_SERVICES = {ODID_UUID, "fffa", "0000fffa"}
DRONE_LINK_SERVICES = {
    "ffe0",
    "ffe1",
    "ffe5",
    "fff0",
    "fff1",
    "fff2",
    "fff3",
    "fff4",
    "fff5",
    "fffa",
}


def _normalize_uuid(value: Any) -> str:
    return str(value).lower()


def _uuid_short(value: str) -> str:
    if value.startswith("0000") and len(value) >= 8:
        return value[4:8]
    return value


def _manufacturer_text(manufacturer_data: dict[Any, Any] | None) -> str:
    if not manufacturer_data:
        return ""
    parts: list[str] = []
    for value in manufacturer_data.values():
        try:
            raw = bytes(value)
        except Exception:
            continue
        parts.append(raw.decode("latin-1", errors="ignore"))
    return " ".join(parts)


def classify_ble_device(
    name: str | None = None,
    manufacturer_data: dict[Any, Any] | None = None,
    service_uuids: list[Any] | None = None,
    rssi: int | None = None,
) -> dict[str, Any]:
    """Return a classification dictionary for one BLE advertiser."""
    display_name = (name or "").strip()
    services = [_normalize_uuid(uuid) for uuid in (service_uuids or [])]
    shorts = {_uuid_short(uuid) for uuid in services}
    manufacturer_text = _manufacturer_text(manufacturer_data)
    haystack = f"{display_name} {manufacturer_text}".strip()

    reasons: list[str] = []
    kind = "other"
    label = "Bluetooth device"
    vendor: str | None = None
    score = 0

    if REMOTE_ID_SERVICES & set(services) or "fffa" in shorts:
        reasons.append("Advertises ASTM Remote ID service 0xFFFA")
        kind, label, score = "remote-id", "Remote ID broadcaster", 8

    if haystack:
        for pattern, rule_kind, rule_label, rule_vendor, weight in NAME_RULES:
            if pattern.search(haystack):
                # Keep a stronger Remote ID classification.
                if kind == "remote-id" and rule_kind != "remote-id":
                    reasons.append(rule_label)
                    score += 1
                    continue
                kind, label, vendor = rule_kind, rule_label, rule_vendor
                score += weight
                reasons.append(f"Name/manufacturer matches {rule_label}")
                break

    if not reasons:
        upper = manufacturer_text.upper()
        for hint, hint_label, hint_vendor in MANUFACTURER_HINTS:
            if hint in upper:
                kind, label, vendor = "adjacent", hint_label, hint_vendor
                score += 3
                reasons.append(hint_label)
                break

    if kind in ("controller", "goggle") and vendor is None:
        upper = haystack.upper()
        if "DJI" in upper or "MAVIC" in upper:
            vendor = "DJI"
        elif "AUTEL" in upper:
            vendor = "Autel"
        elif "PARROT" in upper:
            vendor = "Parrot"

    if kind != "remote-id" and shorts & DRONE_LINK_SERVICES and score:
        score += 1
        reasons.append("Uses a common drone serial/video service UUID")

    if rssi is not None and score:
        try:
            value = int(rssi)
            if value >= -50:
                score += 2
                reasons.append(f"Strong RSSI {value} dBm")
            elif value >= -65:
                score += 1
        except (TypeError, ValueError):
            pass

    confidence = "high" if score >= 8 else "medium" if score >= 4 else "low"
    company_ids = []
    for company in (manufacturer_data or {}):
        try:
            company_ids.append(f"0x{int(company):04X}")
        except (TypeError, ValueError):
            continue

    return {
        "class": kind,
        "label": label,
        "vendor": vendor,
        "score": score,
        "confidence": confidence,
        "reasons": reasons,
        "services": services[:12],
        "company_ids": company_ids[:8],
    }


__all__ = [
    "NAME_RULES",
    "MANUFACTURER_HINTS",
    "classify_ble_device",
    "ODID_UUID",
]
