"""One detector: Remote ID, Wi-Fi, GPS, acoustic hint, and the current 5D box.

    python shadow.py
    python shadow.py --demo

The page is http://127.0.0.1:8765/. The Windows radar posts its live box here.
"""

from __future__ import annotations

import argparse
import threading
import time
import webbrowser

import odid
from acoustic_scan import AcousticMonitor
from ble_scan import BleRemoteIdScanner
from engine import DetectorEngine, now_iso
from nmea_gps import GpsReaderThread
from radar_box import RadarBoard
from server import DashboardServer

HOME = {"latitude": 41.8781, "longitude": -87.6298, "altitude_m": 182.0}


def seed_demo(engine: DetectorEngine, board: RadarBoard, quiet: bool = False) -> None:
    """Labeled synthetic contacts so the one page can be checked without a radio."""
    engine.update_self_position(
        {
            "valid": True,
            "latitude": HOME["latitude"],
            "longitude": HOME["longitude"],
            "altitude_m": HOME["altitude_m"],
            "fix_quality": 1,
            "fix_name": "3D",
            "satellites": 9,
            "hdop": 0.9,
            "speed_mps": 0.0,
            "course_deg": 0.0,
        },
        source="DEMO",
    )
    drone_lat = HOME["latitude"] + (200.0 / 111_320.0)
    _contact(
        engine,
        "1581F4XFC23A0001",
        ua_type=2,
        lat=drone_lat,
        lon=HOME["longitude"],
        alt=260.0,
        address="AA:BB:CC:DD:EE:01",
        rssi=-58,
        name="DJI-Mavic-42",
    )
    _contact(
        engine,
        "N172SS",
        ua_type=1,
        lat=HOME["latitude"],
        lon=HOME["longitude"] + (640.0 / 85_000.0),
        alt=420.0,
        address="AA:BB:CC:DD:EE:02",
        rssi=-71,
        name="CESSNA-172",
    )
    mavic = odid.decode_message(odid.encode_basic_id("1581F4XFC23A0001", ua_type=2))
    networks = [
        _bss("DJI-Mavic-42", "60:60:1F:11:22:33", -58, 6, "2.4 GHz", remote=True, messages=[mavic] if mavic else []),
        _bss("WX-BALLOON", "10:20:30:40:50:61", -66, 11, "2.4 GHz"),
        _bss("F-16", "10:20:30:40:50:62", -70, 44, "5 GHz"),
        _bss("HMMWV-4", "10:20:30:40:50:63", -63, 1, "2.4 GHz"),
        _bss("BOAT-HARBOR", "10:20:30:40:50:64", -68, 6, "2.4 GHz"),
        _bss("USS-SUB-7", "10:20:30:40:50:65", -74, 11, "2.4 GHz"),
        _bss("Starbucks", "10:20:30:40:50:99", -40, 6, "2.4 GHz"),
    ]
    for network in networks:
        engine.ingest_bss(network)
        board.note(network)
    engine.update_rf_activity(networks)
    engine.set_status(
        "wifi",
        state="demo",
        networks=len(networks),
        last_scan=now_iso(),
        error=None,
    )
    engine.set_status("ble", state="demo", devices=2, error=None)
    engine.set_status("streams", state="demo", error=None)
    engine.record_ble_device(
        {
            "address": "AA:BB:CC:DD:EE:10",
            "name": "DJI RC",
            "rssi": -61,
            "service_uuids": [odid.ODID_BLE_SERVICE_UUID],
        }
    )
    engine.update_acoustic(
        {
            "score": 7.4,
            "confidence": "medium",
            "active": True,
            "reason": "demo blade-pass hint",
            "f0_hz": 168.0,
            "harmonics_hz": [168.0, 336.0, 504.0],
            "level_db": -28.0,
            "snr_db": 12.0,
            "sample_rate": 48000,
        },
        device="earphone mic jack",
    )
    board.set_echo(True, 186.0)
    if not quiet:
        engine.log("Demo contacts are on the 5D box. They are labeled demo.", "info")


def _contact(
    engine: DetectorEngine,
    uas_id: str,
    ua_type: int,
    lat: float,
    lon: float,
    alt: float,
    address: str,
    rssi: int,
    name: str,
) -> None:
    basic = odid.decode_message(odid.encode_basic_id(uas_id, ua_type=ua_type))
    location = odid.decode_message(odid.encode_location(lat, lon, alt, speed_mps=12.0, direction_deg=18))
    assert basic and location
    engine.ingest_message(basic, "BLE", address=address, rssi=rssi, name=name)
    engine.ingest_message(location, "BLE", address=address, rssi=rssi, name=name)


