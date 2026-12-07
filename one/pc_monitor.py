"""PC Wi-Fi monitor mode.

The live listener uses the computer's own wireless adapter. An SDR dongle is
touched only when one is plugged in. Data frames are dropped. Management
frames (beacons, probes, actions) are the only packets kept.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import threading
from typing import Any

import dot11
from engine import DetectorEngine, now_iso
from radar_box import RadarBoard

# Receive-only USB ids. Presence is a plug check, not a reason to transmit.
_SDR_DONGLES = {
    ("0bda", "2831"): "RTL2831",
    ("0bda", "2832"): "RTL2832",
    ("0bda", "2838"): "RTL2838",
    ("1d50", "604b"): "HackRF",
    ("1d50", "6089"): "HackRF",
}

_SAFE_SUBTYPES = {
    dot11.SUBTYPE_PROBE_REQUEST,
    dot11.SUBTYPE_PROBE_RESPONSE,
    dot11.SUBTYPE_BEACON,
    dot11.SUBTYPE_ACTION,
    dot11.SUBTYPE_ACTION_NO_ACK,
}


def pc_wireless_interfaces(net_root: str = "/sys/class/net") -> list[str]:
    """Names of wireless adapters on this PC. Ethernet is not included."""
    if not os.path.isdir(net_root):
        return []
    found: list[str] = []
    for name in sorted(os.listdir(net_root)):
        if name == "lo":
            continue
        base = os.path.join(net_root, name)
        if os.path.isdir(os.path.join(base, "phy80211")) or os.path.isdir(os.path.join(base, "wireless")):
            found.append(name)
    return found


def sdr_dongle_plugged_in(usb_root: str = "/sys/bus/usb/devices") -> str | None:
    """Return the dongle name when one is plugged in. Otherwise None."""
    if not os.path.isdir(usb_root):
        return None
    for node in os.listdir(usb_root):
        folder = os.path.join(usb_root, node)
        vendor = _read(os.path.join(folder, "idVendor")).lower()
        product = _read(os.path.join(folder, "idProduct")).lower()
        name = _SDR_DONGLES.get((vendor, product))
        if name:
            return name
    return None


def is_safe_monitor_frame(frame: dict[str, Any] | None) -> bool:
    """Keep 802.11 management frames. Drop data and control frames."""
    if not frame:
        return False
    if frame.get("frame_type") != dot11.FRAME_MANAGEMENT:
        return False
    return frame.get("subtype") in _SAFE_SUBTYPES


def parse_netsh_networks(text: str) -> list[dict[str, Any]]:
    """Parse `netsh wlan show networks mode=bssid` into BSS rows."""
    rows: list[dict[str, Any]] = []
    ssid = ""
    bssid = ""
    signal = None
    channel = None
    for raw in text.splitlines():
        line = raw.strip()
        if line.upper().startswith("SSID ") and ":" in line and "BSSID" not in line.upper():
            _flush(rows, ssid, bssid, signal, channel)
            ssid = line.split(":", 1)[1].strip()
            bssid, signal, channel = "", None, None
            continue
        upper = line.upper()
        if upper.startswith("BSSID") and ":" in line:
            _flush(rows, ssid, bssid, signal, channel)
            bssid = line.split(":", 1)[1].strip()
            signal, channel = None, None
            continue
        if upper.startswith("SIGNAL") and ":" in line:
            token = line.split(":", 1)[1].strip().rstrip("%")
            try:
                signal = int(token)
            except ValueError:
                signal = None
        elif upper.startswith("CHANNEL") and ":" in line:
            token = line.split(":", 1)[1].strip()
            try:
                channel = int(token)
            except ValueError:
                channel = None
    _flush(rows, ssid, bssid, signal, channel)
    return rows


def start_pc_monitor(engine: DetectorEngine, board: RadarBoard) -> None:
    """Listen on the PC's own Wi-Fi radio. Skip SDR unless a dongle is plugged in."""
    dongle = sdr_dongle_plugged_in()
    if dongle:
        engine.set_status("sdr", state="plugged-in", error=None, device=dongle)
        engine.log(f"SDR dongle {dongle} is plugged in. The PC Wi-Fi radio still does monitor mode.", "info")
    else:
        engine.set_status("sdr", state="unplugged", error="no SDR dongle plugged in")
        engine.log("SDR: no dongle plugged in. Monitor mode stays on the PC Wi-Fi radio.", "info")

    if os.name == "nt":
        threading.Thread(target=_windows_monitor, args=(engine, board), name="pc-monitor", daemon=True).start()
        return

    ifaces = pc_wireless_interfaces()
    if not ifaces:
        engine.set_status(
            "wifi",
            state="unavailable",
            error="no PC Wi-Fi adapter for monitor mode",
            device=None,
        )
        engine.log("Monitor mode: no PC Wi-Fi adapter. A dongle is not used in its place.", "warn")
        return
    threading.Thread(
        target=_linux_monitor,
        args=(engine, board, ifaces[0]),
        name="pc-monitor",
        daemon=True,
    ).start()


