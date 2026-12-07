"""
echo_probe.py -- experimental ACTIVE acoustic echo probe.

This is a bench/lab tool, not part of the passive detector.  It plays a short
frequency sweep through a speaker, records the microphone at the same time and
uses a matched filter to look for reflections.  A reflection that arrives
``dt`` seconds after the direct path corresponds to a round trip of
``dt * 343 m/s``, so its distance is ``dt * 343 / 2``.

It transmits audible sound.  That is why it is opt-in (``--echo-probe``),
never runs in the live detection loop, and never feeds the contact engine.
Laptop speakers cannot produce useful ultrasonic level, so ranges are short
(typically a room-scale metre or two), and soft/fabric surfaces reflect
poorly.  Treat the output as an experiment, not a measurement instrument.
"""

from __future__ import annotations

import math
from typing import Any

try:
    import numpy as np  # type: ignore
except Exception:  # pragma: no cover - optional dependency
    np = None

try:
    import sounddevice as sd  # type: ignore
except Exception:  # pragma: no cover - optional dependency
    sd = None

SPEED_OF_SOUND = 343.0
DEFAULT_SAMPLE_RATE = 48000
MAX_VOLUME = 0.5


def make_chirp(
    duration: float = 0.15,
    f_start: float = 500.0,
    f_end: float = 6000.0,
    sample_rate: int = DEFAULT_SAMPLE_RATE,
    volume: float = 0.2,
) -> Any:
    """Build a fade-in/out logarithmic sweep as float32 samples."""
    if np is None:
        raise RuntimeError("numpy is not installed")
    duration = max(0.02, float(duration))
    sample_rate = int(sample_rate)
    f_start = max(50.0, float(f_start))
    f_end = max(f_start + 50.0, float(f_end))
    f_end = min(f_end, sample_rate / 2.0 - 100.0)
    volume = min(MAX_VOLUME, max(0.01, float(volume)))

    count = int(duration * sample_rate)
    t = np.arange(count, dtype=np.float64) / sample_rate
    ratio = f_end / f_start
    phase = 2.0 * math.pi * f_start * (ratio ** (t / duration) - 1.0) / math.log(ratio)
    sweep = np.sin(phase)

    fade = max(1, int(min(0.005, duration / 4.0) * sample_rate))
    envelope = np.ones(count, dtype=np.float64)
    ramp = np.linspace(0.0, 1.0, fade, endpoint=False)
    envelope[:fade] = ramp
    envelope[-fade:] = ramp[::-1]
    return (sweep * envelope * volume).astype(np.float32)


def _correlate(recording: Any, template: Any) -> Any:
    """Cross-correlation via FFT, truncated to ``len(recording)`` lags."""
    size = 1 << (len(recording) + len(template) - 1).bit_length()
    spectrum = np.fft.rfft(recording, size) * np.conj(np.fft.rfft(template, size))
    return np.fft.irfft(spectrum, size)[: len(recording)]


