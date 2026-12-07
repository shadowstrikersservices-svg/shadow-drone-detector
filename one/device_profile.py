"""
device_profile.py -- turn a detected contact into a "device sheet".

The dashboard lets you click a contact (or a video candidate) to see a
picture of the device class plus a spec sheet.  The specs are not invented:
they are the values the aircraft actually broadcast (ASTM F3411 Remote ID)
or the values the scanner actually observed (Wi-Fi BSS / local socket).

What this module adds on top of the raw record:

  * an illustration key for the device class (rendered as inline SVG by the
    dashboard, so there are no external image assets and it works offline)
  * a vendor hint inferred from the UAS ID / self-ID / SSID
  * grouped, human-readable spec sections
  * a short, clearly-labelled description of the aircraft class

Remote ID is self-reported and unauthenticated.  The description of a class
is general context, not a measurement of this specific aircraft.
"""

from __future__ import annotations

import math
import re
from typing import Any

import video_links

# ---------------------------------------------------------------------------
# UA type -> illustration + class description
# ---------------------------------------------------------------------------

UA_PROFILES: dict[int, dict[str, Any]] = {
    0: {
        "art": "unknown",
        "name": "None / undeclared",
        "category": "Unspecified",
        "summary": "The aircraft did not declare a UA type in its Basic ID message.",
        "traits": ["Type undocumented", "Treat as unknown airframe"],
    },
    1: {
        "art": "aeroplane",
        "name": "Aeroplane",
        "category": "Fixed wing",
        "summary": "A fixed-wing aircraft that flies forward on wing lift. Usually hand, catapult or runway launched.",
        "traits": ["Fixed wing", "Forward flight only", "No hover"],
    },
    2: {
        "art": "multirotor",
        "name": "Helicopter / Multirotor",
        "category": "Rotary wing",
        "summary": "A vertical take-off aircraft with powered rotors. Hover-capable and the most common consumer, enterprise and FPV drone class.",
        "traits": ["Vertical take-off and landing", "Hover-capable", "4+ rotors typical"],
    },
    3: {
        "art": "gyroplane",
        "name": "Gyroplane",
        "category": "Rotary wing",
        "summary": "An autogyro: an unpowered rotor provides lift while a separate propeller provides thrust.",
        "traits": ["Unpowered lift rotor", "Separate thrust propeller", "Short take-off"],
    },
    4: {
        "art": "hybrid",
        "name": "Hybrid Lift",
        "category": "Hybrid",
        "summary": "Combines multirotor hover with fixed-wing forward flight, typically by tilting rotors or adding a lift wing.",
        "traits": ["VTOL and forward flight", "Longer endurance than a pure multirotor"],
    },
    5: {
        "art": "ornithopter",
        "name": "Ornithopter",
        "category": "Flapping wing",
        "summary": "A flapping-wing aircraft. Rare outside research and small-scale demonstrations.",
        "traits": ["Flapping wings", "Uncommon"],
    },
    6: {
        "art": "glider",
        "name": "Glider",
        "category": "Fixed wing",
        "summary": "An unpowered fixed-wing aircraft that gains altitude from thermals, slope lift or a launch tow.",
        "traits": ["Unpowered", "Fixed wing", "Thermal / slope lift"],
    },
    7: {
        "art": "kite",
        "name": "Kite",
        "category": "Tethered wing",
        "summary": "A tethered aerodynamic wing kept aloft by wind.",
        "traits": ["Tethered", "Wind-dependent"],
    },
    8: {
        "art": "balloon",
        "name": "Free Balloon",
        "category": "Lighter than air",
        "summary": "An untethered lighter-than-air balloon.",
        "traits": ["Lighter than air", "Untethered", "Drifts with wind"],
    },
    9: {
        "art": "balloon",
        "name": "Captive Balloon",
        "category": "Lighter than air",
        "summary": "A tethered lighter-than-air balloon, often used for persistent observation or communications.",
        "traits": ["Lighter than air", "Tethered", "Persistent station"],
    },
    10: {
        "art": "airship",
        "name": "Airship",
        "category": "Lighter than air",
        "summary": "A powered, steerable lighter-than-air craft.",
        "traits": ["Lighter than air", "Powered and steered", "Large envelope"],
    },
    11: {
        "art": "parachute",
        "name": "Free Fall / Parachute",
        "category": "Parachute",
        "summary": "A parachute or free-fall payload rather than a powered aircraft.",
        "traits": ["Unpowered descent", "Parachute or free fall"],
    },
    12: {
        "art": "rocket",
        "name": "Rocket",
        "category": "Rocket",
        "summary": "A rocket-powered vehicle.",
        "traits": ["Rocket propulsion", "High acceleration"],
    },
    13: {
        "art": "tethered",
        "name": "Tethered Powered Aircraft",
        "category": "Tethered",
        "summary": "A powered aircraft tied to a ground station by a tether that can carry power and/or data.",
        "traits": ["Tethered", "Persistent power possible", "Limited radius"],
    },
    14: {
        "art": "ground",
        "name": "Ground Obstacle",
        "category": "Ground",
        "summary": "A ground-based object or vehicle broadcasting Remote ID, not an airborne aircraft.",
        "traits": ["Not airborne", "Ground station or vehicle"],
    },
    15: {
        "art": "other",
        "name": "Other",
        "category": "Unspecified",
        "summary": "The aircraft declared a type outside the standard table, or a catch-all 'other'.",
        "traits": ["Type not in the standard table", "Treat as unknown airframe"],
    },
}

