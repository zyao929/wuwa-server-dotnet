#!/usr/bin/env bash
# Copies the large/proprietary runtime data (Tables, cert, CDN cache) from an unpacked
# copy of the original backup package into this repository checkout.
# Usage: ./scripts/setup_local_data.sh "/path/to/鸣潮3.8私服_服务端_2026-11-18"
set -euo pipefail
SRC="${1:?用法: scripts/setup_local_data.sh <解压后的包根目录>}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -d "$SRC/3_配表数据" ] || { echo "缺少 $SRC/3_配表数据"; exit 1; }
[ -d "$SRC/1_服务端代码/data/cert" ] || { echo "缺少 $SRC/1_服务端代码/data/cert"; exit 1; }
echo "复制配表（约 370MB）..."
rm -rf "$HERE/Tables"
cp -a "$SRC/3_配表数据" "$HERE/Tables"
mkdir -p "$HERE/data/cert" "$HERE/data/cdn_cache" "$HERE/data/players"
cp -a "$SRC/1_服务端代码/data/cert/." "$HERE/data/cert/"
chmod 600 "$HERE/data/cert/"* 2>/dev/null || true
if [ -f "$SRC/1_服务端代码/data/cdn_cache/index_official.b64" ]; then
  cp -a "$SRC/1_服务端代码/data/cdn_cache/index_official.b64" "$HERE/data/cdn_cache/"
fi
echo "完成：Tables=$(find "$HERE/Tables" -name '*.csv' | wc -l) 张；证书/口令已复制（请勿提交）。"