def find_echoes(
    recording: Any,
    chirp: Any,
    sample_rate: int = DEFAULT_SAMPLE_RATE,
    min_range_m: float = 0.25,
    max_range_m: float = 8.0,
    threshold: float = 0.08,
    max_echoes: int = 5,
) -> dict[str, Any]:
    """Locate reflections in one recorded segment.

    The strongest correlation peak is the direct path.  Peaks after it are
    converted to distance with the round-trip time.  Levels are relative to
    the direct path, so -20 dB means an echo 1/10 the amplitude.
    """
    if np is None:
        raise RuntimeError("numpy is not installed")
    rec = np.asarray(recording, dtype=np.float64).flatten()
    ref = np.asarray(chirp, dtype=np.float64).flatten()
    if rec.size < ref.size + 64 or ref.size < 32:
        return {
            "echoes": [],
            "closest_m": None,
            "reason": "recording too short",
            "sample_rate": int(sample_rate),
            "max_range_m": float(max_range_m),
        }

    corr = np.abs(_correlate(rec, ref))
    peak = float(corr.max()) if corr.size else 0.0
    if peak <= 0.0:
        return {
            "echoes": [],
            "closest_m": None,
            "reason": "no signal",
            "sample_rate": int(sample_rate),
            "max_range_m": float(max_range_m),
        }
    corr /= peak
    direct = int(np.argmax(corr))

    start = direct + max(1, int(2.0 * min_range_m / SPEED_OF_SOUND * sample_rate))
    stop = min(corr.size - 1, direct + int(2.0 * max_range_m / SPEED_OF_SOUND * sample_rate))
    window = max(2, int(0.001 * sample_rate))
    echoes: list[dict[str, Any]] = []
    index = start
    while index < stop:
        if corr[index] >= threshold:
            low = max(0, index - window)
            high = min(corr.size, index + window + 1)
            if corr[index] >= corr[low:high].max():
                delay_s = (index - direct) / float(sample_rate)
                echoes.append(
                    {
                        "delay_ms": round(delay_s * 1000.0, 2),
                        "range_m": round(delay_s * SPEED_OF_SOUND / 2.0, 2),
                        "level_db": round(20.0 * math.log10(max(corr[index], 1e-9)), 1),
                        "strength": round(float(corr[index]), 3),
                    }
                )
                index += window
                continue
        index += 1

    echoes.sort(key=lambda item: item["range_m"])
    echoes = echoes[: max(1, int(max_echoes))]
    return {
        "echoes": echoes,
        "closest_m": echoes[0]["range_m"] if echoes else None,
        "direct_lag_ms": round(direct / float(sample_rate) * 1000.0, 2),
        "direct_level": round(float(np.max(np.abs(rec))), 4),
        "threshold": float(threshold),
        "sample_rate": int(sample_rate),
        "max_range_m": float(max_range_m),
    }


def _split_devices(
    input_device: int | str | None,
    output_device: int | str | None,
) -> Any:
    if input_device is None and output_device is None:
        return None
    return (input_device, output_device)


