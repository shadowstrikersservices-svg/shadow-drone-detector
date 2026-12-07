"""
nmea_gps.py -- NMEA 0183 parser and serial reader for the laptop's own
position (Sierra Wireless MC7355 A-GPS, or any USB/serial GPS puck).

The parser is dependency-free and unit-tested.  Serial access uses pyserial
and is imported lazily, so the module still imports on machines without a
serial port.

Supported sentence types: GGA, RMC, GLL, GNS, GSA, GSV, VTG, ZDA.
The output of :class:`NmeaParser` is a plain dict that the detector engine
stores as its own-position fix.
"""

from __future__ import annotations

import datetime as _dt
import threading
import time
from typing import Any, Callable, Iterable

# Knots -> metres/second, km/h -> metres/second.
_KNOT = 0.514444
_KMH = 1.0 / 3.6

_FIX_NAMES = {
    0: "no fix",
    1: "GPS fix",
    2: "DGPS fix",
    3: "PPS fix",
    4: "RTK fixed",
    5: "RTK float",
    6: "estimated",
    7: "manual",
    8: "simulated",
}


def checksum(sentence: str) -> int:
    """XOR checksum of the characters between '$' and '*'."""
    body = sentence
    if body.startswith("$") or body.startswith("!"):
        body = body[1:]
    star = body.find("*")
    if star >= 0:
        body = body[:star]
    value = 0
    for char in body:
        value ^= ord(char)
    return value


def parse_sentence(line: str) -> dict[str, Any] | None:
    """Parse one NMEA sentence into a normalised dict.

    Returns ``None`` for blank lines, non-NMEA lines, or bad checksums.
    """
    line = (line or "").strip()
    if not line or not (line.startswith("$") or line.startswith("!")):
        return None
    star = line.find("*")
    if star >= 0:
        body = line[1:star]
        try:
            expected = int(line[star + 1 : star + 3], 16)
        except ValueError:
            return None
        if checksum(line) != expected:
            return None
    else:
        body = line[1:]
    fields = body.split(",")
    if len(fields) < 2 or len(fields[0]) < 5:
        return None

    sentence_type = fields[0][2:5].upper()
    out: dict[str, Any] = {"type": sentence_type, "talker": fields[0][:2].upper()}

    def field(index: int) -> str:
        return fields[index].strip() if index < len(fields) else ""

    def number(index: int) -> float | None:
        try:
            return float(field(index))
        except (TypeError, ValueError):
            return None

    def coord(value: str, hemisphere: str) -> float | None:
        if not value:
            return None
        try:
            if "." not in value:
                return None
            degree_digits = 3 if hemisphere.upper() in ("E", "W") else 2
            degrees = float(value[:degree_digits])
            minutes = float(value[degree_digits:])
            result = degrees + minutes / 60.0
        except (TypeError, ValueError):
            return None
        if hemisphere.upper() in ("S", "W"):
            result = -result
        return result

    if sentence_type in ("GGA", "GNS"):
        # time, lat, NS, lon, EW, quality/mode, sats, hdop, alt, sep
        if sentence_type == "GGA":
            quality = int(number(6) or 0)
            mode = None
        else:
            mode = field(6)
            quality = _gns_quality(mode)
        out.update(
            {
                "latitude": coord(field(2), field(3)),
                "longitude": coord(field(4), field(5)),
                "fix_quality": quality,
                "fix_name": _FIX_NAMES.get(quality, "unknown"),
                "satellites": int(number(7)) if number(7) is not None else None,
                "hdop": number(8),
                "altitude_m": number(9),
                "geoid_sep_m": number(10),
                "utc_time": field(1) or None,
            }
        )
    elif sentence_type == "RMC":
        # time, status, lat, NS, lon, EW, speed_knots, course, date
        status = field(2)
        out.update(
            {
                "latitude": coord(field(3), field(4)),
                "longitude": coord(field(5), field(6)),
                "speed_mps": (number(7) * _KNOT) if number(7) is not None else None,
                "course_deg": number(8),
                "utc_time": field(1) or None,
                "utc_date": field(9) or None,
                "valid": status.upper() == "A",
                "fix_quality": 1 if status.upper() == "A" else 0,
                "fix_name": "GPS fix" if status.upper() == "A" else "no fix",
            }
        )
    elif sentence_type == "GLL":
        # lat, NS, lon, EW, time, status, mode
        status = field(6)
        out.update(
            {
                "latitude": coord(field(1), field(2)),
                "longitude": coord(field(3), field(4)),
                "utc_time": field(5) or None,
                "valid": status.upper() == "A",
                "fix_quality": 1 if status.upper() == "A" else 0,
                "fix_name": "GPS fix" if status.upper() == "A" else "no fix",
            }
        )
    elif sentence_type == "GSA":
        # mode, fix_type, sv x12, pdop, hdop, vdop
        try:
            fix_type = int(number(2) or 0)
        except (TypeError, ValueError):
            fix_type = 0
        out.update(
            {
                "fix_quality": max(fix_type, 0),
                "fix_name": _FIX_NAMES.get(fix_type, "unknown"),
                "pdop": number(15),
                "hdop": number(16),
                "vdop": number(17),
            }
        )
    elif sentence_type == "VTG":
        # course, T, mag, M, speed_knots, N, speed_kmh, K
        out.update(
            {
                "course_deg": number(1),
                "speed_mps": (number(5) * _KNOT) if number(5) is not None else (
                    number(7) * _KMH if number(7) is not None else None
                ),
            }
        )
    elif sentence_type == "GSV":
        total = number(3)
        out["satellites_in_view"] = int(total) if total is not None else None
    elif sentence_type == "ZDA":
        out.update(
            {
                "utc_time": field(1) or None,
                "utc_day": field(2) or None,
                "utc_month": field(3) or None,
                "utc_year": field(4) or None,
            }
        )
    else:
        return None
    return out


