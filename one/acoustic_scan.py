"""
acoustic_scan.py -- passive drone-presence detection from the PC microphone.

Multirotor and fixed-wing drones produce a low-frequency blade-pass tone with
a harmonic series, plus broadband motor and air noise.  This module estimates
the fundamental frequency, harmonic energy ratio, spectral prominence and
temporal stability of a one-second block, then scores it.

A stable harmonic series above the local noise floor is a drone *presence*
hint.  It cannot identify a model, and speech, music, fans and engines can
mimic parts of it, which is why the dashboard labels it as a hint.

No audio is recorded, stored or transmitted: only a score and a handful of
spectral numbers leave this module.
"""

from __future__ import annotations

import logging
import math
import threading
import time
from collections import deque
from typing import Any

try:
    import numpy as np  # type: ignore
except Exception:  # pragma: no cover - optional dependency
    np = None

try:
    import sounddevice as sd  # type: ignore
except Exception:  # pragma: no cover - optional dependency
    sd = None

LOG = logging.getLogger("shadow-drone-detector.acoustic")

SAMPLE_RATE = 48000
CHANNELS = 1
FFT_SIZE = 8192
MIN_F0_HZ = 55.0
MAX_F0_HZ = 500.0
HARMONICS = 6
ACTIVE_SCORE = 6.0


# ---------------------------------------------------------------------------
# Pure spectral analysis (no audio device required, easy to unit test)
# ---------------------------------------------------------------------------

def _empty_result(reason: str = "no samples") -> dict[str, Any]:
    return {
        "score": 0.0,
        "confidence": "low",
        "active": False,
        "reason": reason,
        "f0_hz": None,
        "harmonics_hz": [],
        "harmonic_ratio": None,
        "broadband_ratio": None,
        "prominence_db": None,
        "level_db": None,
        "rms": None,
        "f0_stability": None,
        "snr_db": None,
        "sample_rate": None,
        "frame_count": 0,
        "active_streak": 0,
    }