def aggregate_echoes(
    per_repeat: list[dict[str, Any]],
    tolerance_m: float = 0.3,
    min_hits: int | None = None,
) -> list[dict[str, Any]]:
    """Cluster echoes from repeated pulses into stable reflections.

    A real wall/floor reflection appears at roughly the same distance on every
    pulse; a one-off correlation spike usually does not.  Clusters are grouped
    by distance with ``tolerance_m`` and kept when they appear at least
    ``min_hits`` times (default: a majority of the repeats).
    """
    raw = [
        echo
        for result in per_repeat
        for echo in result.get("echoes", [])
    ]
    if not raw:
        return []
    repeats = max(1, len(per_repeat))
    required = min_hits if min_hits is not None else max(2 if repeats > 1 else 1, repeats // 2 + 1)
    required = max(1, int(required))

    clusters: list[dict[str, Any]] = []
    for echo in sorted(raw, key=lambda item: item["range_m"]):
        target = None
        for cluster in clusters:
            if abs(cluster["ranges"][0] - echo["range_m"]) <= tolerance_m:
                target = cluster
                break
        if target is None:
            clusters.append(
                {
                    "ranges": [echo["range_m"]],
                    "levels": [echo["level_db"]],
                    "hits": 1,
                }
            )
        else:
            target["ranges"].append(echo["range_m"])
            target["levels"].append(echo["level_db"])
            target["hits"] += 1

    stable: list[dict[str, Any]] = []
    for cluster in clusters:
        if cluster["hits"] < required:
            continue
        stable.append(
            {
                "range_m": round(float(np.median(cluster["ranges"])), 2),
                "level_db": round(max(cluster["levels"]), 1),
                "hits": cluster["hits"],
                "repeats": repeats,
            }
        )
    stable.sort(key=lambda item: item["range_m"])
    return stable


def run_probe(
    duration: float = 0.15,
    f_start: float = 500.0,
    f_end: float = 6000.0,
    repeats: int = 3,
    max_range_m: float = 8.0,
    threshold: float = 0.08,
    volume: float = 0.2,
    sample_rate: int = DEFAULT_SAMPLE_RATE,
    input_device: int | str | None = None,
    output_device: int | str | None = None,
) -> dict[str, Any]:
    """Emit the chirp(s), record, and return per-repeat echo results."""
    if np is None or sd is None:
        missing = "numpy" if np is None else "sounddevice"
        raise RuntimeError(f"{missing} is not installed")

    repeats = max(1, int(repeats))
    chirp = make_chirp(duration, f_start, f_end, sample_rate, volume)
    gap_seconds = max(0.10, 2.0 * float(max_range_m) / SPEED_OF_SOUND + 0.05)
    gap = np.zeros(int(gap_seconds * sample_rate), dtype=np.float32)
    segment = np.concatenate([chirp, gap])
    buffer = np.tile(segment, repeats)

    errors: list[str] = []
    recording = None
    device = _split_devices(input_device, output_device)
    for attempt in (device, None):
        try:
            recording = sd.playrec(
                buffer,
                samplerate=sample_rate,
                channels=1,
                dtype="float32",
                device=attempt,
                blocking=True,
            )
            device = attempt
            break
        except Exception as error:  # PortAudio errors vary by host API
            errors.append(str(error))
    if recording is None:
        raise RuntimeError("echo probe could not open a duplex stream: " + "; ".join(errors[-2:]))

    samples = recording[:, 0] if getattr(recording, "ndim", 1) > 1 else recording
    per_repeat: list[dict[str, Any]] = []
    for rep in range(repeats):
        offset = rep * len(segment)
        chunk = samples[offset : offset + len(segment)]
        found = find_echoes(
            chunk,
            chirp,
            sample_rate=sample_rate,
            max_range_m=max_range_m,
            threshold=threshold,
        )
        found["repeat"] = rep + 1
        per_repeat.append(found)

    all_echoes = [
        echo
        for result in per_repeat
        for echo in result.get("echoes", [])
    ]
    stable = aggregate_echoes(per_repeat)
    closest = stable[0] if stable else None
    input_name = _device_name(device[0] if isinstance(device, tuple) else None, "input")
    output_name = _device_name(device[1] if isinstance(device, tuple) else None, "output")
    return {
        "active": True,
        "transmits_sound": True,
        "sample_rate": int(sample_rate),
        "chirp_ms": round(len(chirp) / float(sample_rate) * 1000.0, 1),
        "f_start_hz": float(f_start),
        "f_end_hz": float(f_end),
        "repeats": repeats,
        "volume": float(volume),
        "max_range_m": float(max_range_m),
        "threshold": float(threshold),
        "input_device": input_name,
        "output_device": output_name,
        "per_repeat": per_repeat,
        "stable": stable,
        "closest_m": closest["range_m"] if closest else None,
        "echoes": sorted(all_echoes, key=lambda item: item["range_m"]),
    }


def _device_name(device: int | str | None, kind: str) -> str:
    if sd is None:
        return "default"
    try:
        info = sd.query_devices(device, kind)
        return str(info.get("name") or "default")
    except Exception:
        return "default"


def format_result(result: dict[str, Any]) -> str:
    """Human-readable multi-line report for the CLI."""
    lines = [
        "[!] ACTIVE acoustic echo probe -- sound is emitted. Not passive detection.",
        f"    Output : {result.get('output_device')}",
        f"    Input  : {result.get('input_device')}",
        f"    Chirp  : {result.get('chirp_ms')} ms, "
        f"{result.get('f_start_hz'):.0f}-{result.get('f_end_hz'):.0f} Hz, "
        f"{result.get('repeats')} pulse(s), volume {result.get('volume')}",
        f"    Window : {result.get('max_range_m')} m, threshold {result.get('threshold')}",
    ]
    for rep in result.get("per_repeat", []):
        echoes = rep.get("echoes", [])
        if not echoes:
            lines.append(f"    rep {rep.get('repeat')}: no reflection above threshold")
            continue
        detail = ", ".join(
            f"{echo['range_m']:.2f} m ({echo['level_db']:+.1f} dB)" for echo in echoes
        )
        lines.append(f"    rep {rep.get('repeat')}: {detail}")
    closest = result.get("closest_m")
    stable = result.get("stable", [])
    if stable:
        detail = ", ".join(
            f"{item['range_m']:.2f} m ({item['level_db']:+.1f} dB, {item['hits']}/{item['repeats']})"
            for item in stable
        )
        lines.append(f"[+] Stable reflections: {detail}")
        lines.append(f"[+] Closest reflection: {closest:.2f} m")
    elif closest is not None:
        lines.append(f"[+] Closest reflection: {closest:.2f} m")
    else:
        lines.append("[+] No reflections above threshold in this room.")
    return "\n".join(lines)


__all__ = [
    "SPEED_OF_SOUND",
    "DEFAULT_SAMPLE_RATE",
    "make_chirp",
    "find_echoes",
    "aggregate_echoes",
    "run_probe",
    "format_result",
]