# ---------------------------------------------------------------------------
# Vendor hints (heuristic, from text the aircraft/SSID broadcasts)
# ---------------------------------------------------------------------------

VENDOR_HINTS: tuple[tuple[re.Pattern[str], str], ...] = tuple(
    (re.compile(pattern, re.IGNORECASE), vendor)
    for pattern, vendor in (
        (r"\bDJI\b|MAVIC|PHANTOM|INSPIRE|MATRICE|AVATA|\bMINI[ _-]?\d|TELLO|RYZE", "DJI"),
        (r"AUTEL|\bEVO[ _-]?\w*", "Autel Robotics"),
        (r"PARROT|BEBOP|ANAFI|DISCO", "Parrot"),
        (r"SKYDIO", "Skydio"),
        (r"YUNEEC|TYPHOON|MANTIS", "Yuneec"),
        (r"HUBSAN|ZINO|H501", "Hubsan"),
        (r"FIMI|XIRO", "FIMI"),
        (r"HOLY[ _-]?STONE|\bHS[0-9]{3}\b", "Holy Stone"),
        (r"WALKSNAIL|SIYI", "SIYI / Walksnail"),
        (r"EACHINE|EMAX|GEPRC|IFLIGHT|BETAFPV|BETAFLY", "FPV / custom build"),
        (r"3DR|PIXHAWK|ARDUPILOT|PX4", "Open-source / DIY"),
    )
)

CTA_SERIAL = re.compile(r"^[0-9A-Z]{20}$")

# Proximity/range visualisation.  Range uses a log scale so a drone at 50 m
# and one at 3 km are both readable on the same meter.
MAX_RANGE_M = 5000.0
RANGE_FLOOR_M = 25.0
_RANGE_DENOM = math.log10(1 + MAX_RANGE_M / RANGE_FLOOR_M)


# ---------------------------------------------------------------------------
# Formatting helpers
# ---------------------------------------------------------------------------

def _clamp(value: float) -> float:
    return round(max(0.0, min(100.0, float(value))), 1)


def range_percent(distance_m: Any) -> float | None:
    """0 % at the closest edge, 100 % at/over MAX_RANGE_M (log scale)."""
    if distance_m is None or distance_m == "":
        return None
    try:
        distance = max(0.0, float(distance_m))
    except (TypeError, ValueError):
        return None
    if distance >= MAX_RANGE_M:
        return 0.0
    pct = 100.0 * (1.0 - math.log10(1 + distance / RANGE_FLOOR_M) / _RANGE_DENOM)
    return _clamp(pct)


