# Packages & Environment Setup

This guide covers everything required to open, configure, and run `2D-Platformer-Multiplayer` locally for both **Designers/Artists** and **Developers/DevOps**.

## 1. Prerequisites

| Tool | Required Version / Install | Used For | Audience |
| :--- | :--- | :--- | :--- |
| Unity Hub + Unity Editor | `6000.7.0f1 (ea2b73bb28cf)` | Opening project, editing scenes, building | Everyone |
| WebGL Build Support module | Match `6000.7.0f1` via Unity Hub | Exporting `WebGLBuild/` for GitHub Pages | Developers / DevOps |
| Linux Dedicated Server Build Support | Match `6000.7.0f1` via Unity Hub | Exporting `Builds/LinuxServer/GameServer.x86_64` | DevOps |
| Windows Dedicated Server Build Support | Match `6000.7.0f1` via Unity Hub | Local playtests (`Builds/WindowsServer/GameServer.exe`) | Developers |
| Git | Latest | Cloning & pushing `WebGLBuild/` | Everyone |
| `cloudflared` | `winget install --id Cloudflare.cloudflared` | Free `wss://` tunnel for local playtests (Windows) | Developers / QA |
| `rsync` + `ssh` | System package (Linux/macOS/WSL/Git Bash) | Deploying `Builds/LinuxServer/` via `deploy-server.sh` | DevOps |
| `caddy` + `iptables-persistent` | Installed by `ServerDeploy/vm-bootstrap.sh` | TLS termination (`wss://` → `ws://127.0.0.1:7777`) on VM | DevOps |
| Python 3 + PyYAML | System package | Running local checks matching `.github/workflows/build-and-verify.yml` | DevOps (optional) |

## 2. Unity Package Dependencies

All packages resolve automatically from the official Unity registry via `Packages/manifest.json`. There are **no custom scoped registries** and **no Git URL package dependencies** in `manifest.json`.

### Core & Gameplay Packages

| Package | Version | Purpose |
| :--- | :--- | :--- |
| `com.unity.2d.sprite` | `1.0.0` | Sprite editor & 2D texture slicing |
| `com.unity.2d.tilemap` | `1.0.0` | Tilemap authoring & runtime procedural levels |
| `com.unity.cinemachine` | `6.7.0` | Virtual camera tracking & confinement |
| `com.unity.inputsystem` | `6.7.0` | Action-based input (`Assets/InputActions/2D-Platformer-Multiplayer.cs`) |
| `com.unity.netcode.gameobjects` | `3.3.0` | NGO server/client replication & visibility filtering |
| `com.unity.services.core` | `1.19.1` | Unity Gaming Services core runtime |
| `com.unity.services.multiplayer` | `2.4.1` | Multiplayer Services SDK |
| `com.unity.render-pipelines.core` | `17.7.0` | SRP core |
| `com.unity.render-pipelines.universal` | `17.7.0` | URP renderer & materials |
| `com.unity.render-pipelines.universal-config` | `17.7.0` | URP configuration package |
| `com.unity.shadergraph` | `17.7.0` | Shader Graph |
| `com.unity.ugui` | `2.7.0` | Canvas UI & TextMeshPro integration |
| `com.unity.burst` | `2.0.0` | Burst compiler |
| `com.unity.collections` | `6.7.0` | Native collections |
| `com.unity.mathematics` | `1.4.0` | Math types |

### Tooling, Testing & Cross-Compile Packages

| Package | Version | Purpose |
| :--- | :--- | :--- |
| `com.unity.ide.rider` | `3.0.38` | JetBrains Rider integration |
| `com.unity.ide.visualstudio` | `2.0.29` | Visual Studio integration |
| `com.unity.multiplayer.playmode` | `3.0.0` | Virtual players inside Unity Editor |
| `com.unity.nuget.mono-cecil` | `1.11.6` | IL weaving / NGO codegen dependency |
| `com.unity.nuget.newtonsoft-json` | `3.2.2` | JSON serialization (transitive UGS dependency) |
| `com.unity.pipeline` | `1.2.0` | Editor automation pipeline |
| `com.unity.searcher` | `4.9.5` | Search UI dependency |
| `com.unity.settings-manager` | `2.1.2` | Package settings storage |
| `com.unity.test-framework` | `1.9.0` | NUnit EditMode tests (`Assets/Tests/Editor/`) |
| `com.unity.test-framework.performance` | `6.7.0` | Performance testing helpers |
| `com.unity.ext.nunit` | `2.1.1` | NUnit runner dependency |
| `com.unity.sdk.linux-arm64` | `1.1.1` | Linux ARM64 cross-compile SDK |
| `com.unity.sdk.linux-x86_64` | `1.1.1` | Linux x86_64 cross-compile SDK |
| `com.unity.toolchain.win-x86_64-linux` | `1.1.1` | Windows → Linux cross-compiler toolchain |

<details>
<summary>Third-Party Source Asset Included in Repo</summary>

- `Assets/Unity-Logs-Viewer/Reporter/` is bundled directly in `Assets/` (not a UPM package). It adds the `Reporter/Create` menu item and automatically writes `Assets/StreamingAssets/build_info` (gitignored) after compilation finishes.

</details>

## 3. Step-by-Step Installation

1. **Install Unity `6000.7.0f1`** via Unity Hub and add the required build modules for your role:
   - Designers/Artists: Editor only.
   - WebGL releases: **WebGL Build Support**.
   - Server builds: **Linux Dedicated Server Build Support** (and **Windows Dedicated Server Build Support** for local playtests).
