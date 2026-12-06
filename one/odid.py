"""ASTM F3411 / OpenDroneID decode for the BLE and Wi-Fi paths.

Messages are 25 bytes. A BLE service-data value is ``0x0D | counter | message``.
A Wi-Fi beacon carries the same message in vendor IE OUI ``FA:0B:BC``, type ``0x0D``.
"""

from __future__ import annotations

import struct
from typing import Any, Iterator

ODID_BLE_SERVICE_UUID = "0000fffa-0000-1000-8000-00805f9b34fb"
ODID_WIFI_OUI = bytes.fromhex("FA0BBC")
ODID_APP_CODE = 0x0D

ODID_MSG_BASIC_ID = 0x0
ODID_MSG_LOCATION = 0x1
ODID_MSG_AUTH = 0x2
ODID_MSG_SELF_ID = 0x3
ODID_MSG_SYSTEM = 0x4
ODID_MSG_OPERATOR_ID = 0x5
ODID_MSG_PACK = 0xF

_TYPE_NAMES = {
    0x0: "Basic ID",
    0x1: "Location",
    0x2: "Authentication",
    0x3: "Self ID",
    0x4: "System",
    0x5: "Operator ID",
    0xF: "Message Pack",
}

_ID_TYPES = {
    0: "None",
    1: "Serial Number",
    2: "CAA Registration ID",
    3: "UTM UUID",
    4: "Specific Session ID",
}

_UA_TYPES = {
    0: "None",
    1: "Aeroplane",
    2: "Helicopter / Multirotor",
    3: "Gyroplane",
    4: "Hybrid Lift",
    5: "Ornithopter",
    6: "Glider",
    7: "Kite",
    8: "Free Balloon",
    9: "Captive Balloon",
    10: "Airship",
    11: "Parachute",
    12: "Rocket",
    13: "Tethered Powered Aircraft",
    14: "Ground Obstacle",
    15: "Other",
}

_STATUS = {
    0: "Undeclared",
    1: "Ground",
    2: "Airborne",
    3: "Emergency",
    4: "Remote ID System Failure",
}


def iter_information_elements(ies: bytes) -> Iterator[tuple[int, bytes]]:
    data = bytes(ies or b"")
    index = 0
    while index + 2 <= len(data):
        element_id = data[index]
        length = data[index + 1]
        index += 2
        if index + length > len(data):
            break
        yield element_id, data[index : index + length]
        index += length


def encode_basic_id(uas_id: str, id_type: int = 1, ua_type: int = 2, version: int = 2) -> bytes:
    message = bytearray(25)
    message[0] = ((version & 0xF) << 4) | ODID_MSG_BASIC_ID
    message[1] = ((ua_type & 0xF) << 4) | (id_type & 0xF)
    raw = uas_id.encode("ascii", errors="ignore")[:20]
    message[2 : 2 + len(raw)] = raw
    return bytes(message)


def encode_location(
    latitude: float,
    longitude: float,
    altitude_geo_m: float = 100.0,
    speed_mps: float = 0.0,
    direction_deg: float = 0.0,
    version: int = 2,
) -> bytes:
    message = bytearray(25)
    message[0] = ((version & 0xF) << 4) | ODID_MSG_LOCATION
    direction = int(round(direction_deg)) % 360
    east = 1 if direction >= 180 else 0
    speed_mult = 1 if speed_mps > 63.75 else 0
    message[1] = 2 | (east << 5) | (speed_mult << 6)
    message[2] = direction if direction < 180 else direction - 180
    scale = 0.75 if speed_mult else 0.25
    message[3] = max(0, min(254, int(round(speed_mps / scale))))
    message[4] = 0
    struct.pack_into("<i", message, 5, int(round(latitude * 10_000_000)))
    struct.pack_into("<i", message, 9, int(round(longitude * 10_000_000)))
    encoded_alt = max(0, min(65535, int(round((altitude_geo_m + 1000.0) / 0.5))))
    struct.pack_into("<H", message, 13, encoded_alt)
    struct.pack_into("<H", message, 15, encoded_alt)
    struct.pack_into("<H", message, 17, encoded_alt)
    return bytes(message)