def signal_percent(rssi_dbm: Any) -> float | None:
    """Map -100..-30 dBm to 0..100 %."""
    if rssi_dbm is None or rssi_dbm == "":
        return None
    try:
        rssi = float(rssi_dbm)
    except (TypeError, ValueError):
        return None
    return _clamp((rssi + 100.0) * 100.0 / 70.0)


def _tone_good(pct: float | None) -> str:
    if pct is None:
        return "none"
    return "good" if pct >= 66 else "warn" if pct >= 33 else "bad"


def _tone_near(pct: float | None) -> str:
    """Tone for a range value: low range is good."""
    if pct is None:
        return "none"
    return "good" if pct <= 45 else "warn" if pct <= 75 else "bad"


def proximity_label(pct: float | None) -> str | None:
    if pct is None:
        return None
    if pct >= 80:
        return "very close"
    if pct >= 60:
        return "close"
    if pct >= 40:
        return "nearby"
    if pct >= 20:
        return "far"
    return "distant"


def signal_label(pct: float | None) -> str | None:
    if pct is None:
        return None
    if pct >= 80:
        return "excellent"
    if pct >= 60:
        return "good"
    if pct >= 40:
        return "fair"
    if pct >= 20:
        return "weak"
    return "very weak"


def _distance_label(distance_m: Any) -> str | None:
    if distance_m is None:
        return None
    try:
        metres = float(distance_m)
    except (TypeError, ValueError):
        return None
    return f"{metres / 1000:.2f} km" if metres >= 1000 else f"{metres:.0f} m"


def _range_ticks() -> list[dict[str, Any]]:
    ticks = []
    for metres, label in ((5000, "5 km"), (1000, "1 km"), (500, "500 m"), (100, "100 m"), (0, "0")):
        pct = range_percent(metres)
        ticks.append({"label": label, "pct": pct})
    return ticks


def drone_meters(drone: dict[str, Any]) -> dict[str, Any]:
    """Build the proximity/range/signal meters for one contact.

    Range needs your own GPS fix.  Without it, proximity falls back to RSSI
    and the gauge switches to signal strength, clearly marked as such.
    """
    distance = drone.get("distance_m")
    range_pct = range_percent(distance)

    rssi = drone.get("rssi")
    if rssi is None:
        for detail in (drone.get("sources") or {}).values():
            if detail.get("rssi") is not None:
                rssi = detail["rssi"]
                break
    signal_pct = signal_percent(rssi)

    meters: dict[str, Any] = {
        "range": {
            "available": range_pct is not None,
            "value_m": round(float(distance), 1) if range_pct is not None else None,
            "label": _distance_label(distance),
            "max_m": MAX_RANGE_M,
            "pct": range_pct,
            "tone": _tone_near(range_pct),
            "ticks": _range_ticks(),
        },
        "signal": {
            "dbm": round(float(rssi)) if signal_pct is not None else None,
            "pct": signal_pct,
            "label": signal_label(signal_pct),
            "tone": _tone_good(signal_pct),
        },
    }

    if range_pct is not None:
        proximity_pct = _clamp(100.0 - range_pct)
        meters["proximity"] = {
            "pct": proximity_pct,
            "label": proximity_label(proximity_pct),
            "tone": _tone_near(range_pct),
            "basis": "range",
            "detail": f"{_distance_label(distance)} away",
        }
        meters["gauge"] = {
            "mode": "range",
            "pct": range_pct,
            "value": _distance_label(distance),
            "caption": "RANGE",
            "tone": _tone_near(range_pct),
        }
    elif signal_pct is not None:
        meters["proximity"] = {
            "pct": signal_pct,
            "label": proximity_label(signal_pct),
            "tone": _tone_good(signal_pct),
            "basis": "signal",
            "detail": f"signal only · {round(float(rssi))} dBm",
        }
        meters["gauge"] = {
            "mode": "signal",
            "pct": signal_pct,
            "value": f"{round(float(rssi))} dBm",
            "caption": "SIGNAL",
            "tone": _tone_good(signal_pct),
        }
    else:
        meters["proximity"] = {
            "pct": None,
            "label": None,
            "tone": "none",
            "basis": "none",
            "detail": "no range or signal",
        }
        meters["gauge"] = None

    elevation = drone.get("elevation_deg")
    if elevation is not None:
        try:
            angle = max(-90.0, min(90.0, float(elevation)))
            meters["elevation"] = {
                "deg": round(angle, 1),
                "pct": _clamp((angle + 90.0) / 1.8),
            }
        except (TypeError, ValueError):
            pass
    return meters


