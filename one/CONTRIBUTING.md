# Contributing

Thanks for looking at Shadow Drone Detector. The project is small, deliberately
dependency-light and Windows-first.

## Ground rules

1. **Keep it passive.** Nothing in the detection path may transmit, jam, spoof,
   decrypt, join a network or pair with a device. The only transmitting code in
   the repository is the opt-in `echo_probe.py`, which must stay isolated from
   the engine, dashboard and alert path.
2. **No SDR, no extra hardware.** Detection uses only hardware already in the
   PC: the Wi-Fi adapter, Bluetooth radio, microphone and an optional serial
   GPS.
3. **Be honest about limits.** If a signal cannot be received with PC hardware,
   document that instead of approximating it. See `docs/DETECTION.md`.
4. **Standard library first.** Optional dependencies are only accepted when the
   platform API cannot be reached without them (`bleak`, `numpy`,
   `sounddevice`, `psutil`, `pyserial`).

## Setup

```powershell
git clone https://github.com/Shadow-Striker-Services/shadow-drone-detector.git
cd shadow-drone-detector
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

or manually:

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
```

## Before you open a pull request

```powershell
.\.venv\Scripts\python.exe -m unittest discover -s tests -t . -v
```

- Every new parser, classifier or scorer needs a unit test.
- Keep the suite green on Windows; CI runs it on `windows-latest` for Python
  3.10 and 3.12.
- Match the surrounding style: type hints, `from __future__ import annotations`,
  small pure functions where possible.
- Update the relevant document when behaviour changes: `README.md` for the
  headline feature, `docs/CLI.md` for a flag, `CHANGELOG.md` for anything a
  user would notice.

## Adding a sensor

1. Put the parsing/classification in a pure module that can be tested without
   hardware.
2. Add a producer (a thread or a poll loop) in `shadow_drone_detector.py` that
   calls a `DetectorEngine` method.
3. Store the result in the engine snapshot so the dashboard can read it, and add
   a device-sheet profile in `device_profile.py` if it is clickable.
4. Record the limitation in `docs/DETECTION.md`.

## Commit style

Present tense, one idea per commit, for example:

```
ble: classify FPV goggles from vendor data
dashboard: keep range gauge on log scale
```

## Licence

By contributing you agree that your work is released under the MIT licence in
`LICENSE`.
