# Shadow Drone Detector for PortMaster

aarch64 handheld port for the Anbernic RG35XX+ on KNULLI. There is no browser. The app draws the 640 by 480 panel itself: the 5D box, the sonar line, and the radio list. The chirp repeats every 3 seconds. Pulse or ALSA has to be on the device. An SDR dongle is not used unless one is plugged in.

On KNULLI, unzip so these two files are directly in `/userdata/roms/ports/` (the root of the ports folder, not inside another folder):

- `Shadow Drone Detector.sh`
- `shadow-detector.aarch64`

The log is `/userdata/roms/ports/shadowdronedetector/log.txt`.

The Windows app, with the radar, camera, radio, and local weather, is the other download on the same release.