def _num(value: Any, unit: str = "", digits: int = 1) -> str | None:
    if value is None or value == "":
        return None
    try:
        number = float(value)
    except (TypeError, ValueError):
        return None
    text = f"{number:.{digits}f}" if digits else f"{number:.0f}"
    return f"{text} {unit}".strip()


def _speed(value: Any) -> str | None:
    if value is None:
        return None
    try:
        mps = float(value)
    except (TypeError, ValueError):
        return None
    return f"{mps:.1f} m/s ({mps * 3.6:.0f} km/h)"


def _vertical_speed(value: Any) -> str | None:
    if value is None:
        return None
    try:
        mps = float(value)
    except (TypeError, ValueError):
        return None
    sign = "+" if mps > 0 else ""
    return f"{sign}{mps:.1f} m/s"


def _coords(latitude: Any, longitude: Any) -> str | None:
    if latitude is None or longitude is None:
        return None
    try:
        return f"{float(latitude):.6f}, {float(longitude):.6f}"
    except (TypeError, ValueError):
        return None


def _range(drone: dict[str, Any]) -> str | None:
    distance = drone.get("distance_m")
    if distance is None:
        return None
    try:
        metres = float(distance)
    except (TypeError, ValueError):
        return None
    compass = drone.get("compass") or ""
    bearing = drone.get("bearing_deg")
    where = f"{metres / 1000:.2f} km" if metres >= 1000 else f"{metres:.0f} m"
    if compass:
        where += f" {compass}"
    if bearing is not None:
        try:
            where += f" ({float(bearing):.0f}°)"
        except (TypeError, ValueError):
            pass
    return where


def _signal_quality(rssi: Any) -> str | None:
    if rssi is None:
        return None
    try:
        value = float(rssi)
    except (TypeError, ValueError):
        return None
    if value >= -50:
        band = "excellent"
    elif value >= -60:
        band = "good"
    elif value >= -70:
        band = "fair"
    elif value >= -80:
        band = "weak"
    else:
        band = "very weak"
    return f"{value:.0f} dBm · {band}"


def _oui(bssid: str | None) -> str:
    if not bssid:
        return ""
    return bssid.replace("-", ":").upper()[:8]


def _section(title: str, rows: list[tuple[str, Any]]) -> dict[str, Any] | None:
    clean = [
        {"label": label, "value": value}
        for label, value in rows
        if value is not None and value != "" and value != []
    ]
    if not clean:
        return None
    return {"title": title, "rows": clean}


def _sections(*sections: dict[str, Any] | None) -> list[dict[str, Any]]:
    return [section for section in sections if section]


# ---------------------------------------------------------------------------
# Public helpers
# ---------------------------------------------------------------------------

def ua_profile(ua_type: Any) -> dict[str, Any]:
    try:
        key = int(ua_type)
    except (TypeError, ValueError):
        key = 15
    return UA_PROFILES.get(key, UA_PROFILES[15])


def infer_vendor(*values: Any) -> tuple[str | None, str | None]:
    """Return ``(vendor, matched_text)`` from broadcast text, or ``(None, None)``."""
    haystack = " | ".join(str(value) for value in values if value)
    if not haystack:
        return None, None
    for pattern, vendor in VENDOR_HINTS:
        match = pattern.search(haystack)
        if match:
            return vendor, match.group(0)
    return None, None


