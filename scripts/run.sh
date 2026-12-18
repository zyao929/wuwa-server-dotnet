#!/usr/bin/env bash
# Start the .NET 9 server. Usage: ./scripts/run.sh [--dev]
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export WUWA_ROOT="${WUWA_ROOT:-$HERE}"
export DOTNET_gcServer="${DOTNET_gcServer:-0}"
export DOTNET_GCHeapHardLimit="${DOTNET_GCHeapHardLimit:-0x40000000}"
if [ "${1:-}" = "--dev" ]; then
  export WUWA_DEV_MODE=1 WUWA_DEV_TOKEN="${WUWA_DEV_TOKEN:-tok}" WUWA_ENCRYPT_TYPE="${WUWA_ENCRYPT_TYPE:-0}"
  export WUWA_HTTP_BIND="${WUWA_HTTP_BIND:-127.0.0.1}" WUWA_KCP_BIND="${WUWA_KCP_BIND:-127.0.0.1}"
fi
ARCH="$(uname -m)"
case "$ARCH" in
  aarch64|arm64) PUB="$HERE/dist/linux-arm64/wuwa-server" ;;
  x86_64|amd64)  PUB="$HERE/dist/linux-x64/wuwa-server" ;;
  *) PUB="$HERE/dist/linux-$ARCH/wuwa-server" ;;
esac
if [ -x "$PUB" ]; then
  exec "$PUB"
else
  DOTNET_BIN="${DOTNET:-$(command -v dotnet || echo /root/.dotnet/dotnet)}"
  exec "$DOTNET_BIN" "$HERE/bin/Release/net9.0/wuwa-server.dll"
fi
