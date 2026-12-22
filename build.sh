#!/usr/bin/env bash
# Same as build.ps1, with Mono's compiler (Linux/macOS). NX_MANAGED = folder holding NXOpen.dll etc.
#   NX_MANAGED=/path/to/NXBIN/managed ./build.sh
set -euo pipefail
cd "$(dirname "$0")"
NX="${NX_MANAGED:?set NX_MANAGED to the folder that has NXOpen.dll}"
mkdir -p bin
mcs -target:library -sdk:4.5 -platform:x64 -optimize+ \
  -r:System.Windows.Forms -r:System.Drawing -r:System.IO.Compression -r:System.Xml \
  -r:"$NX/NXOpen.dll" -r:"$NX/NXOpenUI.dll" -r:"$NX/NXOpen.UF.dll" -r:"$NX/NXOpen.Utilities.dll" \
  -out:bin/KenestoNX.dll src/*.cs
RES=(-resource:bin/KenestoNX.dll,payload/startup/KenestoNX.dll)
for f in nx/startup/*;     do RES+=(-resource:"$f",payload/startup/"$(basename "$f")"); done
for f in nx/application/*; do RES+=(-resource:"$f",payload/application/"$(basename "$f")"); done
mcs -target:winexe -sdk:4.5 -platform:x64 -optimize+ -win32icon:setup/kenesto.ico \
  -r:System.Windows.Forms -r:System.Drawing "${RES[@]}" -out:bin/KenestoNX-Setup.exe setup/Setup.cs
echo "Built bin/KenestoNX.dll and bin/KenestoNX-Setup.exe"