def analyze_samples(samples: Any, sample_rate: int = SAMPLE_RATE) -> dict[str, Any]:
    """Analyse one block of mono float samples.

    Returns a dictionary with a 0-10 ``score`` and the spectral values that
    produced it.  This function is deterministic and has no side effects.
    """
    if np is None:
        return _empty_result("numpy is not installed")
    try:
        signal = np.asarray(samples, dtype=np.float64).flatten()
    except Exception:
        return _empty_result("invalid samples")
    if signal.size < 1024 or sample_rate < 8000:
        return _empty_result("block too short")

    signal = signal - float(signal.mean())
    rms = float(np.sqrt(np.mean(signal * signal)))
    level_db = 20.0 * math.log10(max(rms, 1e-9))
    if rms < 1e-6:
        result = _empty_result("silent input")
        result["rms"] = rms
        result["level_db"] = round(level_db, 1)
        result["sample_rate"] = int(sample_rate)
        return result

    nfft = min(FFT_SIZE, 1 << int(math.log2(max(1024, signal.size))))
    window = np.hanning(nfft)
    hop = nfft // 2
    frames: list[Any] = []
    for start in range(0, signal.size - nfft + 1, hop):
        frame = signal[start : start + nfft] * window
        frames.append(np.abs(np.fft.rfft(frame)) ** 2)
    if not frames:  # pad a short block once
        frame = np.zeros(nfft)
        frame[: signal.size] = signal[:nfft]
        frames.append(np.abs(np.fft.rfft(frame * window)) ** 2)

    spectrum = np.mean(np.asarray(frames), axis=0)
    freqs = np.fft.rfftfreq(nfft, 1.0 / sample_rate)
    bin_hz = float(freqs[1] - freqs[0]) if freqs.size > 1 else 0.0

    band = (freqs >= 30.0) & (freqs <= 12000.0)
    band_spectrum = spectrum[band]
    band_freqs = freqs[band]
    if band_spectrum.size < 8:
        return _empty_result("spectrum too small")

    # A little smoothing suppresses single-bin noise spikes.
    kernel = np.array([1.0, 2.0, 3.0, 2.0, 1.0])
    kernel = kernel / kernel.sum()
    smooth = np.convolve(band_spectrum, kernel, mode="same")

    floor = float(np.percentile(smooth, 20.0))
    search = (band_freqs >= MIN_F0_HZ) & (band_freqs <= MAX_F0_HZ)
    if not search.any():
        return _empty_result("no low-frequency bins")
    search_spectrum = smooth[search]
    search_freqs = band_freqs[search]
    peak_index = int(np.argmax(search_spectrum))
    f0 = float(search_freqs[peak_index])
    peak_power = float(search_spectrum[peak_index])
    prominence_db = 10.0 * math.log10((peak_power + 1e-18) / (floor + 1e-18))

    half_width = max(1, int(round(3.0 / max(bin_hz, 0.1))))
    harmonic_total = 0.0
    harmonics: list[float] = []
    for harmonic in range(1, HARMONICS + 1):
        target = f0 * harmonic
        if target > min(10000.0, sample_rate / 2.0 - bin_hz):
            break
        index = int(np.argmin(np.abs(band_freqs - target)))
        low = max(0, index - half_width)
        high = min(band_spectrum.size, index + half_width + 1)
        harmonic_total += float(band_spectrum[low:high].sum())
        harmonics.append(round(target, 1))

    low_band = (band_freqs >= 40.0) & (band_freqs <= 1500.0)
    broad_band = (band_freqs >= 1500.0) & (band_freqs <= 9000.0)
    low_total = float(band_spectrum[low_band].sum()) + 1e-18
    broad_total = float(band_spectrum[broad_band].sum()) + 1e-18
    total = float(band_spectrum.sum()) + 1e-18
    harmonic_ratio = harmonic_total / low_total
    broadband_ratio = broad_total / total

    score = 0.0
    if prominence_db >= 12.0:
        score += 2.0
    if prominence_db >= 20.0:
        score += 1.5
    if prominence_db >= 30.0:
        score += 1.0
    if harmonic_ratio >= 0.30:
        score += 1.5
    if harmonic_ratio >= 0.45:
        score += 1.5
    if harmonic_ratio >= 0.60:
        score += 1.0
    if 0.03 <= broadband_ratio <= 0.55:
        score += 1.0
    if f0 <= 300.0:
        score += 0.5
    score = round(min(10.0, score), 1)

    return {
        "score": score,
        "confidence": "high" if score >= 8.0 else "medium" if score >= ACTIVE_SCORE else "low",
        "active": False,  # confirmed by AcousticAnalyzer with stability + SNR
        "reason": "harmonic analysis",
        "f0_hz": round(f0, 1),
        "harmonics_hz": harmonics,
        "harmonic_ratio": round(harmonic_ratio, 3),
        "broadband_ratio": round(broadband_ratio, 3),
        "prominence_db": round(prominence_db, 1),
        "level_db": round(level_db, 1),
        "rms": round(rms, 6),
        "f0_stability": None,
        "snr_db": None,
        "sample_rate": int(sample_rate),
        "frame_count": len(frames),
    }


