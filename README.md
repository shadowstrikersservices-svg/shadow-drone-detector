# shadow-drone-detector

Passive drone detection for Windows — BLE + Wi-Fi Remote ID, video-link fingerprinting, acoustic hints, A-GPS range/bearing. No SDR.

BLE, Wi-Fi Remote ID, video-link fingerprinting, and A-GPS are not in this tree yet. The acoustic sensor is.

## Acoustic sensor

Two modes. Sound that is only the PC speaker is not a detection. The microphone data after that rejection is always returned (`returnAcknowledged`), including when the residual is quiet.

**Listen** does not play anything. Each frame is the microphone plus a loopback of the default speaker. When that loopback matches the mic, the copy is subtracted and `speakerPulseIgnored` is true. When it does not match, the mic is left alone. The residual samples come back either way.

**Probe** plays one short chirp (15 ms, peak amplitude 0.2) and records about 250 ms. The loopback marks when the chirp left the speaker. The direct speaker-to-mic copy — up to 5 ms, plus the chirp length, plus a 2 ms guard — is zeroed in the residual and is not a contact. The search after that blank reports `echoDelayMs`, `echoLevelDbfs`, `echoDetected`, and a coarse `rangeMeters` (`delay * 343 / 2`). If nothing comes back, `echoDetected` is false and the residual is still returned.

### Run

The signal-processing tests run on any OS with the .NET 8 SDK:

```bash
dotnet test
```

`listen` prints one JSON object per 100 ms frame until Ctrl+C. `probe` plays a chirp every 3 seconds and prints one JSON object each time, until Ctrl+C.

Windows uses WASAPI. Linux uses PulseAudio or PipeWire (`libpulse-simple.so.0`). Android 1.2 runs the same listen and probe session. Probe plays the chirp again every 3 seconds until Stop. On Android 10 and later, allow the capture prompt so playback audio is the speaker loopback. If that prompt is denied, listen still returns the mic, and probe lines the chirp up with the direct hit. Each return is appended to `returns.jsonl`, and the latest one is also `last-return.json`.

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

The phone app needs the microphone permission. The probe chirp is audible and short.

### Return fields

- `mode`: `listen` or `probe`
- `residual`: mic samples after speaker rejection, 48 kHz mono. On a probe, the direct-path samples are zero and the later samples are the return.
- `residualLevelDbfs`
- `speakerPulseIgnored`: true when speaker audio was removed
- `returnAcknowledged`: true when this residual was handed back
- `echoDelayMs`, `echoLevelDbfs`, `echoDetected`, `rangeMeters`: set for a probe echo. `rangeMeters` is a coarse hint, not a survey measurement.
