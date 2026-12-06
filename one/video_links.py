"""Drone video-link fingerprints from a Wi-Fi BSS."""

from __future__ import annotations

import re
from typing import Any

VENDOR_OUIS = {
    "60:60:1F": ("DJI", 4),
    "34:D2:62": ("DJI", 4),
    "48:1C:B9": ("DJI", 4),
    "A0:14:3D": ("Autel", 3),
    "E0:B9:4D": ("Skydio", 3),
    "90:03:B7": ("Parrot", 3),
}

_DRONE_NAME = re.compile(
    r"dji|mavic|mini\s?\d|fpv|drone|uas|skydio|autel|parrot|anafi|remote[\s\-]?id",
    re.IGNORECASE,
)


def classify_bss(bss: dict[str, Any]) -> dict[str, Any] | None:
    ssid = str(bss.get("ssid") or "")
    bssid = str(bss.get("bssid") or "")
    reasons: list[str] = []
    score = 0
    if _DRONE_NAME.search(ssid):
        score += 4
        reasons.append("drone video name")
    oui = bssid[:8].upper()
    vendor = VENDOR_OUIS.get(oui)
    if vendor:
        score += vendor[1]
        reasons.append(f"{vendor[0]} OUI")
    if bss.get("has_remote_id"):
        score += 5
        reasons.append("Remote ID beacon")
    if bss.get("bss_type") == 2:
        score += 1
        reasons.append("ad-hoc")
    if score < 3:
        return None
    if score >= 7:
        confidence = "high"
    elif score >= 4:
        confidence = "medium"
    else:
        confidence = "low"
    return {
        "key": f"wifi:{(bssid or ssid or 'hidden').lower()}",
        "label": ssid or "hidden drone link",
        "kind": "wifi-video",
        "ssid": ssid,
        "bssid": bssid,
        "rssi_dbm": bss.get("rssi_dbm"),
        "channel": bss.get("channel"),
        "band": bss.get("band"),
        "score": score,
        "confidence": confidence,
        "reasons": reasons,
    }
