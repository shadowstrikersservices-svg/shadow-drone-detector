"""
dot11.py -- pure-Python radiotap + 802.11 frame parser for monitor-mode
capture.

This is the piece that lets the detector read *raw* Wi-Fi frames (beacons,
probe responses, probe requests, action frames) when the adapter is in
monitor mode, instead of relying on the Windows scan API.  It is transport
agnostic: feed it frames from a Linux AF_PACKET monitor socket, from Npcap,
or from a saved pcap.

The parser extracts:

  * radiotap channel frequency and antenna signal (RSSI)
  * 802.11 frame type/subtype and addresses
  * SSID, capability, beacon interval, rates, privacy
  * ASTM F3411 Remote ID vendor IEs (OUI FA:0B:BC, type 0x0D), decoded with
    the same ``odid`` module used by the BLE and Windows paths
  * NAN / action-frame presence (flagged; NAN payload is not decoded here)

All functions are unit-tested with synthetic frames.
"""

from __future__ import annotations

import struct
from typing import Any

import odid

# 802.11 frame types
FRAME_MANAGEMENT = 0
FRAME_CONTROL = 1
FRAME_DATA = 2
FRAME_EXTENSION = 3

SUBTYPE_BEACON = 8
SUBTYPE_PROBE_RESPONSE = 5
SUBTYPE_PROBE_REQUEST = 4
SUBTYPE_ACTION = 13
SUBTYPE_ACTION_NO_ACK = 14

_SUBTYPE_NAMES = {
    0: "association request",
    1: "association response",
    2: "reassociation request",
    3: "reassociation response",
    4: "probe request",
    5: "probe response",
    8: "beacon",
    9: "ATIM",
    10: "disassociation",
    11: "authentication",
    12: "deauthentication",
    13: "action",
    14: "action no ack",
}

# Radiotap present-bit -> (alignment, size)
_RADIOTAP_FIELDS = {
    0: (8, 8),    # TSFT
    1: (1, 1),    # flags
    2: (1, 1),    # rate
    3: (2, 4),    # channel (freq u16, flags u16)
    4: (2, 2),    # FHSS
    5: (1, 1),    # dBm antenna signal
    6: (1, 1),    # dBm antenna noise
    7: (2, 2),    # lock quality
    8: (2, 2),    # tx attenuation
    9: (2, 2),    # dB tx attenuation
    10: (1, 1),   # dBm tx power
    11: (1, 1),   # antenna
    12: (1, 1),   # dB antenna signal
    13: (1, 1),   # dB antenna noise
    14: (2, 2),   # rx flags
    15: (2, 2),   # tx flags
    16: (1, 1),   # RTS retries
    17: (1, 1),   # data retries
    18: (4, 8),   # xchannel
    19: (1, 3),   # MCS
    20: (4, 8),   # AMPDU status
    21: (2, 12),  # VHT
    22: (8, 12),  # timestamp
}

NAN_OUI = b"\x50\x6f\x9a"
NAN_OUI_TYPE = 0x13


def _align(position: int, alignment: int) -> int:
    if alignment <= 1:
        return position
    return (position + alignment - 1) & ~(alignment - 1)


def _u16(buf: bytes, offset: int) -> int:
    return struct.unpack_from("<H", buf, offset)[0]


def _u64(buf: bytes, offset: int) -> int:
    return struct.unpack_from("<Q", buf, offset)[0]


def _s8(buf: bytes, offset: int) -> int:
    return struct.unpack_from("<b", buf, offset)[0]


def frequency_to_channel(freq_mhz: float | None) -> int | None:
    if not freq_mhz:
        return None
    freq = int(round(freq_mhz))
    if 2412 <= freq <= 2472:
        return (freq - 2407) // 5
    if freq == 2484:
        return 14
    if 5000 <= freq < 5925:
        return (freq - 5000) // 5
    if 5950 <= freq <= 7125:
        return (freq - 5950) // 5
    return None


def frequency_to_band(freq_mhz: float | None) -> str:
    if not freq_mhz:
        return "unknown"
    if 2400 <= freq_mhz <= 2500:
        return "2.4 GHz"
    if 5700 <= freq_mhz <= 5900:
        return "5.8 GHz"
    if 5000 <= freq_mhz <= 5925:
        return "5 GHz"
    if 5950 <= freq_mhz <= 7125:
        return "6 GHz"
    return "unknown"


