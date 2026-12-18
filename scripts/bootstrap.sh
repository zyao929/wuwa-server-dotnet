#!/usr/bin/env bash
# One-command handoff bootstrap: verifies vendor archives and restores large/runtime data
# (373MB Tables, self-contained linux-arm64 / win-x64 binaries, test certificate).
# Usage: ./scripts/bootstrap.sh
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$HERE"
echo "[1/4] verify vendor archives"
( cd vendor && sha256sum -c SHA256SUMS )
echo "[2/4] restore Tables (2353 CSV)"
if [ ! -d Tables ] || [ "$(find Tables -name '*.csv' 2>/dev/null | wc -l)" -lt 2000 ]; then
  tar -xzf vendor/tables.tar.gz
fi
echo "[3/4] restore test certificate (data/cert)"
if [ ! -f data/cert/login.pfx ]; then
  mkdir -p data/cert data/players
  tar -xzf vendor/login-cert.tar.gz -C data
  chmod 600 data/cert/* 2>/dev/null || true
fi
echo "[4/4] restore self-contained binaries (dist/)"
mkdir -p dist/linux-arm64 dist/win-x64
if [ ! -x dist/linux-arm64/wuwa-server ]; then tar -xzf vendor/wuwa-linux-arm64.tar.gz -C dist/linux-arm64; fi
if [ ! -f dist/win-x64/wuwa-server.exe ]; then tar -xzf vendor/wuwa-win-x64.tar.gz -C dist/win-x64; fi
mkdir -p data/players
printf 'bootstrap done: Tables=%s csv, dist linux=%s, dist win=%s, cert=%s\n' \
  "$(find Tables -name '*.csv' | wc -l)" \
  "$([ -x dist/linux-arm64/wuwa-server ] && echo ok || echo missing)" \
  "$([ -f dist/win-x64/wuwa-server.exe ] && echo ok || echo missing)" \
  "$([ -f data/cert/login.pfx ] && echo ok || echo missing)"
