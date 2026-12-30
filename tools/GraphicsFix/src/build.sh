#!/bin/sh
# Builds ../d3d11.dll and its checksum on Linux. Needs: apt install gcc-mingw-w64-x86-64
set -e
cd "$(dirname "$0")"
x86_64-w64-mingw32-windres d3d11_shim.rc -O coff -o version.o
x86_64-w64-mingw32-gcc -O2 -shared -static -s -Wl,--no-insert-timestamp -o ../d3d11.dll d3d11_shim.c version.o -luuid -ldxguid
rm version.o
cd .. && sha256sum d3d11.dll > d3d11.dll.sha256
