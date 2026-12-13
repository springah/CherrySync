#!/bin/sh
# Draws the Switch screens into BMP pictures on a PC (Linux or WSL, needs gcc). Run .\build.ps1 once first,
# because the fonts and images in switch/romfs are made by the build.
#   sh switch/preview/preview.sh [outDir]      default outDir: switch/preview/out
set -e
here=$(cd "$(dirname "$0")" && pwd)
out=${1:-$here/out}
mkdir -p "$out"
gcc -O1 -w -D_GNU_SOURCE -D__SWITCH__ -I"$here/stub" -I"$here/../source" "$here/preview.c" "$here/../source/gfx.c" -lm -o /tmp/cherrysync_preview
NX_ROMFS="$here/../romfs" NX_SD="$out/sd" /tmp/cherrysync_preview "$out"