def _bss(
    ssid: str,
    bssid: str,
    rssi: int,
    channel: int,
    band: str,
    remote: bool = False,
    messages: list | None = None,
) -> dict:
    return {
        "ssid": ssid,
        "bssid": bssid,
        "rssi_dbm": rssi,
        "channel": channel,
        "band": band,
        "bss_type": 1,
        "has_remote_id": remote,
        "remote_id_messages": messages or [],
        "frequency_mhz": 2437 if channel <= 14 else 5220,
    }


def _live(engine: DetectorEngine, board: RadarBoard) -> None:
    import os

    if os.name != "nt" and not os.path.isdir("/sys/class/bluetooth"):
        engine.set_status("ble", state="unavailable", error="no Bluetooth adapter on this machine")
        engine.log("BLE: no Bluetooth adapter on this machine", "warn")
    else:
        BleRemoteIdScanner(engine).start()
    if os.name != "nt" and not os.path.isdir("/dev/snd"):
        engine.set_status("acoustic", state="unavailable", error="no microphone on this machine")
        engine.log("Mic: no microphone on this machine", "warn")
    else:
        AcousticMonitor(engine).start()
    GpsReaderThread(engine).start()
    from pc_monitor import start_pc_monitor

    start_pc_monitor(engine, board)
    engine.log("Live receive on the PC radio. Monitor mode uses the PC Wi-Fi adapter. An SDR dongle stays off unless it is plugged in.", "info")


def _wifi_loop(engine: DetectorEngine, board: RadarBoard) -> None:
    while True:
        try:
            rows = _survey()
            if rows:
                for row in rows:
                    engine.ingest_bss(row)
                    board.note(row)
                engine.update_rf_activity(rows)
                engine.set_status("wifi", state="scanning", networks=len(rows), last_scan=now_iso(), error=None)
            else:
                engine.set_status("wifi", state="idle", error="no Wi-Fi survey on this machine")
        except Exception as error:
            engine.set_status("wifi", state="error", error=str(error))
        time.sleep(8)


def _survey() -> list[dict]:
    """Best-effort nearby BSS list. Empty when this machine cannot scan."""
    import shutil
    import subprocess

    if shutil.which("nmcli"):
        try:
            text = subprocess.check_output(
                ["nmcli", "-t", "-f", "SSID,BSSID,CHAN,SIGNAL", "dev", "wifi", "list"],
                text=True,
                timeout=8,
                stderr=subprocess.DEVNULL,
            )
        except Exception:
            return []
        rows = []
        for line in text.splitlines():
            parts = line.split(":")
            if len(parts) < 4:
                continue
            ssid, bssid, channel, signal = parts[0], parts[1], parts[-2], parts[-1]
            try:
                channel_no = int(channel)
                quality = int(signal)
            except ValueError:
                continue
            rssi = int(round(quality / 2 - 100))
            rows.append(
                {
                    "ssid": ssid,
                    "bssid": bssid,
                    "channel": channel_no,
                    "band": "5 GHz" if channel_no > 14 else "2.4 GHz",
                    "rssi_dbm": rssi,
                    "bss_type": 1,
                    "has_remote_id": False,
                    "remote_id_messages": [],
                }
            )
        return rows
    return []


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="shadow", description="Shadow drone detector, one tool.")
    parser.add_argument("--demo", action="store_true", help="synthetic contacts, labeled demo")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--no-open", action="store_true")
    args = parser.parse_args(argv)

    engine = DetectorEngine(demo=args.demo)
    board = RadarBoard()
    if args.demo:
        seed_demo(engine, board)
    else:
        _live(engine, board)
        engine.log("Windows radar can post this same box on /api/radar.", "info")

    server = DashboardServer(engine, board, host=args.host, port=args.port)
    server.start()
    print(f"[+] Dashboard: {server.address}", flush=True)
    if not args.no_open:
        try:
            webbrowser.open(server.address)
        except Exception:
            pass
    try:
        refreshed = time.time()
        while True:
            engine.prune()
            if args.demo and time.time() - refreshed >= 20:
                seed_demo(engine, board, quiet=True)
                refreshed = time.time()
            time.sleep(2)
    except KeyboardInterrupt:
        server.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
