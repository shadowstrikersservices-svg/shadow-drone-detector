# Shadow Drone Detector for PortMaster

aarch64 handheld port for the Anbernic RG35XX+ on KNULLI. There is no browser. The app draws the 640 by 480 panel itself: the 5D box, the sonar line, and the radio list. The chirp repeats every 3 seconds. Pulse or ALSA has to be on the device. An SDR dongle is not used unless one is plugged in.

On KNULLI, PortMaster lives in `/userdata/roms/ports/`. Install `shadowdronedetector.zip` from PortMaster, or put `Shadow Drone Detector.sh` and the `shadowdronedetector` folder both in `/userdata/roms/ports/`. The log is `shadowdronedetector/log.txt`. If the port closes, that file has the error, and the screen stays up for a few seconds so you can read it.

The Windows app, with the radar, camera, radio, and local weather, is the other download on the same release.
