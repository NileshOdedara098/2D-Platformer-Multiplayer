# Build & Deploy Guide

This repository uses local Unity builds paired with **secret-free GitHub Actions** (`.github/workflows/build-and-verify.yml` and `.github/workflows/deploy-webgl.yml`). No Unity license secrets are stored in GitHub.

## 1. Supported Build Targets

| Target | Platform / Subtarget | Architecture | Build Profile / API | Default Output Path |
| :--- | :--- | :--- | :--- | :--- |
| **WebGL Client** (GitHub Pages) | `WebGL` (`m_BuildTarget: 20`, `m_Subtarget: 0`) | WASM (single-threaded) | `Assets/Settings/Build Profiles/WebGL.asset` | `WebGLBuild/` |
| **Linux Dedicated Server** (Production) | `StandaloneLinux64` (`m_BuildTarget: 24`, `m_Subtarget: 1`) | `x86_64` | `Assets/Settings/Build Profiles/LinuxDedicatedServer.asset` | `Builds/LinuxServer/GameServer.x86_64` |
| **Windows Dedicated Server** (Local Test) | `StandaloneWindows64` (`StandaloneBuildSubtarget.Server`) | `x86_64` | `BuildPlayerOptions` in `BuildAutomationTool.cs` | `Builds/WindowsServer/GameServer.exe` |

> **Pre-build & post-build reports** are written automatically to `Logs/build-verification-webgl.json`, `Logs/build-verification-linuxserver.json`, and `Logs/build-verification-windowsserver.json`.

## 2. Interactive Build Steps (Unity Editor)

1. Run pre-build validation first via **Build → Verify Build Setup (Pre-Build Checks)**. This checks:
   - Build Profile target/subtarget and scene list (`Assets/Scenes/MainMenu.unity` at index `0`, `Assets/Scenes/GamePlay.unity` at index `1`).
   - WebGL settings (`decompressionFallback = true`, `threadsSupport = false`, `stripEngineCode`, Brotli compression, `Medium` stripping).
   - Server settings (`dedicatedServerOptimizations = true`).
   - `Assets/StreamingAssets/server-config.json` security (no `127.0.0.1`, `192.168.*`, or `BEGIN PRIVATE KEY`).
   - `Assets/DefaultNetworkPrefabs.asset` and `Assets/_Project/Network/NetworkPrefabsList.asset` integrity (`NetworkObject` + `RoomEntity`).
   - Missing script scan across `Assets/Prefabs/`.