def drone_profile(drone: dict[str, Any]) -> dict[str, Any]:
    """Build the device-sheet payload for one Remote ID contact."""
    profile = ua_profile(drone.get("ua_type"))
    location = drone.get("location") or {}
    system = drone.get("system") or {}
    sources = drone.get("sources") or {}

    vendor, evidence = infer_vendor(
        drone.get("uas_id"),
        drone.get("self_id"),
        drone.get("operator_id"),
        drone.get("name"),
    )

    uas_id = drone.get("uas_id") or drone.get("id")
    identity = _section(
        "Identity",
        [
            ("UAS ID", uas_id),
            ("ID type", drone.get("id_type_name")),
            ("UA type", drone.get("ua_type_name") or profile["name"]),
            ("Operator ID", drone.get("operator_id")),
            ("Self-ID", drone.get("self_id")),
            ("Self-ID type", drone.get("description_type")),
            ("Vendor hint", vendor),
            ("Operator location", system.get("operator_location_type_name")),
            ("Classification", system.get("classification_type_name")),
        ],
    )

    flight = _section(
        "Flight & position",
        [
            ("Status", location.get("status_name")),
            ("Position", _coords(location.get("latitude"), location.get("longitude"))),
            ("Geo altitude", _num(location.get("altitude_geo_m"), "m")),
            ("Baro altitude", _num(location.get("altitude_baro_m"), "m")),
            ("Height", _num(location.get("height_m"), "m")),
            ("Height reference", location.get("height_type_name")),
            ("Horizontal speed", _speed(location.get("speed_horizontal_mps"))),
            ("Vertical speed", _vertical_speed(location.get("speed_vertical_mps"))),
            ("Heading", _num(location.get("direction_deg"), "°", 0)),
            ("Broadcast timestamp", _num(location.get("timestamp_s"), "s", 1)),
            ("Range from you", _range(drone)),
            ("Elevation angle", _num(drone.get("elevation_deg"), "°", 0)),
            ("Vertical offset", _num(drone.get("vertical_m"), "m", 0)),
            ("Operator position", _coords(system.get("operator_latitude"), system.get("operator_longitude"))),
            ("Area radius", _num(system.get("area_radius_m"), "m", 0)),
            ("Area ceiling", _num(system.get("area_ceiling_m"), "m", 0)),
        ],
    )

    transports = []
    for source, detail in sorted(sources.items()):
        address = detail.get("address")
        transports.append(f"{source}" + (f" @ {address}" if address else ""))
    primary = next(iter(sources.values()), {}) if sources else {}

    signal = _section(
        "Signal & transport",
        [
            ("Sources", ", ".join(transports) or None),
            ("RSSI", _signal_quality(drone.get("rssi"))),
            ("Channel", primary.get("channel")),
            ("Band", primary.get("band")),
            ("Frequency", _num(primary.get("frequency_mhz"), "MHz", 0)),
        ],
    )

    timeline = _section(
        "Timeline",
        [
            ("First seen", drone.get("first_seen")),
            ("Last seen", drone.get("last_seen")),
            ("Messages", drone.get("message_count")),
            ("Message types", ", ".join(drone.get("types") or []) or None),
            ("Remote ID auth", drone.get("auth_type")),
        ],
    )

    notes = [profile["summary"]]
    if vendor:
        notes.append(
            f"Vendor '{vendor}' is a text hint from the broadcast ({evidence}), not a confirmed model."
        )
    if CTA_SERIAL.match(str(uas_id or "")):
        notes.append(
            "20-character serial: the first four characters are the ANSI/CTA-2063-A "
            "manufacturer code. This app does not map that code to a brand."
        )
    notes.append(
        "Remote ID values are self-reported by the aircraft and are not authenticated."
    )

    return {
        "sheet": "drone",
        "art": profile["art"],
        "title": uas_id,
        "subtitle": " · ".join(
            part
            for part in (
                drone.get("ua_type_name") or profile["name"],
                vendor or "Vendor unknown",
                "active" if drone.get("active") else "stale",
            )
            if part
        ),
        "badges": [
            value
            for value in (
                profile["category"],
                vendor,
                "DEMO" if drone.get("demo") else None,
            )
            if value
        ],
        "meters": drone_meters(drone),
        "sections": _sections(identity, flight, signal, timeline),
        "profile": {
            "name": profile["name"],
            "category": profile["category"],
            "summary": profile["summary"],
            "traits": profile["traits"],
        },
        "notes": notes,
    }