def _windows_monitor(engine: DetectorEngine, board: RadarBoard) -> None:
    iface = _windows_wifi_name()
    if not iface:
        engine.set_status("wifi", state="unavailable", error="no PC Wi-Fi adapter for monitor mode", device=None)
        engine.log("Monitor mode: no PC Wi-Fi adapter. A dongle is not used in its place.", "warn")
        return
    engine.set_status("wifi", state="monitor", error=None, device=iface)
    engine.log(f"PC Wi-Fi monitor requested on {iface}", "info")
    if shutil.which("netsh"):
        _windows_survey_loop(engine, board, iface)


def _windows_survey_loop(engine: DetectorEngine, board: RadarBoard, iface: str) -> None:
    import time

    while True:
        try:
            text = subprocess.check_output(
                ["netsh", "wlan", "show", "networks", "mode=bssid"],
                text=True,
                timeout=12,
                stderr=subprocess.DEVNULL,
            )
            rows = parse_netsh_networks(text)
            _publish_rows(engine, board, rows, iface, mode="pc-radio")
        except Exception as error:
            engine.set_status("wifi", state="error", error=str(error), device=iface)
        time.sleep(8)


def _linux_monitor(engine: DetectorEngine, board: RadarBoard, iface: str) -> None:
    engine.set_status("wifi", state="monitor", error=None, device=iface)
    engine.log(f"PC Wi-Fi monitor on {iface}", "info")
    try:
        from scapy.all import sniff  # type: ignore
    except Exception:
        engine.set_status(
            "wifi",
            state="pc-radio",
            error=f"{iface} is the PC radio. Scapy is not installed, so raw monitor capture is waiting.",
            device=iface,
        )
        return

    def handle(packet: Any) -> None:
        try:
            raw = bytes(packet)
        except Exception:
            return
        frame = dot11.parse_frame(raw)
        if not is_safe_monitor_frame(frame):
            return
        _ingest_frame(engine, board, frame)

    try:
        sniff(iface=iface, prn=handle, store=False, monitor=True)
    except Exception as error:
        engine.set_status("wifi", state="error", error=str(error), device=iface)
        engine.log(f"PC monitor on {iface} did not start: {error}", "warn")


def _publish_rows(engine: DetectorEngine, board: RadarBoard, rows: list[dict[str, Any]], device: str, mode: str) -> None:
    for row in rows:
        engine.ingest_bss(row)
        board.note(row)
    engine.update_rf_activity(rows)
    engine.set_status("wifi", state=mode, error=None, device=device, networks=len(rows), last_scan=now_iso())


def _ingest_frame(engine: DetectorEngine, board: RadarBoard, frame: dict[str, Any]) -> None:
    if frame.get("subtype") not in (dot11.SUBTYPE_BEACON, dot11.SUBTYPE_PROBE_RESPONSE):
        return
    row = dot11.to_bss(frame)
    engine.ingest_bss(row)
    board.note(row)


def _windows_wifi_name() -> str | None:
    if not shutil.which("netsh"):
        return None
    try:
        text = subprocess.check_output(["netsh", "wlan", "show", "interfaces"], text=True, timeout=8)
    except Exception:
        return None
    for line in text.splitlines():
        if line.strip().lower().startswith("name") and ":" in line:
            name = line.split(":", 1)[1].strip()
            if name:
                return name
    return None


def _flush(rows: list[dict[str, Any]], ssid: str, bssid: str, signal: int | None, channel: int | None) -> None:
    if not bssid:
        return
    rssi = int(round(signal / 2 - 100)) if isinstance(signal, int) else -100
    rows.append(
        {
            "ssid": ssid,
            "bssid": bssid,
            "rssi_dbm": rssi,
            "channel": channel,
            "band": "5 GHz" if isinstance(channel, int) and channel > 14 else "2.4 GHz",
            "bss_type": 1,
            "has_remote_id": False,
            "remote_id_messages": [],
        }
    )


def _read(path: str) -> str:
    try:
        with open(path, encoding="ascii", errors="replace") as handle:
            return handle.read().strip()
    except OSError:
        return ""
