#!/usr/bin/env python3
"""
npcap_capture.py -- optional Windows raw-802.11 capture path (experimental).

The Intel Wireless-AC 7260 only exposes raw monitor frames on Windows through
a monitor-capable driver plus Npcap, and support varies by driver version.
This wrapper is therefore optional and *unverified* on the B300's stock
driver: it uses Scapy + Npcap if both are present, and otherwise tells you
what is missing.  The Linux path (``linux/monitor_capture.py``) is the
reliable way to get raw frames from this adapter.

It also reads a saved pcap/pcapng, which is the most useful offline mode:

    python npcap_capture.py --pcap capture.pcapng --port 8765
    python npcap_capture.py --iface "Wi-Fi" --monitor --port 8765

Requires: Npcap (with 802.11 support) and ``pip install scapy``.
"""

from __future__ import annotations

import argparse
import sys
import threading
import time
from typing import Any

import dot11
from engine import DetectorEngine, now_iso
from server import DashboardServer

VERSION = "1.0.0"


def _load_scapy():
    try:
        from scapy.all import rdpcap, sniff  # type: ignore
    except Exception as error:  # pragma: no cover - optional dependency
        raise SystemExit(
            "Scapy is not installed. Install it with:\n"
            "    pip install scapy\n"
            "and install Npcap from https://npcap.com (enable 802.11 support).\n"
            f"Import error: {error}"
        )
    return rdpcap, sniff


class NpcapCapture:
    def __init__(self, engine: DetectorEngine, remote_id_only: bool = False) -> None:
        self.engine = engine
        self.remote_id_only = remote_id_only
        self.frames = 0
        self.beacons = 0
        self._seen: dict[str, float] = {}

    def handle_bytes(self, data: bytes) -> None:
        self.frames += 1
        frame = dot11.parse_frame(data)
        if not frame:
            return
        if frame.get("subtype") not in (dot11.SUBTYPE_BEACON, dot11.SUBTYPE_PROBE_RESPONSE):
            return
        if not (frame.get("has_remote_id") or not self.remote_id_only):
            return
        bssid = frame.get("bssid") or frame.get("addr2") or "?"
        now = time.time()
        if now - self._seen.get(bssid, 0.0) < 5.0:
            return
        self._seen[bssid] = now
        candidate = self.engine.ingest_bss(dot11.to_bss(frame))
        self.beacons += 1
        if frame.get("has_remote_id"):
            self.engine.counters["wifi_remote_id_hits"] += 1
            self.engine.status["wifi"]["hits"] = self.engine.counters["wifi_remote_id_hits"]
            self.engine.log(
                f"Raw 802.11: Remote ID from {bssid} ch {frame.get('channel')} "
                f"{frame.get('rssi_dbm')} dBm",
                "info",
            )
        elif candidate:
            self.engine.log(f"Raw 802.11: video fingerprint {candidate.get('ssid') or bssid}", "info")

    def handle_packet(self, packet: Any) -> None:
        try:
            raw = bytes(packet)
        except Exception:
            return
        self.handle_bytes(raw)


def _serve(engine: DetectorEngine, host: str, port: int, open_browser: bool) -> DashboardServer:
    server = DashboardServer(engine, host=host, port=port)
    server.start()
    print(f"[+] Dashboard: {server.address}")
    if open_browser:
        import webbrowser

        try:
            webbrowser.open(server.address)
        except Exception:
            pass
    return server


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="npcap_capture",
        description="Optional Windows raw-802.11 capture (Scapy + Npcap).",
    )
    parser.add_argument("--iface", help="interface for live monitor capture")
    parser.add_argument("--monitor", action="store_true", help="request monitor mode for live capture")
    parser.add_argument("--pcap", help="read frames from a pcap/pcapng file instead of live")
    parser.add_argument("--remote-id-only", action="store_true", help="ingest only Remote ID beacons")
    parser.add_argument("--duration", type=float, default=0.0, help="stop live capture after N seconds")
    parser.add_argument("--host", default="127.0.0.1", help="dashboard bind address")
    parser.add_argument("--port", type=int, default=8765, help="dashboard port")
    parser.add_argument("--no-open", action="store_true", help="do not open a browser")
    parser.add_argument("--version", action="version", version=f"npcap_capture {VERSION}")
    args = parser.parse_args(argv)

    if not args.iface and not args.pcap:
        parser.error("choose --iface (live) or --pcap (offline)")

    rdpcap, sniff = _load_scapy()

    engine = DetectorEngine(demo=False)
    engine.set_status("ble", state="disabled")
    engine.set_status("streams", state="disabled")
    engine.set_status("wifi", state="raw-802.11")

    server = _serve(engine, args.host, args.port, not args.no_open)
    capture = NpcapCapture(engine, remote_id_only=args.remote_id_only)

    try:
        if args.pcap:
            packets = rdpcap(args.pcap)
            engine.log(f"Replaying {len(packets)} frame(s) from {args.pcap}", "info")
            for packet in packets:
                capture.handle_packet(packet)
            engine.set_status("wifi", state="replay-done", last_scan=now_iso())
            print(
                f"[+] Frames: {capture.frames}, beacons/probe-resp: {capture.beacons}, "
                f"contacts: {engine.snapshot()['stats']['drones_total']}"
            )
            if not args.no_open:
                input("Press Enter to stop ...")
        else:
            stop = threading.Event()
            if args.duration:
                threading.Timer(args.duration, stop.set).start()
            engine.log(
                f"Live capture on {args.iface} "
                f"(monitor={'on' if args.monitor else 'off'}); Ctrl+C to stop",
                "info",
            )
            sniff(
                iface=args.iface,
                prn=capture.handle_packet,
                store=False,
                monitor=args.monitor,
                stop_filter=lambda _: stop.is_set(),
            )
    except KeyboardInterrupt:
        pass
    finally:
        server.stop()
        snapshot = engine.snapshot()
        print(
            f"[+] Done: {capture.frames} frame(s), {capture.beacons} beacon(s), "
            f"{snapshot['stats']['drones_total']} contact(s), "
            f"{snapshot['stats']['odid_messages']} Remote ID message(s)."
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
