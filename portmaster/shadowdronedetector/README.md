# Shadow Drone Detector for PortMaster

aarch64 handheld port. The launch script starts the Linux probe. The chirp repeats every 3 seconds. PulseAudio or PipeWire has to be on the device. An SDR dongle is not used unless one is plugged in.

On KNULLI, PortMaster lives in `/userdata/roms/ports/`. Install `shadowdronedetector.zip` from PortMaster, or put `Shadow Drone Detector.sh` and the `shadowdronedetector` folder both in `/userdata/roms/ports/`. The log is `shadowdronedetector/log.txt`. If the port closes, that file has the error, and the screen stays up for a few seconds so you can read it.

The Windows app, with the radar, camera, radio, and local weather, is the other download on the same release.