def _gns_quality(mode: str) -> int:
    """Map a GNS position-mode field to a GGA-style quality value."""
    mode = (mode or "").upper()
    if not mode or mode == "N":
        return 0
    if mode in ("A", "D", "P"):
        return 1 if mode == "A" else (2 if mode == "D" else 3)
    if mode == "R":
        return 4
    if mode == "F":
        return 5
    if mode == "E":
        return 6
    if mode == "M":
        return 7
    if mode == "S":
        return 8
    return 0


class NmeaParser:
    """Accumulates NMEA sentences into one merged fix."""

    def __init__(self) -> None:
        self.reset()

    def reset(self) -> None:
        self.fix: dict[str, Any] = {
            "latitude": None,
            "longitude": None,
            "altitude_m": None,
            "geoid_sep_m": None,
            "fix_quality": 0,
            "fix_name": "no fix",
            "satellites": None,
            "hdop": None,
            "pdop": None,
            "vdop": None,
            "speed_mps": None,
            "course_deg": None,
            "utc_time": None,
            "utc_date": None,
            "valid": False,
            "sentences": 0,
        }

    def feed(self, line: str) -> dict[str, Any] | None:
        parsed = parse_sentence(line)
        if not parsed:
            return None
        self.fix["sentences"] += 1
        for key, value in parsed.items():
            if key in ("type", "talker"):
                continue
            if value is None:
                continue
            # Do not let a GSA/GSV sentence overwrite a valid position.
            if key == "fix_quality" and self.fix.get("valid") and value == 0:
                continue
            self.fix[key] = value
        lat, lon = self.fix.get("latitude"), self.fix.get("longitude")
        good = (
            lat is not None
            and lon is not None
            and abs(lat) <= 90.0
            and abs(lon) <= 180.0
            and (self.fix.get("fix_quality") or 0) > 0
            and not (abs(lat) < 1e-9 and abs(lon) < 1e-9)
        )
        self.fix["valid"] = good
        return dict(self.fix) if good else None

    def feed_many(self, lines: Iterable[str]) -> dict[str, Any] | None:
        latest = None
        for line in lines:
            got = self.feed(line)
            if got:
                latest = got
        return latest


# ---------------------------------------------------------------------------
# Serial discovery + reading (pyserial imported lazily)
# ---------------------------------------------------------------------------

_GPS_HINTS = (
    "gps", "gnss", "u-blox", "ublox", "sierra", "mc73", "mc74", "mc77",
    "wireless", "wwan", "ftdi", "prolific", "cp210", "silabs", "serial",
)


def list_serial_ports() -> list[dict[str, Any]]:
    """List serial ports, most GPS-like first."""
    try:
        from serial.tools import list_ports  # type: ignore
    except Exception:
        return []
    ports = []
    for port in list_ports.comports():
        description = " ".join(
            part for part in (port.description, port.manufacturer, port.product) if part
        ).lower()
        score = sum(1 for hint in _GPS_HINTS if hint in description)
        ports.append(
            {
                "device": port.device,
                "description": port.description,
                "manufacturer": port.manufacturer,
                "score": score,
            }
        )
    ports.sort(key=lambda item: (-item["score"], item["device"]))
    return ports


def _open_serial(port: str, baud: int, timeout: float):
    import serial  # type: ignore

    return serial.Serial(port=port, baudrate=baud, timeout=timeout, write_timeout=timeout)


def read_fix(
    port: str,
    baud: int = 115200,
    seconds: float = 8.0,
    parser: NmeaParser | None = None,
) -> dict[str, Any] | None:
    """Read NMEA from a serial port for up to ``seconds`` and return a fix."""
    parser = parser or NmeaParser()
    deadline = time.time() + max(0.5, seconds)
    try:
        handle = _open_serial(port, baud, timeout=0.5)
    except Exception:
        return None
    try:
        while time.time() < deadline:
            try:
                raw = handle.readline()
            except Exception:
                break
            if not raw:
                continue
            try:
                line = raw.decode("ascii", "ignore")
            except Exception:
                continue
            fix = parser.feed(line)
            if fix:
                return fix
    finally:
        try:
            handle.close()
        except Exception:
            pass
    return None