class AcousticAnalyzer:
    """Adds temporal stability and a noise baseline to :func:`analyze_samples`."""

    def __init__(self) -> None:
        self._f0_history: deque[float] = deque(maxlen=8)
        self._level_history: deque[float] = deque(maxlen=30)
        self._active_streak = 0

    def process(self, samples: Any, sample_rate: int = SAMPLE_RATE) -> dict[str, Any]:
        result = analyze_samples(samples, sample_rate)
        if np is None or result.get("reason") in ("silent input", "block too short"):
            return result

        baseline = (
            float(np.median(self._level_history)) if self._level_history else None
        )
        level = result.get("level_db")
        if level is not None and baseline is not None:
            result["snr_db"] = round(float(level) - baseline, 1)

        f0 = result.get("f0_hz")
        if result.get("score", 0) >= 3.0 and f0:
            self._f0_history.append(float(f0))
        stability = None
        if len(self._f0_history) >= 2:
            values = np.asarray(self._f0_history, dtype=np.float64)
            mean = float(values.mean())
            if mean > 0:
                stability = 1.0 - float(values.std()) / mean
        result["f0_stability"] = round(stability, 3) if stability is not None else None

        score = float(result.get("score", 0))
        if stability is not None and stability >= 0.97:
            score += 1.0
        if stability is not None and stability < 0.85:
            score -= 2.0
        snr = result.get("snr_db")
        if snr is not None and snr >= 6.0:
            score += 0.5
        if snr is not None and snr <= 1.0:
            score -= 1.0
        score = round(max(0.0, min(10.0, score)), 1)

        result["score"] = score
        result["confidence"] = (
            "high" if score >= 8.0 else "medium" if score >= ACTIVE_SCORE else "low"
        )
        stable = stability is None or stability >= 0.90
        raw_active = bool(score >= ACTIVE_SCORE and stable)
        # Require two consecutive qualifying blocks so a single noise spike
        # cannot raise a drone-presence hint.
        self._active_streak = self._active_streak + 1 if raw_active else 0
        result["active"] = self._active_streak >= 2
        result["active_streak"] = self._active_streak

        if level is not None:
            self._level_history.append(float(level))
        return result


# ---------------------------------------------------------------------------
# Audio device discovery
# ---------------------------------------------------------------------------
#
# Laptop speakers are playback endpoints only: the HD Audio codec drives them
# from its DAC/amplifier and no ADC is wired to the speaker terminals, so
# Windows reports 0 input channels for them and no API can capture from them.
# A real capture device (built-in array, headset mic, webcam mic, or an
# external dynamic speaker wired into the mic jack) must be selected instead.

def list_audio_devices() -> list[dict[str, Any]]:
    """Return every PortAudio device with its capture/playback channel counts."""
    if sd is None:
        return []
    try:
        hostapis = sd.query_hostapis()
        devices = sd.query_devices()
        default = sd.default.device
    except Exception:
        return []
    if isinstance(default, (list, tuple)):
        default_in = default[0] if len(default) > 0 else None
        default_out = default[1] if len(default) > 1 else None
    else:
        default_in = default_out = default
    rows: list[dict[str, Any]] = []
    for index, info in enumerate(devices):
        try:
            host = hostapis[info["hostapi"]]["name"]
        except Exception:
            host = "?"
        rows.append(
            {
                "index": index,
                "name": str(info.get("name") or "?"),
                "host_api": str(host),
                "inputs": int(info.get("max_input_channels", 0)),
                "outputs": int(info.get("max_output_channels", 0)),
                "default_sample_rate": info.get("default_samplerate"),
                "default_input": index == default_in,
                "default_output": index == default_out,
            }
        )
    return rows


def input_device_candidates(
    device: int | str | None = None,
) -> list[int | str | None]:
    """Ordered list of capture devices to try.

    An explicit ``device`` is returned alone.  ``None`` tries the system
    default first, then every other device that reports input channels, so a
    muted or busy default does not disable acoustic monitoring.
    """
    if device is not None and device != "":
        return [device]
    if sd is None:
        return [None]
    try:
        devices = sd.query_devices()
    except Exception:
        return [None]
    candidates: list[int | str | None] = [None]
    for index, info in enumerate(devices):
        if int(info.get("max_input_channels", 0)) > 0:
            candidates.append(index)
    return candidates


def describe_input_device(device: int | str | None) -> str:
    """Human-readable name for a capture device (falls back to its index)."""
    if sd is None:
        return "default input" if device is None else str(device)
    try:
        info = sd.query_devices(device, "input")
        return str(info.get("name") or device)
    except Exception:
        return "default input" if device is None else str(device)


# ---------------------------------------------------------------------------
# Microphone thread
# ---------------------------------------------------------------------------