2. Open **Build → Open Build Release Window** (or use the direct menu items under **Build/**).
3. Select options (**Development Build**, **Clean Output**, **Reveal Folder**) and click the target button:
   - **Build WebGL -> WebGLBuild/ (GitHub Pages)** — also writes `WebGLBuild/.nojekyll` so GitHub Pages skips Jekyll processing.
   - **Build Linux Dedicated Server** — outputs to `Builds/LinuxServer/GameServer.x86_64`.
   - **Build Windows Dedicated Server (Local Test)** — outputs to `Builds/WindowsServer/GameServer.exe`.
   - **Build All (WebGL + Linux Server)** — builds both sequentially.
4. For WebGL releases, commit and push `WebGLBuild/` to `main`:
   ```bash
   git add WebGLBuild
   git commit -m "Update WebGL build"
   git push origin main
   ```
   `.github/workflows/deploy-webgl.yml` deploys `WebGLBuild/` to GitHub Pages automatically (also runnable manually via `workflow_dispatch`).

## 3. Automated / CLI Build (Batchmode)

`BuildAutomationTool` exposes five `-executeMethod` entry points that exit with code `0` on success or `1` on failure.

Supported custom CLI flags:
- `-outputPath <path>` (or `-customBuildPath <path>`) — overrides the default output path.
- `-development` — enables `BuildOptions.Development`.

### PowerShell (Windows)

```powershell
$Unity = "C:\Program Files\Unity\Hub\Editor\6000.7.0f1\Editor\Unity.exe"
$Project = (Get-Location).Path

# Pre-build verification only (WebGL + Linux Server)
& $Unity -batchmode -nographics -quit -projectPath $Project -executeMethod BuildAutomationTool.VerifyAllFromCI -logFile Logs/ci-verify.log

# Build WebGL -> WebGLBuild/
& $Unity -batchmode -nographics -quit -projectPath $Project -executeMethod BuildAutomationTool.BuildWebGLFromCI -outputPath WebGLBuild -logFile Logs/ci-webgl.log

# Build Linux Dedicated Server -> Builds/LinuxServer/GameServer.x86_64
& $Unity -batchmode -nographics -quit -projectPath $Project -executeMethod BuildAutomationTool.BuildLinuxServerFromCI -outputPath Builds/LinuxServer/GameServer.x86_64 -logFile Logs/ci-linuxserver.log

# Build Windows Dedicated Server -> Builds/WindowsServer/GameServer.exe
& $Unity -batchmode -nographics -quit -projectPath $Project -executeMethod BuildAutomationTool.BuildWindowsServerFromCI -outputPath Builds/WindowsServer/GameServer.exe -logFile Logs/ci-winserver.log

# Build WebGL + Linux Server together
& $Unity -batchmode -nographics -quit -projectPath $Project -executeMethod BuildAutomationTool.BuildAllFromCI -logFile Logs/ci-all.log
```

<details>
<summary>CI Workflows in .github/workflows/</summary>

- **`.github/workflows/build-and-verify.yml`** (runs on push/PR to `main` touching `Assets/**`, `ProjectSettings/**`, `Packages/**`, `WebGLBuild/**`, `.github/workflows/**`, or `workflow_dispatch`):
  - Validates `ProjectSettings.asset` flags (`webGLCompressionFormat`, `webGLDecompressionFallback`, `webGLThreadsSupport`, `dedicatedServerOptimizations`).
  - Verifies both Build Profiles and both scenes exist.
  - Security-checks `Assets/StreamingAssets/server-config.json` and confirms no `secrets.UNITY_*` references exist.
  - Enforces one-`MonoBehaviour`-per-file naming across `Assets/Scripts/`.
  - Validates workflow YAML syntax.
  - Checks exported `WebGLBuild/` structure (`index.html`, `TemplateData/`, `Build/*.loader.js`, `*.framework.js*`, `*.wasm*`, `*.data*`, and warns above 150 MB).
- **`.github/workflows/deploy-webgl.yml`** (runs on push to `main` touching `WebGLBuild/**` or `.github/workflows/deploy-webgl.yml`, or `workflow_dispatch`):
  - Ensures `WebGLBuild/index.html` exists, runs `touch WebGLBuild/.nojekyll`, uploads `WebGLBuild` with `actions/upload-pages-artifact@v3`, and deploys via `actions/deploy-pages@v4`.

</details>

## 4. Post-Build Verification & Smoke Test

1. **Automated Artifact Check:** Run **Build → Verify Existing Build Artifacts** (or inspect `Logs/build-verification-*.json`) and confirm `passed: true` with zero errors.
2. **WebGL Size & Structure:** Confirm `WebGLBuild/` contains `index.html`, `.nojekyll`, `TemplateData/`, and `Build/*.loader.js`, `*.framework.js*`, `*.wasm*`, `*.data*` (recommended total under 150 MB).
3. **Server Startup Log:** Verify the server binds cleanly to loopback WebSockets:
   - Look for `[NetworkConfigLoader] Server transport configured: bind=127.0.0.1:7777, ws=True, tls=False, path=/`.
4. **Loopback Telemetry Check (when `ENABLE_LOCAL_TELEMETRY=true`):** Open `http://127.0.0.1:7778/snapshot` or **Build → Open Live Server Monitor** and confirm `SERVER: ONLINE` with 10 room slots (`0–9`).
5. **End-to-End Client Smoke Test:** Open the WebGL URL with `?server=<tunnel-or-domain>&port=443` (and optionally `&room=ABCD` for a private room). Confirm scene transition from `MainMenu` to `GamePlay` and player spawn inside the assigned room.

## 5. Deployment Steps

### Option A: Windows Local Playtest (Cloudflare Quick Tunnel)
No domain, VM, or port forwarding required:
1. Build the Windows server via **Build → Build Windows Dedicated Server (Local Test)**.
2. Install `cloudflared` once: `winget install --id Cloudflare.cloudflared`.
3. Optionally create gitignored `ServerDeploy/.env` with `WEBGL_BASE_URL=https://YOUR_GITHUB_USER.github.io/YOUR_REPO`.
4. Launch **Build → Launch Local Server + Cloudflare Tunnel**, double-click `ServerDeploy/Start-Playtest-Tunnel.bat`, or run:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File ServerDeploy/start-windows-tunnel.ps1 -KillExisting
   ```
   Optional script parameters: `-WebGlBaseUrl`, `-ServerExe`, `-Port` (default `7777`), `-TelemetryPort` (default `7778`), `-ListenAddress` (default `127.0.0.1`), `-KillExisting`, `-ServerStartTimeoutSeconds` (`30`), `-TunnelTimeoutSeconds` (`45`).
5. Share the printed/copied `Quick Match URL` (`...?server=<random>.trycloudflare.com&port=443`) or `&room=ABCD` invite URL. Press `Ctrl+C` to cleanly stop both `cloudflared` and `GameServer.exe`.

### Option B: Linux Production VM (Caddy + systemd)

#### One-Time VM Bootstrap
Copy `ServerDeploy/` to the Ubuntu VM and run:
```bash
sudo ./ServerDeploy/vm-bootstrap.sh <YOUR_GAME_DOMAIN>
```
This script:
1. Opens TCP ports `80` and `443` in `iptables` and persists rules via `netfilter-persistent`.
2. Installs Caddy and renders `ServerDeploy/Caddyfile` to `/etc/caddy/Caddyfile` (reverse-proxying `wss://<YOUR_GAME_DOMAIN>` to `127.0.0.1:7777` with JSON access logs at `/var/log/caddy/gameserver.log`).
3. Creates `/home/ubuntu/game-server` and installs `ServerDeploy/unity-gameserver.service` (`SERVER_LISTEN_ADDRESS=127.0.0.1`, `SERVER_PORT=7777`, `USE_WEBSOCKETS=true`, `USE_ENCRYPTION=false`, `-batchmode -nographics -logFile /home/ubuntu/game-server/server.log`).
4. Enables `caddy` and `unity-gameserver`.

> For ARM64 VMs (e.g., Oracle Cloud Ampere A1), uncomment the `server.arm64` `ExecStart` line in `ServerDeploy/unity-gameserver.service` before bootstrapping.

#### Deploying Server Updates
From your dev machine (after building `Builds/LinuxServer/`):
```bash
./ServerDeploy/deploy-server.sh <VM_USER_HOST> <SSH_KEY>
```
(Or define `VM_USER_HOST`, `SSH_KEY`, and optionally `LOCAL_BUILD_DIR` inside gitignored `ServerDeploy/.env` and run `./ServerDeploy/deploy-server.sh`.)

The script stops `unity-gameserver`, syncs `Builds/LinuxServer/` to `~/game-server/` via `rsync --delete --exclude='server.log'`, runs `chmod +x` on the server binary, restarts `unity-gameserver`, and prints the first 20 lines of `~/game-server/server.log`.

#### Useful Remote Log & Service Commands
```bash
# Service status & restart
sudo systemctl status unity-gameserver
sudo systemctl restart unity-gameserver

# Tail Unity game server log
tail -f ~/game-server/server.log

# Tail Caddy reverse proxy log
sudo tail -f /var/log/caddy/gameserver.log
```