def video_profile(item: dict[str, Any]) -> dict[str, Any]:
    """Build the device-sheet payload for one video candidate."""
    is_local = item.get("kind") == "local-stream"
    conf = item.get("confidence") or "low"
    reasons = item.get("reasons") or []

    vendor, evidence = infer_vendor(item.get("ssid"), item.get("label"))
    oui_vendor = None
    if not vendor:
        oui = video_links.VENDOR_OUIS.get(_oui(item.get("bssid")))
        if oui:
            oui_vendor, _weight = oui
            vendor = oui_vendor
            evidence = f"MAC OUI {_oui(item.get('bssid'))}"

    if is_local:
        title = item.get("label") or "Local media stream"
        subtitle = f"{str(item.get('protocol') or '').upper()} stream · {conf} confidence"
        identity = _section(
            "Stream identity",
            [
                ("Detected as", item.get("label")),
                ("Protocol", str(item.get("protocol") or "").upper() or None),
                ("Confidence", conf),
                ("Score", item.get("score")),
                ("Media process", item.get("process")),
                ("Process ID", item.get("pid")),
            ],
        )
        endpoints = _section(
            "Endpoints",
            [
                ("Local", f"{item.get('local_address') or '?'}:{item.get('local_port') or '?'}"),
                ("Remote", f"{item.get('remote_address') or '?'}:{item.get('remote_port') or '?'}"),
                ("Peer", item.get("peer")),
            ],
        )
        radio = None
    else:
        title = item.get("ssid") or "(hidden SSID)"
        subtitle = f"Wi-Fi video candidate · {conf} confidence"
        identity = _section(
            "Identity",
            [
                ("SSID", item.get("ssid")),
                ("BSSID", item.get("bssid")),
                ("Candidate", item.get("label")),
                ("Confidence", conf),
                ("Score", item.get("score")),
                ("Vendor hint", vendor),
            ],
        )
        endpoints = None
        radio = _section(
            "Radio",
            [
                ("Band", item.get("band")),
                ("Channel", item.get("channel")),
                ("Frequency", _num(item.get("frequency_mhz"), "MHz", 0)),
                ("RSSI", _signal_quality(item.get("rssi_dbm"))),
                ("BSS type", {2: "Ad-hoc / IBSS", 1: "Infrastructure"}.get(item.get("bss_type"))),
                ("Privacy", "Encrypted" if item.get("privacy") else ("Open" if item.get("privacy") is not None else None)),
            ],
        )

    detection = _section(
        "Detection",
        [
            ("Reasons", "; ".join(reasons) or None),
            ("Sightings", item.get("sightings")),
            ("Source", item.get("source")),
            ("First seen", item.get("first_seen")),
            ("Last seen", item.get("last_seen")),
        ],
    )

    notes = []
    if is_local:
        notes.append(
            "A matching socket is a hint that a media stream may be present on this PC; "
            "no payload is captured or decoded."
        )
    else:
        notes.append(
            "A Wi-Fi candidate means a video link is probably present. "
            "The app does not join, decrypt or capture the stream."
        )
    if vendor and not is_local:
        notes.append(f"Vendor '{vendor}' inferred from {evidence}.")
    elif vendor and is_local:
        notes.append(f"Vendor '{vendor}' inferred from {evidence}.")
    notes.append("Detection is passive and heuristic; it is not proof of a specific device model.")

    return {
        "sheet": "video",
        "art": "stream" if is_local else "camera",
        "title": title,
        "subtitle": subtitle,
        "badges": [value for value in (conf, vendor, "local" if is_local else "wi-fi") if value],
        "meters": None,
        "sections": _sections(identity, endpoints, radio, detection),
        "profile": {
            "name": "Local media stream" if is_local else "Wi-Fi video link",
            "category": "Local socket" if is_local else "Radio fingerprint",
            "summary": (
                "A TCP/UDP endpoint on this PC that matches media ports or media processes."
                if is_local
                else "An 802.11 BSS whose SSID, vendor OUI, band or ad-hoc mode matches known "
                "drone video-link fingerprints."
            ),
            "traits": (
                ["Local endpoint", "Port/process match", "No payload captured"]
                if is_local
                else ["Wi-Fi BSS", "Passive fingerprint", "Stream not decoded"]
            ),
        },
        "notes": notes,
    }


