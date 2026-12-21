#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
ENV_FILE="${SCRIPT_DIR}/.env"
REMOTE_GAME_DIR="~/game-server"

if [[ -f "${ENV_FILE}" ]]; then
  set -a
  # shellcheck disable=SC1090
  source "${ENV_FILE}"
  set +a
fi

LOCAL_BUILD_DIR="${LOCAL_BUILD_DIR:-${REPO_ROOT}/Builds/LinuxServer}"

VM_USER_HOST="${1:-${VM_USER_HOST:-}}"
SSH_KEY="${2:-${SSH_KEY:-}}"

if [[ -z "${VM_USER_HOST}" || -z "${SSH_KEY}" ]]; then
  echo "Usage: $0 <VM_USER_HOST> <SSH_KEY>" >&2
  echo "Or define VM_USER_HOST and SSH_KEY in ServerDeploy/.env" >&2
  exit 1
fi

SSH_KEY="${SSH_KEY/#\~/${HOME}}"

if [[ ! -d "${LOCAL_BUILD_DIR}" ]]; then
  echo "Error: ${LOCAL_BUILD_DIR} does not exist. Build the Linux Dedicated Server (default: Builds/LinuxServer) first." >&2
  exit 1
fi

if [[ ! -f "${SSH_KEY}" ]]; then
  echo "Error: SSH key not found at ${SSH_KEY}" >&2
  exit 1
fi

SSH_OPTS=(-i "${SSH_KEY}" -o StrictHostKeyChecking=accept-new -o BatchMode=yes)
SSH_RSH="$(printf '%q ' ssh "${SSH_OPTS[@]}")"

echo "[1/5] Stopping unity-gameserver on ${VM_USER_HOST}..."
ssh "${SSH_OPTS[@]}" "${VM_USER_HOST}" "mkdir -p ${REMOTE_GAME_DIR} && sudo systemctl stop unity-gameserver || true"

echo "[2/5] Syncing ${LOCAL_BUILD_DIR}/ to ${VM_USER_HOST}:${REMOTE_GAME_DIR}/..."
rsync -avz --delete \
  --exclude='server.log' \
  -e "${SSH_RSH}" \
  "${LOCAL_BUILD_DIR}/" "${VM_USER_HOST}:${REMOTE_GAME_DIR}/"

echo "[3/5] Setting executable permissions on server binary..."
ssh "${SSH_OPTS[@]}" "${VM_USER_HOST}" \
  "chmod +x ${REMOTE_GAME_DIR}/GameServer.x86_64 ${REMOTE_GAME_DIR}/server.x86_64 ${REMOTE_GAME_DIR}/server.arm64 2>/dev/null || true"

echo "[4/5] Restarting unity-gameserver..."
ssh "${SSH_OPTS[@]}" "${VM_USER_HOST}" "sudo systemctl restart unity-gameserver"

echo "[5/5] Startup log (first 20 lines of server.log):"
ssh "${SSH_OPTS[@]}" "${VM_USER_HOST}" \
  "sleep 3; for _ in \$(seq 1 12); do [[ -s ${REMOTE_GAME_DIR}/server.log ]] && break; sleep 1; done; head -n 20 ${REMOTE_GAME_DIR}/server.log"