def decode_message(raw: bytes) -> dict[str, Any] | None:
    if not raw or len(raw) < 2:
        return None
    blob = bytes(raw[:25]).ljust(25, b"\x00")
    msg_type = blob[0] & 0x0F
    message: dict[str, Any] = {
        "type": msg_type,
        "type_name": _TYPE_NAMES.get(msg_type, f"Type {msg_type}"),
        "version": (blob[0] >> 4) & 0x0F,
        "raw": blob.hex(),
    }
    if msg_type == ODID_MSG_BASIC_ID:
        id_type = blob[1] & 0x0F
        ua_type = (blob[1] >> 4) & 0x0F
        message.update(
            {
                "id_type": id_type,
                "id_type_name": _ID_TYPES.get(id_type, str(id_type)),
                "ua_type": ua_type,
                "ua_type_name": _UA_TYPES.get(ua_type, str(ua_type)),
                "uas_id": blob[2:22].split(b"\x00", 1)[0].decode("ascii", errors="replace").strip(),
            }
        )
    elif msg_type == ODID_MSG_LOCATION:
        status = blob[1] & 0x0F
        east = (blob[1] >> 5) & 0x1
        speed_mult = (blob[1] >> 6) & 0x1
        direction = blob[2] + (180 if east else 0)
        scale = 0.75 if speed_mult else 0.25
        latitude = struct.unpack_from("<i", blob, 5)[0] / 10_000_000
        longitude = struct.unpack_from("<i", blob, 9)[0] / 10_000_000
        message.update(
            {
                "status": status,
                "status_name": _STATUS.get(status, str(status)),
                "direction_deg": direction,
                "speed_horizontal_mps": round(blob[3] * scale, 2),
                "speed_vertical_mps": round(struct.unpack_from("<b", blob, 4)[0] * 0.5, 2),
                "latitude": round(latitude, 7),
                "longitude": round(longitude, 7),
                "altitude_baro_m": round(struct.unpack_from("<H", blob, 13)[0] * 0.5 - 1000.0, 1),
                "altitude_geo_m": round(struct.unpack_from("<H", blob, 15)[0] * 0.5 - 1000.0, 1),
                "height_m": round(struct.unpack_from("<H", blob, 17)[0] * 0.5 - 1000.0, 1),
                "height_type_name": "Above Ground" if (blob[1] >> 4) & 1 else "Above Takeoff",
                "timestamp_s": struct.unpack_from("<H", blob, 21)[0],
            }
        )
    elif msg_type == ODID_MSG_SELF_ID:
        message["description_type_name"] = str(blob[1] & 0x0F)
        message["description"] = blob[2:25].split(b"\x00", 1)[0].decode("ascii", errors="replace").strip()
    elif msg_type == ODID_MSG_SYSTEM:
        message.update(
            {
                "operator_latitude": round(struct.unpack_from("<i", blob, 2)[0] / 10_000_000, 7),
                "operator_longitude": round(struct.unpack_from("<i", blob, 6)[0] / 10_000_000, 7),
                "operator_altitude_geo_m": None,
                "operator_location_type_name": str(blob[1] & 0x3),
                "classification_type_name": str((blob[1] >> 2) & 0x7),
                "category": None,
                "class": None,
                "area_radius_m": None,
                "area_ceiling_m": None,
                "area_floor_m": None,
                "timestamp": None,
            }
        )
    elif msg_type == ODID_MSG_OPERATOR_ID:
        message["operator_id"] = blob[2:22].split(b"\x00", 1)[0].decode("ascii", errors="replace").strip()
    elif msg_type == ODID_MSG_AUTH:
        message["auth_type_name"] = str(blob[1] & 0x0F)
    elif msg_type == ODID_MSG_PACK:
        size = blob[1] or 25
        count = blob[2]
        packed = blob[3:]
        children = []
        for index in range(count):
            chunk = packed[index * size : (index + 1) * size]
            if len(chunk) < 2:
                break
            child = decode_message(chunk)
            if child:
                children.append(child)
        message["messages"] = children
        message["counter"] = None
    return message


def decode_ble_service_data(payload: bytes) -> dict[str, Any] | None:
    data = bytes(payload or b"")
    if len(data) < 3:
        return None
    counter = None
    if data[0] == ODID_APP_CODE:
        counter = data[1]
        data = data[2:]
    if len(data) < 25:
        return None
    if (data[0] & 0x0F) == ODID_MSG_PACK and len(data) > 25:
        size = data[1] or 25
        count = data[2]
        rest = data[3:]
        children = []
        for index in range(count):
            chunk = rest[index * size : (index + 1) * size]
            child = decode_message(chunk)
            if child:
                children.append(child)
        return {
            "type": ODID_MSG_PACK,
            "type_name": "Message Pack",
            "messages": children,
            "counter": counter,
            "raw": data.hex(),
        }
    message = decode_message(data[:25])
    if message is not None and counter is not None:
        message["counter"] = counter
    return message


def flatten_messages(message: dict[str, Any] | None) -> list[dict[str, Any]]:
    if not message:
        return []
    if message.get("type") == ODID_MSG_PACK or message.get("messages"):
        leaves: list[dict[str, Any]] = []
        for child in message.get("messages") or []:
            leaves.extend(flatten_messages(child))
        return leaves
    return [message]


def messages_from_wifi_beacon_ies(ies: bytes) -> list[dict[str, Any]]:
    found: list[dict[str, Any]] = []
    for element_id, payload in iter_information_elements(ies):
        if element_id != 221 or len(payload) < 5 or payload[:3] != ODID_WIFI_OUI:
            continue
        if payload[3] != ODID_APP_CODE:
            continue
        body = payload[4:]
        if body and (len(body) - 1) % 25 == 0:
            body = body[1:]
        while len(body) >= 25:
            message = decode_message(body[:25])
            found.extend(flatten_messages(message))
            body = body[25:]
    return found


def summarize(message: dict[str, Any]) -> str:
    kind = message.get("type_name") or "Remote ID"
    if message.get("type") == ODID_MSG_BASIC_ID:
        return f"{kind} {message.get('uas_id') or ''} ({message.get('ua_type_name') or ''})".strip()
    if message.get("type") == ODID_MSG_LOCATION:
        return (
            f"{kind} {message.get('latitude')}, {message.get('longitude')} "
            f"at {message.get('altitude_geo_m')} m"
        )
    if message.get("type") == ODID_MSG_OPERATOR_ID:
        return f"{kind} {message.get('operator_id') or ''}".strip()
    if message.get("type") == ODID_MSG_SELF_ID:
        return f"{kind} {message.get('description') or ''}".strip()
    return kind