def ble_profile(item: dict[str, Any]) -> dict[str, Any]:
    """Build the device-sheet payload for one BLE advertiser."""
    kind = item.get("class") or "other"
    label = item.get("label") or "Bluetooth device"
    name = item.get("name") or "(no local name)"
    confidence = item.get("confidence") or "low"
    score = item.get("score")
    reasons = item.get("reasons") or []

    art = {
        "remote-id": "beacon",
        "drone": "multirotor",
        "controller": "controller",
        "goggle": "goggle",
        "adjacent": "bluetooth",
        "other": "bluetooth",
    }.get(kind, "bluetooth")

    identity = _section(
        "Identity",
        [
            ("Name", item.get("name")),
            ("Address", item.get("address")),
            ("Classification", label),
            ("Class", kind),
            ("Vendor hint", item.get("vendor")),
            ("Confidence", confidence),
            ("Score", score),
        ],
    )
    radio = _section(
        "Radio",
        [
            ("RSSI", _signal_quality(item.get("rssi_dbm"))),
            ("Service UUIDs", ", ".join(item.get("services") or []) or None),
            ("Company IDs", ", ".join(item.get("company_ids") or []) or None),
        ],
    )
    detection = _section(
        "Observation",
        [
            ("Reasons", "; ".join(reasons) or None),
            ("Sightings", item.get("sightings")),
            ("Active", "yes" if item.get("active") else "no"),
            ("First seen", item.get("first_seen")),
            ("Last seen", item.get("last_seen")),
        ],
    )

    meters = None
    signal = signal_percent(item.get("rssi_dbm"))
    if signal is not None or score:
        meters = {
            "gauge": None,
            "signal": (
                {
                    "dbm": item.get("rssi_dbm"),
                    "pct": signal,
                    "tone": _tone_good(signal),
                    "label": signal_label(signal),
                }
                if signal is not None
                else None
            ),
            "proximity": None,
            "elevation": None,
            "score": {
                "pct": _clamp(float(score or 0) * 10.0),
                "label": f"{score}/10 classification weight",
                "tone": "warn" if (score or 0) >= 4 else "info",
            },
        }

    kind_notes = {
        "remote-id": "This advertiser broadcasts the ASTM F3411 Remote ID service UUID 0xFFFA.",
        "drone": "The name or manufacturer data matches a known drone brand.",
        "controller": "The name matches controller or RC-link vocabulary; it may be a handset, not an aircraft.",
        "goggle": "The name matches FPV goggle vocabulary; goggles normally sit with the operator.",
        "adjacent": "Drone-adjacent Bluetooth traffic was seen, but the class is not confirmed.",
    }
    notes = [kind_notes.get(kind, "A BLE advertiser with no drone-specific markers.")]
    notes.append(
        "Classification uses the advertised name, service UUIDs and manufacturer data. "
        "It is a heuristic hint, not proof of a model, and pairing is never attempted."
    )

    return {
        "sheet": "ble",
        "art": art,
        "title": name,
        "subtitle": f"{label} · {confidence} confidence",
        "badges": [value for value in (confidence, item.get("vendor"), kind, "demo" if item.get("demo") else None) if value],
        "meters": meters,
        "sections": _sections(identity, radio, detection),
        "profile": {
            "name": label,
            "category": "BLE advertiser",
            "summary": (
                "A Bluetooth Low Energy device observed passively through the PC's built-in "
                "radio. Drone-adjacent classes are ranked above generic advertisers."
            ),
            "traits": ["BLE advertisement", "Name/ID heuristic", "Never connected"],
        },
        "notes": notes,
    }


