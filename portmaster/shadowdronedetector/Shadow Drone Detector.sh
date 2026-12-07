#!/bin/bash
# KNULLI keeps ports in /userdata/roms/ports. Other firmwares use /roms/ports.
set +e
set +u

XDG_DATA_HOME=${XDG_DATA_HOME:-$HOME/.local/share}

if [ -d "/userdata/roms/ports/PortMaster/" ]; then
  controlfolder="/userdata/roms/ports/PortMaster"
elif [ -d "/opt/system/Tools/PortMaster/" ]; then
  controlfolder="/opt/system/Tools/PortMaster"
elif [ -d "/opt/tools/PortMaster/" ]; then
  controlfolder="/opt/tools/PortMaster"
elif [ -d "$XDG_DATA_HOME/PortMaster/" ]; then
  controlfolder="$XDG_DATA_HOME/PortMaster"
elif [ -d "/roms/ports/PortMaster/" ]; then
  controlfolder="/roms/ports/PortMaster"
elif [ -d "/roms2/ports/PortMaster/" ]; then
  controlfolder="/roms2/ports/PortMaster"
else
  controlfolder=""
fi

if [ -n "$controlfolder" ] && [ -f "$controlfolder/control.txt" ]; then
  source "$controlfolder/control.txt"
  [ -f "${controlfolder}/mod_${CFW_NAME}.txt" ] && source "${controlfolder}/mod_${CFW_NAME}.txt"
  get_controls
else
  get_controls() { :; }
  pm_platform_helper() { :; }
  pm_finish() { :; }
  ESUDO=""
  GPTOKEYB=""
fi

SOURCE="${BASH_SOURCE[0]}"
while [ -L "$SOURCE" ]; do
  DIR="$(cd -P "$(dirname "$SOURCE")" && pwd)"
  SOURCE="$(readlink "$SOURCE")"
  case "$SOURCE" in
    /*) ;;
    *) SOURCE="$DIR/$SOURCE" ;;
  esac
done
PORTS_DIR="$(cd -P "$(dirname "$SOURCE")" && pwd)"
# KNULLI launches the .sh from the root of /userdata/roms/ports.
# The program has to sit in that same folder, not only inside a subfolder.
BIN=""
for candidate in \
  "$PORTS_DIR/shadow-detector.aarch64" \
  "$PORTS_DIR/shadow-detector" \
  "$PORTS_DIR/shadowdronedetector/shadow-detector.aarch64" \
  "$PORTS_DIR/shadowdronedetector/shadow-detector"
do
  if [ -f "$candidate" ]; then
    BIN="$candidate"
    break
  fi
done

GAMEDIR="$PORTS_DIR/shadowdronedetector"
CONFDIR="$GAMEDIR/conf"
mkdir -p "$CONFDIR"
ARCH="${DEVICE_ARCH:-aarch64}"
if [ -z "$BIN" ]; then
  echo "Missing shadow-detector.aarch64"
  echo "On KNULLI these files belong together in /userdata/roms/ports/ :"
  echo "  Shadow Drone Detector.sh"
  echo "  shadow-detector.aarch64"
  ls -la "$PORTS_DIR"
  sleep 12
  exit 1
fi

> "$GAMEDIR/log.txt" && exec > >(tee "$GAMEDIR/log.txt") 2>&1

echo "Shadow Drone Detector"
echo "Ports folder: $PORTS_DIR"
echo "Game folder: $GAMEDIR"
echo "Program: $BIN"
echo "PortMaster: ${controlfolder:-none}"

export XDG_DATA_HOME="$CONFDIR"
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/var/run}"
export SDL_GAMECONTROLLERCONFIG="$sdl_controllerconfig"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$CONFDIR"
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
export HOME="${HOME:-/userdata/system}"
# This KNULLI kernel has /dev/fb0 and no /dev/dri. Forcing kmsdrm leaves the panel blank.
if [ -e /dev/dri/card0 ] || [ -e /dev/dri/card1 ]; then
  if [ -z "$SDL_VIDEODRIVER" ]; then
    export SDL_VIDEODRIVER=kmsdrm
  fi
  export SDL_VIDEO_KMSDRM_DEV_INDEX="${SDL_VIDEO_KMSDRM_DEV_INDEX:-0}"
else
  unset SDL_VIDEODRIVER
fi
if [ -e /dev/fb0 ]; then
  chmod 666 /dev/fb0 2>/dev/null || true
fi
# The built-in codec can play the chirp. A USB microphone is the capture path.
modprobe snd-usb-audio 2>/dev/null || true

# KNULLI only lists scripts that sit directly in /userdata/roms/ports.
KNULLI_PORTS="/userdata/roms/ports"
if [ -d "$KNULLI_PORTS" ] && [ "$PORTS_DIR" != "$KNULLI_PORTS" ]; then
  cp -f "$SOURCE" "$KNULLI_PORTS/Shadow Drone Detector.sh"
  chmod +x "$KNULLI_PORTS/Shadow Drone Detector.sh"
  if [ -n "$BIN" ]; then
    cp -f "$BIN" "$KNULLI_PORTS/shadow-detector.aarch64"
    chmod +x "$KNULLI_PORTS/shadow-detector.aarch64"
  fi
  echo "Installed launcher into $KNULLI_PORTS"
fi

$ESUDO chmod +x "$BIN"

if [ -n "$GPTOKEYB" ]; then
  $GPTOKEYB "shadow-detector.${ARCH}" &
fi
pm_platform_helper "$BIN"
"$BIN"
code=$?
echo "shadow-detector exited $code"
if [ "$code" -ne 0 ]; then
  echo "If this says a library is missing, KNULLI needs Pulse or ALSA."
  sleep 12
fi
pm_finish
exit "$code"
