#!/bin/bash
# Builds MicPilot-Setup.exe. Needs: Inno Setup 7 (ISCC), and in $PARTS the two official installers that go inside.
#   PARTS=... ISCC=... OUT=... setup/build.sh [try]     (try: a copy to look at, without administrator, driver or autostart)
set -e
cd "$(dirname "$0")/.."
DOTNET="/c/Program Files/dotnet/dotnet.exe"; STAGE="$OUT/stage"
echo "1e4789b5cae57483bf4f2f1e8fe7580e0fec466fb440eefd39230765b2eed77f32bcbe661ca3bc68450446ffb082798c3e628a0388f53096a738a464bf13d58d *$PARTS/windowsdesktop-runtime-10.0.16-win-x64.exe" | sha512sum -c -
echo "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a *$PARTS/USBip-0.9.8.1-x64.exe" | sha256sum -c -
rm -rf "$STAGE"
"$DOTNET" build src/MultiMic.App -c Release -p:Tools=false -o "$STAGE" --nologo | grep -E ' error |Error\(s\)' | sort -u
"$ISCC" //Qp "//DStage=$(cygpath -w "$STAGE")" "//DParts=$(cygpath -w "$PARTS")" "//O$(cygpath -w "$OUT")" ${1:+//DTry} "$(cygpath -w setup/MicPilot.iss)"
