#!/usr/bin/env bash
# Linux systemd deployment for the .NET 9 server.
# Usage: sudo WUWA_HOST=<公网/内网 IP 或域名> bash scripts/deploy.sh [install_dir]
set -euo pipefail
HOST="${WUWA_HOST:?必须显式提供 WUWA_HOST（下发给客户端的可达 IP/域名）}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="${1:-/opt/wuwa-server}"
ENV_FILE=/etc/default/wuwa-server

mkdir -p "$DEST"
if [ -d "$HERE/dist/linux-x64" ] && [ "$(uname -m)" = "x86_64" ]; then BIN="$HERE/dist/linux-x64/wuwa-server"; \
elif [ -d "$HERE/dist/linux-arm64" ] && [ "$(uname -m)" = "aarch64" ]; then BIN="$HERE/dist/linux-arm64/wuwa-server"; \
else BIN="$HERE/bin/Release/net9.0/wuwa-server.dll"; fi
cp -a "$HERE/ProtocolData" "$HERE/Tables" "$HERE/data" "$DEST/"
rm -rf "$DEST/data/players"; mkdir -p "$DEST/data/players"
chown -R root:root "$DEST"; chmod -R a+rX "$DEST"

cat > "$ENV_FILE" <<ENV
WUWA_ROOT=$DEST
WUWA_HOST=$HOST
WUWA_HTTP_BIND=0.0.0.0
WUWA_KCP_BIND=0.0.0.0
WUWA_HTTP_PORT=5500
WUWA_KCP_PORT=13100
WUWA_HTTPS_PORT=443
WUWA_ENCRYPT_TYPE=2
WUWA_LOGIN_RPM=30
DOTNET_gcServer=0
ENV
chmod 600 "$ENV_FILE"

cat > /etc/systemd/system/wuwa-server.service <<UNIT
[Unit]
Description=Wuwa 3.8 Server (.NET 9)
After=network-online.target
Wants=network-online.target
[Service]
Type=simple
User=root
WorkingDirectory=$DEST
EnvironmentFile=$ENV_FILE
ExecStart=$BIN
Restart=always
RestartSec=5
LimitNOFILE=65535
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ReadWritePaths=$DEST/data
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable --now wuwa-server
sleep 3
systemctl status wuwa-server --no-pager | head -20 || true
echo "部署完成：$DEST"
echo "云端安全组/防火墙只需放行：13100/udp、5500/tcp、443/tcp（若 443 因权限降到 8443，再放行 8443/tcp）"
echo "存档目录：$DEST/data/players（首次启动为空，供真实玩家写入）"
echo "证书/口令：$DEST/data/cert/login.pfx + pass.txt，公网部署请先替换"
echo "系统服务：systemctl status wuwa-server / journalctl -u wuwa-server -f"