def acoustic_profile(item: dict[str, Any]) -> dict[str, Any]:
    """Build the device-sheet payload for the microphone presence sensor."""
    result = item or {}
    score = result.get("score")
    active = bool(result.get("active"))
    confidence = result.get("confidence") or "low"
    f0 = result.get("f0_hz")
    events = result.get("events") or []

    analysis = _section(
        "Acoustic analysis",
        [
            ("Blade-pass tone", _num(f0, "Hz", 1)),
            ("Harmonics", ", ".join(str(h) for h in (result.get("harmonics_hz") or [])) or None),
            ("Harmonic ratio", _num(result.get("harmonic_ratio"), "", 2)),
            ("Broadband ratio", _num(result.get("broadband_ratio"), "", 2)),
            ("Prominence", _num(result.get("prominence_db"), "dB", 1)),
            ("Signal-to-noise", _num(result.get("snr_db"), "dB", 1)),
            ("Input level", _num(result.get("level_db"), "dBFS", 1)),
            ("Tone stability", _num(result.get("f0_stability"), "", 2)),
            ("Frames", result.get("frame_count")),
        ],
    )
    receiver = _section(
        "Receiver",
        [
            ("Microphone", result.get("device")),
            ("Sample rate", _num(result.get("sample_rate"), "Hz", 0)),
            ("Latest block", result.get("updated")),
            ("Detections this session", len(events)),
        ],
    )
    state = _section(
        "State",
        [
            ("Score", f"{score}/10" if score is not None else None),
            ("Active hint", "yes" if active else "no"),
            ("Confidence", confidence),
        ],
    )

    meters = None
    if score is not None:
        pct = _clamp(float(score) * 10.0)
        meters = {
            "gauge": {
                "pct": pct,
                "value": f"{score}/10",
                "caption": "acoustic hint",
                "tone": "bad" if pct >= 70 else "warn" if pct >= 45 else "info",
            },
            "signal": None,
            "proximity": None,
            "elevation": None,
        }

    notes = [
        "The microphone scores a stable low-frequency harmonic series typical of propellers. "
        "No audio is recorded, stored or transmitted; only spectral numbers leave the analyser.",
        "Fans, engines, speech and music can imitate parts of the pattern, so this is a "
        "presence hint rather than an identification.",
    ]

    return {
        "sheet": "acoustic",
        "art": "acoustic",
        "title": "Acoustic presence hint",
        "subtitle": (
            f"Score {score}/10 · {confidence} confidence"
            if score is not None
            else "Microphone idle"
        ),
        "badges": [value for value in (confidence, "microphone", "passive") if value],
        "meters": meters,
        "sections": _sections(state, analysis, receiver),
        "profile": {
            "name": "PC microphone sensor",
            "category": "Acoustic analysis",
            "summary": (
                "A spectral analyser on the built-in microphone. It reports whether a "
                "propeller-like harmonic tone is present, without identifying an aircraft."
            ),
            "traits": ["No SDR", "Built-in mic", "No audio stored"],
        },
        "notes": notes,
    }


__all__ = [
    "UA_PROFILES",
    "VENDOR_HINTS",
    "MAX_RANGE_M",
    "ua_profile",
    "infer_vendor",
    "drone_meters",
    "range_percent",
    "signal_percent",
    "proximity_label",
    "signal_label",
    "drone_profile",
    "video_profile",
    "ble_profile",
    "acoustic_profile",
]