def _probe_port(
    port: str,
    baud: int,
    seconds: float,
) -> tuple[dict[str, Any] | None, bool]:
    """Read one port/baud briefly.

    Returns ``(fix, saw_nmea)``: ``fix`` is a valid position if one arrived,
    ``saw_nmea`` is True if the port produced at least one well-formed NMEA
    position sentence (even without a fix yet, e.g. during cold start).
    """
    parser = NmeaParser()
    deadline = time.time() + max(0.5, seconds)
    saw_nmea = False
    try:
        handle = _open_serial(port, baud, timeout=0.5)
    except Exception:
        return None, False
    try:
        while time.time() < deadline:
            try:
                raw = handle.readline()
            except Exception:
                break
            if not raw:
                continue
            line = raw.decode("ascii", "ignore")
            parsed = parse_sentence(line)
            if parsed and parsed.get("type") in ("GGA", "RMC", "GLL", "GNS"):
                saw_nmea = True
            fix = parser.feed(line)
            if fix:
                return fix, True
    finally:
        try:
            handle.close()
        except Exception:
            pass
    return None, saw_nmea


def probe_gps(
    seconds: float = 1.5,
    bauds: Iterable[int] = (9600, 115200, 4800, 38400),
) -> tuple[str, int, dict[str, Any] | None] | None:
    """Find a live NMEA source.

    Returns ``(port, baud, fix)`` where ``fix`` is ``None`` if the port is
    streaming NMEA but has no position fix yet.  Returns ``None`` if no port
    produced NMEA at all.
    """
    for port in list_serial_ports():
        for baud in bauds:
            fix, saw_nmea = _probe_port(port["device"], baud, seconds)
            if fix:
                return port["device"], baud, fix
            if saw_nmea:
                return port["device"], baud, None
    return None


# ---------------------------------------------------------------------------
# Background reader thread used by the detector
# ---------------------------------------------------------------------------


class GpsReaderThread:
    """Continuously read a serial GPS and publish fixes to the engine."""

    def __init__(
        self,
        engine: Any,
        port: str | None = None,
        baud: int = 9600,
        auto_probe: bool = True,
        source: str = "GPS",
    ) -> None:
        self.engine = engine
        self.port = port
        self.baud = baud
        self.auto_probe = auto_probe
        self.source = source
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self._warned = False

    def start(self) -> None:
        self._thread = threading.Thread(
            target=self._run, name="gps-reader", daemon=True
        )
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=4)

    def _publish(self, fix: dict[str, Any], port: str) -> None:
        self.engine.update_self_position(fix, source=f"{self.source}:{port}")

    def _run(self) -> None:
        parser = NmeaParser()
        port = self.port
        baud = self.baud
        if port is None and self.auto_probe:
            self.engine.set_status("gps", state="probing", error=None, port=None)
            found = probe_gps()
            if found:
                port, baud, fix = found
                if fix:
                    self.engine.log(f"GPS found on {port} @ {baud}", "info")
                    self._publish(fix, port)
                else:
                    self.engine.log(
                        f"NMEA stream on {port} @ {baud}; waiting for first fix", "info"
                    )
            else:
                self.engine.set_status(
                    "gps",
                    state="unavailable",
                    error="no NMEA source found",
                    port=None,
                )
                self.engine.log(
                    "GPS: no NMEA source found (MC7355 GPS may need enabling)",
                    "warn",
                )
                return
        if port is None:
            self.engine.set_status("gps", state="disabled", error=None, port=None)
            return

        self.engine.set_status("gps", state="reading", error=None, port=port, baud=baud)
        while not self._stop.is_set():
            try:
                handle = _open_serial(port, baud, timeout=1.0)
            except Exception as error:
                self.engine.set_status("gps", state="error", error=str(error), port=port)
                if not self._warned:
                    self.engine.log(f"GPS open failed on {port}: {error}", "warn")
                    self._warned = True
                self._stop.wait(5.0)
                continue
            self._warned = False
            try:
                while not self._stop.is_set():
                    raw = handle.readline()
                    if not raw:
                        continue
                    fix = parser.feed(raw.decode("ascii", "ignore"))
                    if fix:
                        self._publish(fix, port)
            except Exception as error:
                self.engine.set_status("gps", state="error", error=str(error), port=port)
                if not self._warned:
                    self.engine.log(f"GPS read error on {port}: {error}", "warn")
                    self._warned = True
            finally:
                try:
                    handle.close()
                except Exception:
                    pass
            self._stop.wait(2.0)


__all__ = [
    "NmeaParser",
    "parse_sentence",
    "checksum",
    "read_fix",
    "probe_gps",
    "list_serial_ports",
    "GpsReaderThread",
]