def _mac(raw: bytes) -> str:
    return ":".join(f"{value:02X}" for value in raw)


# ---------------------------------------------------------------------------
# Radiotap
# ---------------------------------------------------------------------------


def parse_radiotap(buf: bytes) -> tuple[int, dict[str, Any]] | None:
    """Parse the radiotap header.

    Returns ``(header_length, info)`` where info has ``frequency_mhz``,
    ``rssi_dbm``, ``noise_dbm`` and ``present``.  ``None`` if this is not a
    radiotap frame.
    """
    if len(buf) < 8 or buf[0] != 0:
        return None
    header_len = _u16(buf, 2)
    if header_len < 8 or header_len > len(buf):
        return None

    present: list[int] = []
    offset = 4
    while offset + 4 <= header_len:
        word = struct.unpack_from("<I", buf, offset)[0]
        present.append(word)
        offset += 4
        if not (word & 0x80000000):
            break

    info: dict[str, Any] = {
        "frequency_mhz": None,
        "rssi_dbm": None,
        "noise_dbm": None,
        "channel_flags": None,
        "present": present,
    }
    position = offset
    total_bits = len(present) * 32
    for bit in range(total_bits):
        word_index, bit_index = divmod(bit, 32)
        if not (present[word_index] >> bit_index) & 1:
            continue
        spec = _RADIOTAP_FIELDS.get(bit)
        if spec is None:
            break  # unknown field: cannot safely walk further
        alignment, size = spec
        position = _align(position, alignment)
        if position + size > header_len:
            break
        if bit == 3:
            info["frequency_mhz"] = float(_u16(buf, position))
            info["channel_flags"] = _u16(buf, position + 2)
        elif bit == 5:
            info["rssi_dbm"] = _s8(buf, position)
        elif bit == 6:
            info["noise_dbm"] = _s8(buf, position)
        elif bit == 12 and info["rssi_dbm"] is None:
            info["rssi_dbm"] = _s8(buf, position)
        position += size
    return header_len, info


# ---------------------------------------------------------------------------
# Information elements
# ---------------------------------------------------------------------------


def _ssid_from_ies(ies: bytes) -> str:
    for element_id, payload in odid.iter_information_elements(ies):
        if element_id == 0:
            return payload.decode("utf-8", errors="replace").strip()
    return ""


def _rates_from_ies(ies: bytes) -> list[float]:
    rates: list[float] = []
    for element_id, payload in odid.iter_information_elements(ies):
        if element_id in (1, 50):  # supported / extended supported rates
            for value in payload:
                rates.append(round((value & 0x7F) * 0.5, 1))
    return rates


def _privacy_from_ies(capability: int, ies: bytes) -> bool:
    if capability & 0x0010:
        return True
    for element_id, payload in odid.iter_information_elements(ies):
        if element_id == 48:  # RSN
            return True
        if element_id == 221 and payload[:4] == b"\x00\x50\xf2\x01":  # WPA
            return True
    return False


# ---------------------------------------------------------------------------
# 802.11 frames
# ---------------------------------------------------------------------------


