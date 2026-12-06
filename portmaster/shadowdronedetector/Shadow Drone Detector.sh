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
GAMEDIR="$PORTS_DIR/shadowdronedetector"
if [ ! -d "$GAMEDIR" ] && [ -n "$directory" ] && [ -d "/$directory/ports/shadowdronedetector" ]; then
  GAMEDIR="/$directory/ports/shadowdronedetector"
fi

CONFDIR="$GAMEDIR/conf"
mkdir -p "$CONFDIR" "$GAMEDIR"
cd "$GAMEDIR" || {
  echo "Could not open $GAMEDIR"
  echo "On KNULLI the script and the shadowdronedetector folder both belong in /userdata/roms/ports/"
  sleep 12
  exit 1
}

> "$GAMEDIR/log.txt" && exec > >(tee "$GAMEDIR/log.txt") 2>&1

echo "Shadow Drone Detector"
echo "Ports folder: $PORTS_DIR"
echo "Game folder: $GAMEDIR"
echo "PortMaster: ${controlfolder:-none}"

export XDG_DATA_HOME="$CONFDIR"
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/var/run}"
export SDL_GAMECONTROLLERCONFIG="$sdl_controllerconfig"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$CONFDIR"
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
export HOME="${HOME:-/userdata/system}"
# RG35XX+ panel is 640x480. Knulli hands the screen to kmsdrm after EmulationStation steps aside.
if [ -z "$SDL_VIDEODRIVER" ]; then
  export SDL_VIDEODRIVER=kmsdrm
fi
export SDL_VIDEO_KMSDRM_DEV_INDEX="${SDL_VIDEO_KMSDRM_DEV_INDEX:-0}"

ARCH="${DEVICE_ARCH:-aarch64}"
BIN="$GAMEDIR/shadow-detector.${ARCH}"
if [ ! -f "$BIN" ] && [ -f "$GAMEDIR/shadow-detector.aarch64" ]; then
  BIN="$GAMEDIR/shadow-detector.aarch64"
  ARCH="aarch64"
fi
if [ ! -f "$BIN" ]; then
  echo "Missing $BIN"
  ls -la "$GAMEDIR"
  sleep 12
  exit 1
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
