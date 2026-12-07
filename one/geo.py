"""
geo.py -- small geodesy helpers for turning a drone's broadcast position into
a distance and bearing relative to the laptop's own GPS fix.

All functions are pure and unit-tested.  Distances use the haversine formula
on a spherical Earth (good to ~0.5% for the ranges a laptop can hear, i.e.
tens of metres to a few kilometres).  Bearings are true (not magnetic).
"""

from __future__ import annotations

import math

EARTH_RADIUS_M = 6371008.8  # IUGG mean radius
_M_PER_DEG_LAT = 111_320.0


def _rad(value: float) -> float:
    return math.radians(value)


def normalize_deg(angle: float) -> float:
    """Wrap an angle into [0, 360)."""
    return angle % 360.0


def haversine_m(lat1: float, lon1: float, lat2: float, lon2: float) -> float:
    """Great-circle distance in metres between two WGS-84 points."""
    phi1, phi2 = _rad(lat1), _rad(lat2)
    dphi = _rad(lat2 - lat1)
    dlambda = _rad(lon2 - lon1)
    a = (
        math.sin(dphi / 2.0) ** 2
        + math.cos(phi1) * math.cos(phi2) * math.sin(dlambda / 2.0) ** 2
    )
    return 2.0 * EARTH_RADIUS_M * math.asin(min(1.0, math.sqrt(a)))


def initial_bearing_deg(lat1: float, lon1: float, lat2: float, lon2: float) -> float:
    """Initial great-circle bearing from point 1 to point 2, true north = 0."""
    phi1, phi2 = _rad(lat1), _rad(lat2)
    dlambda = _rad(lon2 - lon1)
    y = math.sin(dlambda) * math.cos(phi2)
    x = math.cos(phi1) * math.sin(phi2) - math.sin(phi1) * math.cos(phi2) * math.cos(
        dlambda
    )
    return normalize_deg(math.degrees(math.atan2(y, x)))


def relative_bearing_deg(bearing: float, heading: float) -> float:
    """Bearing relative to the receiver's heading: 0 = ahead, 90 = right."""
    return normalize_deg(bearing - heading)


def compass_point(angle: float) -> str:
    """16-point compass label for an angle in degrees."""
    points = (
        "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
        "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW",
    )
    index = int((normalize_deg(angle) + 11.25) // 22.5) % 16
    return points[index]


def position_delta(
    self_lat: float,
    self_lon: float,
    self_alt_m: float | None,
    lat: float,
    lon: float,
    alt_m: float | None,
) -> dict[str, float | str | None]:
    """Distance / bearing / elevation from the receiver to a target.

    ``bearing_deg`` is the true bearing from the receiver to the target.
    ``relative_bearing_deg`` is only meaningful if the caller supplies a
    heading elsewhere; here it is the same as ``bearing_deg`` minus zero, so
    the dashboard treats it as a compass bearing unless heading is known.
    """
    distance = haversine_m(self_lat, self_lon, lat, lon)
    bearing = initial_bearing_deg(self_lat, self_lon, lat, lon)
    vertical: float | None = None
    elevation: float | None = None
    if self_alt_m is not None and alt_m is not None:
        vertical = alt_m - self_alt_m
        if distance > 0.5:
            elevation = math.degrees(math.atan2(vertical, distance))
        else:
            elevation = 90.0 if vertical > 0 else (-90.0 if vertical < 0 else 0.0)
    return {
        "distance_m": round(distance, 1),
        "bearing_deg": round(bearing, 1),
        "compass": compass_point(bearing),
        "vertical_m": round(vertical, 1) if vertical is not None else None,
        "elevation_deg": round(elevation, 1) if elevation is not None else None,
    }


__all__ = [
    "EARTH_RADIUS_M",
    "normalize_deg",
    "haversine_m",
    "initial_bearing_deg",
    "relative_bearing_deg",
    "compass_point",
    "position_delta",
]
