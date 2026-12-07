"""Local time, weather, and area events for the place this detector is in."""

from __future__ import annotations

import json
import threading
import time
import urllib.request
from datetime import datetime
from typing import Any

_LOCK = threading.Lock()
_CACHE: dict[str, Any] = {"at": 0.0, "data": None, "fetching": False}


def snapshot() -> dict[str, str]:
    """Return the cached local area, refreshing at most every 15 minutes."""
    now = time.time()
    with _LOCK:
        cached = _CACHE["data"]
        if isinstance(cached, dict) and now - float(_CACHE["at"]) < 900:
            data = dict(cached)
        elif _CACHE["fetching"]:
            data = dict(cached) if isinstance(cached, dict) else _empty()
        else:
            _CACHE["fetching"] = True
            data = None
    if data is None:
        try:
            fetched = _fetch()
        except Exception:
            fetched = _empty()
        with _LOCK:
            _CACHE["data"] = fetched
            _CACHE["at"] = time.time()
            _CACHE["fetching"] = False
        data = dict(fetched)
    clock = datetime.now().astimezone()
    data["time"] = clock.strftime("%a %I:%M %p").replace(" 0", " ")
    data["zone"] = clock.tzname() or ""
    return data


def _empty() -> dict[str, str]:
    return {
        "place": "Local area",
        "weather": "Weather unavailable",
        "events": "No listed events for this area",
    }


def _fetch() -> dict[str, str]:
    place = _get_json("https://ipwho.is/")
    if not place or place.get("success") is False:
        return _empty()
    try:
        latitude = float(place["latitude"])
        longitude = float(place["longitude"])
    except (KeyError, TypeError, ValueError):
        return _empty()
    city = str(place.get("city") or "").strip()
    region = str(place.get("region") or "").strip()
    name = ", ".join(part for part in (city, region) if part) or "Local area"
    weather = _weather(latitude, longitude)
    events = _events(latitude, longitude)
    return {"place": name, "weather": weather, "events": events}


def _weather(latitude: float, longitude: float) -> str:
    url = (
        "https://api.open-meteo.com/v1/forecast"
        f"?latitude={latitude}&longitude={longitude}"
        "&current=temperature_2m,weather_code,wind_speed_10m"
        "&temperature_unit=fahrenheit&wind_speed_unit=mph&timezone=auto"
    )
    body = _get_json(url)
    current = (body or {}).get("current") or {}
    if "temperature_2m" not in current:
        return "Weather unavailable"
    degrees = round(float(current["temperature_2m"]))
    sky = _sky(int(current.get("weather_code") or 0))
    wind = round(float(current.get("wind_speed_10m") or 0))
    return f"{degrees}°F  {sky}  wind {wind} mph"


def _events(latitude: float, longitude: float) -> str:
    url = f"https://api.weather.gov/alerts/active?point={latitude},{longitude}"
    body = _get_json(url)
    names: list[str] = []
    for feature in (body or {}).get("features") or []:
        props = feature.get("properties") or {}
        name = str(props.get("event") or props.get("headline") or "").strip()
        if name:
            names.append(name)
        if len(names) == 3:
            break
    return " · ".join(names) if names else "No listed events for this area"


def _sky(code: int) -> str:
    if code == 0:
        return "clear"
    if code in (1, 2, 3):
        return "cloudy"
    if code in (45, 48):
        return "fog"
    if code in (51, 53, 55, 56, 57):
        return "drizzle"
    if code in (61, 63, 65, 80, 81, 82):
        return "rain"
    if code in (71, 73, 75, 77, 85, 86):
        return "snow"
    if code in (95, 96, 99):
        return "thunder"
    return "weather"


def _get_json(url: str) -> dict[str, Any] | None:
    request = urllib.request.Request(url, headers={"User-Agent": "shadow-drone-detector/1.6 (local area)"})
    with urllib.request.urlopen(request, timeout=8) as response:
        payload = json.loads(response.read().decode("utf-8"))
    return payload if isinstance(payload, dict) else None
