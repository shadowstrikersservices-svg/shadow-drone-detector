"""Per-channel Wi-Fi activity for the dashboard."""

from __future__ import annotations

from typing import Any, Iterable


def channel_activity(networks: Iterable[dict[str, Any]]) -> dict[str, Any]:
    rows = list(networks)
    groups: dict[Any, dict[str, Any]] = {}
    strongest = None
    five = 0
    adhoc = 0
    remote = 0
    for row in rows:
        channel = row.get("channel") if row.get("channel") is not None else 0
        band = str(row.get("band") or "")
        group = groups.setdefault(
            channel,
            {
                "channel": channel,
                "band": band or ("5 GHz" if _is_five(channel, band) else "2.4 GHz"),
                "count": 0,
                "strongest_rssi": None,
                "adhoc": 0,
                "remote_id": 0,
                "score": 0,
            },
        )
        group["count"] += 1
        rssi = row.get("rssi_dbm")
        if isinstance(rssi, (int, float)):
            if group["strongest_rssi"] is None or rssi > group["strongest_rssi"]:
                group["strongest_rssi"] = rssi
            if strongest is None or rssi > strongest:
                strongest = rssi
            group["score"] += max(1, int(rssi) + 100)
        if _is_five(channel, band):
            five += 1
        if row.get("bss_type") == 2:
            adhoc += 1
            group["adhoc"] += 1
        if row.get("has_remote_id"):
            remote += 1
            group["remote_id"] += 1
    channels = sorted(groups.values(), key=lambda item: item["score"], reverse=True)
    return {
        "channels": channels,
        "channels_seen": len(channels),
        "five_ghz": five,
        "adhoc": adhoc,
        "remote_id": remote,
        "strongest_rssi": strongest,
        "total_bss": len(rows),
    }


def _is_five(channel: Any, band: str) -> bool:
    if "5" in band:
        return True
    try:
        return int(channel) > 14
    except (TypeError, ValueError):
        return False
