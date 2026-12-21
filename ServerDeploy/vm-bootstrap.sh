#!/usr/bin/env bash
set -euo pipefail

GAME_DOMAIN="${1:-}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GAME_DIR="/home/ubuntu/game-server"

if [[ -z "${GAME_DOMAIN}" || "${GAME_DOMAIN}" == "YOUR_GAME_DOMAIN" ]]; then
  echo "Usage: sudo $0 <YOUR_GAME_DOMAIN>" >&2
  exit 1
fi

if [[ "${EUID}" -ne 0 ]]; then
  echo "Error: run this script with sudo." >&2
  exit 1
fi

echo "[1/5] Opening TCP ports 80 and 443 in iptables and persisting rules..."
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq curl gnupg debian-keyring debian-archive-keyring apt-transport-https rsync iptables-persistent netfilter-persistent

open_tcp_port() {
  local port="$1"
  if ! iptables -C INPUT -p tcp -m state --state NEW --dport "${port}" -j ACCEPT 2>/dev/null; then
    iptables -I INPUT 1 -p tcp -m state --state NEW --dport "${port}" -j ACCEPT
  fi
}

open_tcp_port 80
open_tcp_port 443
netfilter-persistent save

echo "[2/5] Installing Caddy from official apt repository..."
if ! command -v caddy >/dev/null 2>&1; then
  curl -1sLf 'https://dl.cloudsmith.io/public/caddy/stable/gpg.key' \
    | gpg --dearmor --yes -o /usr/share/keyrings/caddy-stable-archive-keyring.gpg
  curl -1sLf 'https://dl.cloudsmith.io/public/caddy/stable/debian.deb.txt' \
    > /etc/apt/sources.list.d/caddy-stable.list
  chmod o+r /usr/share/keyrings/caddy-stable-archive-keyring.gpg
  chmod o+r /etc/apt/sources.list.d/caddy-stable.list
  apt-get update -qq
  apt-get install -y -qq caddy
fi

echo "[3/5] Installing Caddyfile for ${GAME_DOMAIN}..."
mkdir -p /var/log/caddy
chown -R caddy:caddy /var/log/caddy
sed "s|{\$GAME_DOMAIN}|${GAME_DOMAIN}|g" "${SCRIPT_DIR}/Caddyfile" > /etc/caddy/Caddyfile
caddy validate --config /etc/caddy/Caddyfile

echo "[4/5] Preparing ${GAME_DIR} and installing unity-gameserver.service..."
mkdir -p "${GAME_DIR}"
chown -R ubuntu:ubuntu "${GAME_DIR}"
install -m 0644 "${SCRIPT_DIR}/unity-gameserver.service" /etc/systemd/system/unity-gameserver.service
systemctl daemon-reload

echo "[5/5] Enabling services..."
systemctl enable --now caddy
systemctl reload caddy
systemctl enable unity-gameserver

if [[ -x "${GAME_DIR}/GameServer.x86_64" || -x "${GAME_DIR}/server.x86_64" || -x "${GAME_DIR}/server.arm64" ]]; then
  systemctl restart unity-gameserver
else
  echo "Bootstrap complete. Deploy your Unity server build with deploy-server.sh to start unity-gameserver."
fi