def parse_frame(buf: bytes) -> dict[str, Any] | None:
    """Parse one radiotap-wrapped 802.11 frame.

    Returns ``None`` if the frame cannot be understood.  The returned dict
    always has ``frame_type``/``subtype``; beacons and probe responses also
    carry the fields needed by :func:`to_bss`.
    """
    radiotap = parse_radiotap(buf)
    if radiotap is None:
        return None
    header_len, radio = radiotap
    frame = buf[header_len:]
    if len(frame) < 10:
        return None

    frame_control = _u16(frame, 0)
    frame_type = (frame_control >> 2) & 0x3
    subtype = (frame_control >> 4) & 0xF

    result: dict[str, Any] = {
        "frame_type": frame_type,
        "subtype": subtype,
        "subtype_name": _SUBTYPE_NAMES.get(subtype, f"subtype {subtype}"),
        "rssi_dbm": radio.get("rssi_dbm"),
        "noise_dbm": radio.get("noise_dbm"),
        "frequency_mhz": radio.get("frequency_mhz"),
        "channel": frequency_to_channel(radio.get("frequency_mhz")),
        "band": frequency_to_band(radio.get("frequency_mhz")),
        "radiotap_len": header_len,
        "frame_len": len(frame),
    }

    if frame_type != FRAME_MANAGEMENT or len(frame) < 24:
        return result

    result["addr1"] = _mac(frame[4:10])
    result["addr2"] = _mac(frame[10:16])
    result["addr3"] = _mac(frame[16:22])
    body = frame[24:]

    if subtype in (SUBTYPE_BEACON, SUBTYPE_PROBE_RESPONSE):
        if len(body) < 12:
            return result
        result["timestamp"] = _u64(body, 0)
        result["beacon_interval"] = _u16(body, 8)
        result["capability"] = _u16(body, 10)
        ies = body[12:]
        result["ies"] = ies
        result["ssid"] = _ssid_from_ies(ies)
        result["rates_mbps"] = _rates_from_ies(ies)
        result["privacy"] = _privacy_from_ies(result["capability"], ies)
        result["bssid"] = result["addr3"]
        result["bss_type"] = 2 if (result["capability"] & 0x0002) else 1
        messages = odid.messages_from_wifi_beacon_ies(ies)
        result["remote_id_messages"] = messages
        result["has_remote_id"] = bool(messages)
    elif subtype == SUBTYPE_PROBE_REQUEST:
        ies = body
        result["ies"] = ies
        result["ssid"] = _ssid_from_ies(ies)
        result["privacy"] = False
        result["bssid"] = result["addr1"]
        result["bss_type"] = 1
        messages = odid.messages_from_wifi_beacon_ies(ies)
        result["remote_id_messages"] = messages
        result["has_remote_id"] = bool(messages)
    elif subtype in (SUBTYPE_ACTION, SUBTYPE_ACTION_NO_ACK):
        result["nan_detected"] = _is_nan_action(body)
        # NAN service-specific payloads are not decoded here; the Wi-Fi
        # beacon path remains the reliable Remote ID route.
        result["has_remote_id"] = False
        result["remote_id_messages"] = []
    return result


def _is_nan_action(body: bytes) -> bool:
    """Best-effort detection of a NAN (Wi-Fi Aware) vendor action frame."""
    # Public Action (category 4) / Vendor Specific (action 9), then OUI+type.
    if len(body) < 8:
        return False
    if body[0] == 4 and body[1] == 9 and body[2:5] == NAN_OUI:
        return True
    # Some stacks put the OUI directly after the category/action.
    if body[2:5] == NAN_OUI and body[5] == NAN_OUI_TYPE:
        return True
    return False


def to_bss(frame: dict[str, Any]) -> dict[str, Any]:
    """Convert a parsed beacon/probe-response into the BSS dict the engine
    and video fingerprinting already understand."""
    rssi = frame.get("rssi_dbm")
    capability = frame.get("capability") or 0
    return {
        "ssid": frame.get("ssid") or "",
        "hidden": not frame.get("ssid"),
        "bssid": frame.get("bssid") or frame.get("addr2"),
        "bss_type": frame.get("bss_type", 1),
        "phy_type": -1,
        "rssi_dbm": rssi if rssi is not None else -100,
        "link_quality": _rssi_quality(rssi),
        "beacon_period": frame.get("beacon_interval") or 0,
        "capability": capability,
        "frequency_mhz": frame.get("frequency_mhz"),
        "channel": frame.get("channel"),
        "band": frame.get("band"),
        "rates_mbps": frame.get("rates_mbps", []),
        "privacy": bool(frame.get("privacy")),
        "ies": frame.get("ies", b""),
        "has_remote_id": bool(frame.get("has_remote_id")),
        "remote_id_messages": frame.get("remote_id_messages", []),
        "frame_subtype": frame.get("subtype_name"),
        "monitor": True,
    }


def _rssi_quality(rssi: int | None) -> int:
    if rssi is None:
        return 0
    return max(0, min(100, int(round((rssi + 100) * 100 / 70))))


__all__ = [
    "parse_radiotap",
    "parse_frame",
    "to_bss",
    "frequency_to_channel",
    "frequency_to_band",
    "FRAME_MANAGEMENT",
    "SUBTYPE_BEACON",
    "SUBTYPE_PROBE_RESPONSE",
    "SUBTYPE_PROBE_REQUEST",
]
