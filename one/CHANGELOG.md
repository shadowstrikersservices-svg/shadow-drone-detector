# Changelog

All notable changes to Shadow Drone Detector are recorded here.
The project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-05

First public release.

### Portable handheld tool

- **`portable/`**: a dependency-free field tool for low-power ARM Linux
  handhelds (Anbernic RG35XX class). Passive Wi-Fi survey through `iw`, `nmcli`
  or `wpa_cli`, drone/FPV video-link fingerprints, and a **single self-contained
  HTML report** with a channel chart, sortable networks and a query console that
  works fully offline.
- `portable/ports/ShadowScan.sh` launcher for muOS / Knulli Ports menus.
- `portable/demo-report.html`: a sample report with synthetic data.
- `portable/README.md` covering supported handheld OS choices, installation,
  console commands and the hardware limits that make BLE and Remote ID
  impossible on those devices.
- `docs/HANDHELD-OS.md`: flashing muOS 2606.0 or Knulli SCARAB, per-model image
  table, SSH setup, installing the tool and rolling back to stock.

### Detection

- **BLE Remote ID** (ASTM F3411 / Open Drone ID) for service UUID `0xFFFA`,
  app code `0x0D`, in receive-only scanning mode.
- **Wi-Fi Beacon Remote ID** via `WlanGetNetworkBssList` and vendor IE
  `221` / OUI `FA:0B:BC` / type `0x0D`, with no Npcap or monitor mode.
- **Self-contained ODID decoder** (`odid.py`) covering message types 0-5 and 15,
  message packs, documented scales, accuracy fields, operator and system data.
- **BLE advertiser classification** (`ble_devices.py`): drone, controller, FPV
  goggles, Remote ID broadcaster or generic BLE, with confidence and reasons.
- **Drone video-link fingerprinting** from SSIDs, vendor OUIs, IBSS links,
  5.8 GHz operation and Remote ID presence, plus local RTSP/RTP/RTMP/SRT socket
  and media-process inspection.
- **Per-channel Wi-Fi activity map** (`rf_activity.py`): BSS count, strongest
  RSSI, hidden and ad-hoc networks, Remote ID flags.
- **Acoustic presence hint** (`acoustic_scan.py`): blade-pass fundamental
  estimation, harmonic series, prominence, broadband ratio and stability,
  scored 0-10. No audio is stored or transmitted.
- **Own position from NMEA 0183** (`nmea_gps.py`), with haversine range,
  bearing, compass point and elevation to every contact (`geo.py`).
- **Optional Linux monitor-mode path** (`linux/`) for raw 802.11 frames, plus
  `dot11.py` and `npcap_capture.py` for offline pcap replay.

### Dashboard

- Local dashboard at `http://127.0.0.1:8765/` with live airspace, video, BLE
  and acoustic panels and a per-channel RF activity view.
- Device sheets for every contact and device: inline SVG illustration, grouped
  specs, proximity bar, log-scale range gauge, signal and elevation meters.
- Demo mode with two moving aircraft, two video candidates, two synthetic BLE
  advertisers and one acoustic hint, all tagged `demo`.

### Tooling

- `install.ps1` installer: venv, dependencies, self-test run, desktop shortcut.
- `run-detector.cmd` and `run-demo.cmd` launchers.
- Optional ntfy alerts, off by default, with per-aircraft cooldown.
- `--list-audio`, `--mic-device` and automatic capture-device fallback.
- Experimental opt-in **active echo probe** (`echo_probe.py`,
  `--echo-probe`): speaker chirp plus matched-filter echo detection, isolated
  from the detection path.
- 153 unit tests.

### Documentation

- README rewritten for the no-SDR design, with signal-by-signal limits.
- Added architecture, detection, CLI, hardware, troubleshooting and developer
  guides under `docs/`.
- Added `SECURITY.md`, `CONTRIBUTING.md` and this changelog.
- Added the handheld guide (`portable/README.md`) and a sample offline report.

[1.0.0]: https://github.com/Shadow-Striker-Services/shadow-drone-detector/releases/tag/v1.0.0
