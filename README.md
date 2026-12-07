# shadow-drone-detector

One tool. The page at `one/shadow.py` is the Remote ID detector (BLE, Wi-Fi, GPS, acoustic hint, alerts, video links) with the current 5D box on the same screen. Pictures sit beside each detection. Ping speed and echo sensitivity are on that box. Mic gain stays on the jack.

```bash
python one/shadow.py --demo --no-open
```

Open http://127.0.0.1:8765/. `--demo` fills the box with labeled synthetic contacts. Without `--demo` it listens for BLE Remote ID, a shared microphone hint, GPS, and a Wi-Fi survey when the machine has one. The Windows exe still runs the shared aux speaker and earphone-mic ping, and it posts that live box to http://127.0.0.1:8765/api/radar while this page is up.

Passive drone detection for Windows — BLE + Wi-Fi Remote ID, video-link fingerprinting, acoustic hints, A-GPS range/bearing. No SDR. The acoustic sensor below is the shared-jack ping.

## Acoustic sensor

Two modes. Sound that is only the PC speaker is not a detection. The microphone data after that rejection is always returned (`returnAcknowledged`), including when the residual is quiet.

**Listen** is the desktop session: microphone plus a loopback of the default speaker. The speaker stays open, because Windows does not deliver loopback until playback has started. Listen itself does not play the microphone. When the loopback matches the mic, the copy is subtracted and `speakerPulseIgnored` is true. When it does not match, the mic is left alone. The residual samples come back either way.

**Probe** is that same session with a chirp mixed into the open speaker. The chirp is 25 ms at peak amplitude 0.9, and the recording is about 1.5 s. Playback starts before loopback is required. The jack's own volume is left alone so other testing apps keep their levels. The loopback marks when the chirp left the speaker. If the loopback capture stays silent, the chirp is lined up from the microphone's direct hit, the same way the desktop app still returns a reading.

The Windows build uses an aux cable on the speaker jack and a detachable earphone mic in the microphone jack. Both open in shared mode. If another drone tool already has the cord, this app stays open, says so, and tries the jack again. It does not take the device away. The mic gain stays on the jack. The speed slider sets the time between chirps. It starts at 3 seconds, and runs from 6.0 s down to 1.6 s. The echo sensitivity bar opens or tightens the echo match. Mid is the same floor as before.

Each detection draws its picture on the right of the box, with the access point beside that picture: drones, aircraft, sky objects, land vehicles, water vehicles, and subs. The line runs from the detection to that card. The direct speaker-to-mic copy — up to 5 ms, plus the chirp length, plus a 2 ms guard — is zeroed in the residual and is not a contact. The search after that blank reports `echoDelayMs`, `echoLevelDbfs`, `echoDetected`, and a coarse `rangeMeters` (`delay * 343 / 2`). If nothing comes back, `echoDetected` is false and the residual is still returned.

### Run

The signal-processing tests run on any OS with the .NET 8 SDK:

```bash
dotnet test
```

`listen` prints one JSON object per 100 ms frame until Ctrl+C. `probe` plays a chirp every 3 seconds and prints one JSON object each time, until Ctrl+C. Starting the app with no argument runs `probe`, so opening the Windows exe starts the radar and the ping. On Linux, if Pulse is installed but not running, the app starts it. If Pulse cannot open, it uses ALSA.

Windows uses WASAPI. Linux uses PulseAudio or PipeWire (`libpulse-simple.so.0`). Android 1.5 runs the same listen and probe session. Probe plays the chirp again every 3 seconds until Stop. The radar is a 12 by 12 board with the sensor in the middle. A ping lights the range ring. A radio is pinned to one cell on that ring only when its signal distance agrees with the echo. The board keeps drones, mesh nodes when the ping says they are on a drone, weather balloons, airplanes, jets, and land, sea, and military vehicles. Ordinary Wi-Fi and evil-portal names stay hidden unless the ping has an echo and that radio is the one being carried. The chosen contact is drawn as a schematic that turns through a full circle about every 18 seconds. The lane around the ring is stable for a radio name; it is not a measured compass bearing. On Android 10 and later, allow the capture prompt so playback audio is the speaker loopback. If that prompt is denied, listen still returns the mic, and probe lines the chirp up with the direct hit. Each return is appended to `returns.jsonl`, and the latest one is also `last-return.json`.

```bash
dotnet run --project src/Shadow.Detector -f net8.0-windows -- listen
dotnet run --project src/Shadow.Detector -f net8.0 -- listen
```

Single-file apps:

```bash
dotnet publish src/Shadow.Detector -c Release -f net8.0-windows -r win-x64 --self-contained true -p:PublishSingleFile=true
dotnet publish src/Shadow.Detector -c Release -f net8.0 -r linux-x64 --self-contained true -p:PublishSingleFile=true
dotnet publish src/Shadow.Detector.Android -c Release -f net8.0-android -r android-arm64
```

Download the built apps on the phone or the PC from the `v1.6.0` release:

