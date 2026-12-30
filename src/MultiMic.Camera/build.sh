#!/bin/sh
# Builds both files into native/. Needs Zig (ziglang.org): sh build.sh <path to zig>
set -e
cd "$(dirname "$0")"
mkdir -p native
F="-target x86_64-windows-gnu -O2 -std=c++17 -fms-extensions -Wall -Wno-unused -Wno-dll-attribute-on-redeclaration -s"
"$1" c++ $F -shared source.cpp -o native/MultiMic.CameraSource.dll -lmfplat -lmfuuid -lole32 -ladvapi32 &
"$1" c++ $F -municode reader.cpp -o native/MultiMic.Camera.exe -lmfplat -lmf -lmfreadwrite -lmfuuid -lole32 -ladvapi32 -lshell32 -luuid -lcfgmgr32 -lsetupapi &
wait
rm -f native/*.lib native/*.pdb
ls -l native