def analyze_microphone(
    seconds: float = 3.0,
    device: int | str | None = None,
    sample_rate: int = SAMPLE_RATE,
) -> dict[str, Any]:
    """Record a short block from a capture device and analyse it once."""
    if np is None or sd is None:
        missing = "numpy" if np is None else "sounddevice"
        raise RuntimeError(f"{missing} is not installed")
    errors: list[str] = []
    for candidate in input_device_candidates(device):
        for rate in (sample_rate, 44100, 48000, 32000):
            try:
                data = sd.rec(
                    int(max(1.0, seconds) * rate),
                    samplerate=rate,
                    channels=CHANNELS,
                    dtype="float32",
                    device=candidate,
                    blocking=True,
                )
                samples = data[:, 0] if getattr(data, "ndim", 1) > 1 else data
                result = AcousticAnalyzer().process(samples, rate)
                result["device"] = describe_input_device(candidate)
                return result
            except Exception as error:  # PortAudio errors vary by host API
                errors.append(f"device {candidate} @ {rate} Hz: {error}")
    raise RuntimeError("could not read microphone: " + "; ".join(errors[-4:]))


class AcousticMonitor:
    """Reads the default microphone and publishes acoustic hints to the engine."""

    def __init__(
        self,
        engine: Any,
        device: int | str | None = None,
        sample_rate: int = SAMPLE_RATE,
    ) -> None:
        self.engine = engine
        self.device = device
        self.sample_rate = int(sample_rate)
        self.analyzer = AcousticAnalyzer()
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self._device_name: str | None = None

    def start(self) -> None:
        if np is None or sd is None:
            missing = "numpy" if np is None else "sounddevice"
            self.engine.set_status(
                "acoustic",
                state="unavailable",
                error=f"{missing} is not installed; acoustic detection disabled",
            )
            return
        self._thread = threading.Thread(
            target=self._run, name="acoustic-monitor", daemon=True
        )
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=4)

    def _open_stream(self) -> Any:
        last_error: Exception | None = None
        candidates = input_device_candidates(self.device)
        rates = [self.sample_rate, 44100, 48000, 32000]
        seen: set[tuple[Any, int]] = set()
        for candidate in candidates:
            for rate in rates:
                key = (candidate, rate)
                if key in seen:
                    continue
                seen.add(key)
                try:
                    stream = sd.InputStream(
                        samplerate=rate,
                        channels=CHANNELS,
                        dtype="float32",
                        blocksize=int(rate * 1.0),
                        device=candidate,
                    )
                    stream.start()
                    self.sample_rate = rate
                    self.device = candidate
                    return stream
                except Exception as error:  # PortAudio errors vary by host API
                    last_error = error
        raise RuntimeError(f"could not open microphone: {last_error}")

    def _run(self) -> None:
        try:
            stream = self._open_stream()
        except Exception as error:
            message = str(error)
            self.engine.set_status("acoustic", state="error", error=message)
            self.engine.log(f"Acoustic monitor unavailable: {message}", "warn")
            return

        try:
            info = sd.query_devices(stream.device, "input")
            self._device_name = str(info.get("name") or stream.device)
        except Exception:
            self._device_name = str(self.device) if self.device is not None else "default input"
        self.engine.set_status(
            "acoustic",
            state="listening",
            error=None,
            device=self._device_name,
            sample_rate=self.sample_rate,
        )
        self.engine.log(
            f"Acoustic monitor listening on {self._device_name} ({self.sample_rate} Hz)",
            "info",
        )
        try:
            while not self._stop.is_set():
                try:
                    data, overflowed = stream.read(int(self.sample_rate * 1.0))
                except Exception as error:
                    self.engine.set_status("acoustic", state="error", error=str(error))
                    self.engine.log(f"Acoustic read error: {error}", "warn")
                    break
                samples = data[:, 0] if getattr(data, "ndim", 1) > 1 else data
                result = self.analyzer.process(samples, self.sample_rate)
                self.engine.update_acoustic(result, device=self._device_name)
        finally:
            try:
                stream.stop()
                stream.close()
            except Exception:
                pass
            if not self._stop.is_set():
                self.engine.set_status("acoustic", state="stopped")
            else:
                self.engine.set_status("acoustic", state="stopped")


__all__ = [
    "analyze_samples",
    "analyze_microphone",
    "describe_input_device",
    "input_device_candidates",
    "list_audio_devices",
    "AcousticAnalyzer",
    "AcousticMonitor",
    "ACTIVE_SCORE",
    "SAMPLE_RATE",
]
