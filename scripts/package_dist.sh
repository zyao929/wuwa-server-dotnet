#!/usr/bin/env bash
# Builds self-contained single-file distributions and bundles data directories.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$HERE"
export DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x40000000
DOTNET_BIN="${DOTNET:-$(command -v dotnet || echo /root/.dotnet/dotnet)}"
for RID in linux-arm64 win-x64; do
  "$DOTNET_BIN" publish -c Release -r "$RID" --self-contained true -p:PublishSingleFile=true \
    -p:DebugType=None -p:DebugSymbols=false -o "dist/$RID" --nologo
  rm -rf "dist/$RID/ProtocolData" "dist/$RID/Tables" "dist/$RID/data" "dist/$RID/dist" "dist/$RID/web.config" "dist/$RID/aspnetcorev2_inprocess.dll" "dist/$RID/wuwa-server.staticwebassets.endpoints.json"
  cp -a ProtocolData Tables data "dist/$RID/"
  rm -f "dist/$RID/data/players/"*.json "dist/$RID/data/players/next_id.txt"
  mkdir -p "dist/$RID/data/players"
  rm -rf "dist/$RID/data/players/players"
done
du -sh dist/*