2. **Clone the repository:**
   ```bash
   git clone https://github.com/nileshodedara098/2D-Platformer-Multiplayer.git
   ```
3. **Open the project in Unity Hub** → wait for package resolution and initial import (first launch takes a few minutes).
4. **Developers (Optional local playtest):** Install `cloudflared` on Windows:
   ```powershell
   winget install --id Cloudflare.cloudflared
   ```
   Create a gitignored `ServerDeploy/.env` if you want the tunnel launcher to print your exact GitHub Pages URL:
   ```env
   WEBGL_BASE_URL=https://YOUR_GITHUB_USER.github.io/YOUR_REPO
   ```
   For production VM deployments via `ServerDeploy/deploy-server.sh`, you can also set:
   ```env
   VM_USER_HOST=ubuntu@YOUR_VM_IP
   SSH_KEY=~/.ssh/your_key
   LOCAL_BUILD_DIR=Builds/LinuxServer
   ```

## 4. Post-Install Configuration Checklist

These settings are already committed in `ProjectSettings/`. Verify them if Unity prompts to upgrade or after merging branches:

- [ ] **Unity Version:** `6000.7.0f1 (ea2b73bb28cf)`
- [ ] **Color Space:** Linear (`m_ActiveColorSpace: 1`)
- [ ] **Render Pipeline Asset:** `Assets/Settings/Ultra_PipelineAsset.asset` assigned in **Project Settings → Graphics → Default Render Pipeline**
- [ ] **Active Input Handling:** **Both** (`activeInputHandler: 2`) in **Project Settings → Player** (`Assets/InputActions/2D-Platformer-Multiplayer.cs` used for gameplay)
- [ ] **API Compatibility Level:** `.NET Standard 2.1` (`apiCompatibilityLevel: 6`)
- [ ] **Scripting Define Symbols:**
  - `Standalone`: `UNITY_TEMPLATE_PLATFORMER`
  - `WebGL`: `UNITY_TEMPLATE_PLATFORMER`
- [ ] **Managed Stripping Level:** `Server: Medium (2)`, `WebGL: Medium (2)` (`stripEngineCode: 1`)
- [ ] **WebGL Publishing Settings** (required by GitHub Pages & CI checks):
  - Compression Format: **Brotli** (`webGLCompressionFormat: 0`; CI also accepts Gzip `1`)
  - Decompression Fallback: **Enabled** (`webGLDecompressionFallback: 1`)
  - Threads Support: **Disabled** (`webGLThreadsSupport: 0` — GitHub Pages cannot serve COOP/COEP headers)
- [ ] **Dedicated Server Optimizations:** **Enabled** (`dedicatedServerOptimizations: 1`)
- [ ] **Scenes in Build** (`ProjectSettings/EditorBuildSettings.asset` and both Build Profiles):
  - Index `0`: `Assets/Scenes/MainMenu.unity`
  - Index `1`: `Assets/Scenes/GamePlay.unity`
- [ ] **Tags & Layers** (`ProjectSettings/TagManager.asset`):
  - Tags: `TutorialRequirement`, `VictoryZone`
  - Layer `6`: `Players`
  - Sorting Layer: `Default`
- [ ] **Shared Runtime Assets:**
  - `Assets/DefaultNetworkPrefabs.asset` and `Assets/_Project/Network/NetworkPrefabsList.asset` must each contain at least 4 prefabs, and every entry must have both `NetworkObject` and `RoomEntity`.
  - `Assets/StreamingAssets/server-config.json` must leave `serverUrl` blank in public repos (never commit `127.0.0.1`, `192.168.*`, or private TLS keys).

## 5. Common Setup Errors

| Symptom / Error | Cause | Fix |
| :--- | :--- | :--- |
| `Windows Dedicated Server build support is not installed` | Missing Unity Hub module | Open Unity Hub → **Installs** → gear icon on `6000.7.0f1` → **Add modules** → **Windows Dedicated Server Build Support**. |
| `Missing BuildProfile asset at 'Assets/Settings/Build Profiles/...'` | Deleted or untracked profile asset | Restore `WebGL.asset` or `LinuxDedicatedServer.asset` from Git. |
| `Server config ... must not hardcode 127.0.0.1` | Local IP saved into `Assets/StreamingAssets/server-config.json` | Keep `serverUrl` empty (`""`) in `server-config.json`; pass `?server=<host>&port=443` via URL or use env vars at runtime. |
| `PlayerSettings.WebGL.decompressionFallback MUST be enabled` | WebGL setting changed | Enable **Decompression Fallback** under **Project Settings → Player → WebGL → Publishing Settings**. |
| `PlayerSettings.WebGL.threadsSupport must be disabled` | Threads enabled in WebGL Player Settings | Uncheck **Enable Exceptions / Threads Support** so GitHub Pages works without COOP/COEP headers. |
| `NetworkPrefabsList ... is missing RoomEntity` | New networked prefab added without `RoomEntity` | Add the `RoomEntity` component alongside `NetworkObject` on the prefab so multi-room visibility filtering works. |
| `'cloudflared' was not found in PATH` | Cloudflare CLI not installed or terminal not restarted | Run `winget install --id Cloudflare.cloudflared`, then restart Unity / terminal. |
| `GameServer.exe` fails to start: port `7777` in use | Previous server process still running | Stop it via **Live Server Monitor → Stop**, or pass `-KillExisting` to `ServerDeploy/start-windows-tunnel.ps1`. |