- Windows: https://github.com/shadowstrikersservices-svg/shadow-drone-detector/releases/download/v1.6.0/shadow-detector-win-x64.exe
- Linux: https://github.com/shadowstrikersservices-svg/shadow-drone-detector/releases/download/v1.6.0/shadow-detector-linux-x64
- PortMaster (aarch64 handheld): https://github.com/shadowstrikersservices-svg/shadow-drone-detector/releases/download/v1.6.0/shadowdronedetector.zip

Double-click `shadow-detector-win-x64.exe` to open the radar. It probes on its own. The probe is a 25 ms chirp from 1 kHz to 4 kHz. The echo delay is the range, and the echo level at that range is the size. `listen` and `probe` still select the mode. On Linux, `chmod +x shadow-detector-linux-x64` and run `./shadow-detector-linux-x64`. Linux needs PulseAudio, PipeWire, or ALSA.

The phone app needs the microphone permission. The probe chirp is audible and short.

The radar is one 5D box. X and Y are the decimal matrix, labeled 0.0 to 1.1. Z is the space: sea on the floor, ground in the middle, air on top. W is the reading, 0.40 for the ping and 1.00 when a contact is pinned. The inner cube is that fourth axis. V is the fifth axis: the matrix turns through a full circle about every 16 seconds, and the ping plane sweeps inside it. Colors are red, black, grey, silver, chrome, and white. Identifier models and their cells are not drawn on the box. The Windows and Android boards still draw the turning schematic for a live contact. The web node below keeps each model’s picture with its readings, without a cell.

## Identifier node

The identifier database is a local web page. The records on disk are encrypted. The page is the unlocked view, and it only listens on this machine.

What gets stored for each radio: SSID, BSSID, signal, and the picture file name. Wingspan, size class, kind, domain, military flag, cell, range, and pin are computed by the same radar code as the detector. The sample scene is an echo of −20 dBFS at 180 m. That is the board in `identifiers/picture.json` and in `identifiers/shadow-radar-5d-4k.png`.

The seed you can read and edit is `identifiers/catalog.json`. The running database is `identifiers/identifiers.node`. That file is ciphertext. It is not committed, because the passphrase is yours and is never written down.

The file format is `SDID`, version 1, then the PBKDF2 iteration count, a 16-byte salt, a 12-byte nonce, a 16-byte AES-GCM tag, and the ciphertext. The key is PBKDF2-HMAC-SHA256 of the passphrase, 200,000 iterations, 32 bytes. A wrong passphrase or a changed byte fails the tag check. Nothing in the file is the passphrase.

### Open it

From the repository root, with the .NET 8 SDK:

```bash
export SHADOW_IDENTIFIER_KEY='a long passphrase you choose'
dotnet run --project src/Shadow.IdentifierNode
```

On Windows PowerShell:

```powershell
$env:SHADOW_IDENTIFIER_KEY = 'a long passphrase you choose'
dotnet run --project src/Shadow.IdentifierNode
```

Then open http://127.0.0.1:8787/

The first run creates `identifiers/identifiers.node` from the catalog. Later runs open that file. Use the same passphrase. To start over from the catalog, stop the node and delete `identifiers/identifiers.node`. To change the passphrase, delete that file, set the new passphrase, and start again. The old file will not open with the new passphrase.

`SHADOW_IDENTIFIER_PORT` changes the port. The default is 8787. The listener is `127.0.0.1` only, so another machine cannot open it.

### Use the database

The search box matches SSID, BSSID, kind, name, or domain.

Add a radio with SSID, BSSID, and signal. Signal is dBm from −120 to 0, or a Wi-Fi percent from 1 to 100. The image field is optional. If you set it, the file must already be in `identifiers/images` and the name must be a plain file name such as `mavic.jpg`. The page reloads the board from the detector rules. Ordinary Wi-Fi and evil-portal names stay off the board unless the ping says that radio is the one being carried. A mesh name stays off until an echo is present.

The same readings are available without the page:

```bash
curl -s http://127.0.0.1:8787/api/picture
curl -s 'http://127.0.0.1:8787/api/identifiers?q=mavic'
curl -s -X POST http://127.0.0.1:8787/api/identifiers \
  -H 'content-type: application/json' \
  -d '{"ssid":"Radiosonde-9","bssid":"10:00:00:00:00:19","strength":-78,"image":"balloon.jpg"}'
```

After you edit `identifiers/catalog.json`, delete `identifiers/identifiers.node` so the next start reseeds, then refresh the exported reading:

```bash
dotnet run --project src/Shadow.IdentifierNode -- --export identifiers/picture.json
python3 tools/render_radar_4k.py
```

`--export` prints the decrypted picture and does not start the page. It still needs `SHADOW_IDENTIFIER_KEY`. If the node file is missing, export creates it from the catalog first.

### Return fields

- `mode`: `listen` or `probe`
- `residual`: mic samples after speaker rejection, 48 kHz mono. On a probe, the direct-path samples are zero and the later samples are the return.
- `residualLevelDbfs`
- `speakerPulseIgnored`: true when speaker audio was removed
- `returnAcknowledged`: true when this residual was handed back
- `echoDelayMs`, `echoLevelDbfs`, `echoDetected`, `rangeMeters`: set for a probe echo. `rangeMeters` is a coarse hint, not a survey measurement.
