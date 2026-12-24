#!/bin/sh
# Draws every .svg here with Chromium, as the .png beside it: what SvgImageTests compares Cis's pictures with.
# Run with the path of a chrome-headless-shell (Playwright installs one). The .png files are committed.
# Written with 159.0.
set -e
cd "$(dirname "$0")"
for svg in *.svg; do
    width=$(sed -n '1s/.* width="\([0-9]*\)".*/\1/p' "$svg")
    height=$(sed -n '1s/.* height="\([0-9]*\)".*/\1/p' "$svg")
    "$1" --hide-scrollbars --default-background-color=00000000 --force-color-profile=srgb \
        --window-size="$width,$height" --screenshot="${svg%.svg}.png" "file://$PWD/$svg" 2>/dev/null
done
