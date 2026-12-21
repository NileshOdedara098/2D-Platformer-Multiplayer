# 2D-Platformer-Multiplayer

A Unity `6000.7.0f1` multiplayer 2D platformer supporting WebGL browser play and a headless multi-room Dedicated Server (up to 10 concurrent 2–4 player rooms per server process). Built for level designers, artists, gameplay engineers, and DevOps maintaining the WebGL and server deployments.

**Live WebGL Demo:** [https://nileshodedara098.github.io/2D-Platformer-Multiplayer/](https://nileshodedara098.github.io/2D-Platformer-Multiplayer/)

## Key Features

- **Multi-Room Dedicated Server:** `MultiRoomManager` hosts up to 10 isolated rooms (spatial grid offset `roomId * 1000` along X) using Unity Netcode for GameObjects (`CheckObjectVisibility` filtering) and WebSockets (`UnityTransport`).
- **4-Pass Seeded Procedural Levels:** `LevelGenerator` builds deterministic tilemaps, props, parallax horizons, collectible arcs, and enemies from a `LevelVisualStyleProfile` asset, verified by `LevelReachabilityVerifier`.
- **Runtime Endpoint Config:** `NetworkConfigLoader` resolves server endpoints dynamically via URL query params (`?server=...&port=...&room=...`), env vars/CLI flags, `StreamingAssets/server-config.json`, or `NetworkEndpointConfig` — zero hardcoded private IPs.
- **One-Button Build & Live Telemetry:** Custom Unity Editor windows for building/verifying WebGL & Dedicated Servers (`BuildReleaseWindow`), launching local Cloudflare Quick Tunnels, and inspecting live room/player state (`ServerMonitorWindow`).
- **Secret-Free GitHub Pages CI:** Pushing `WebGLBuild/` to `main` deploys directly via `.github/workflows/deploy-webgl.yml` with zero Unity CI licenses or account secrets.

## Requirements & Packages

- **Unity Editor:** `6000.7.0f1 (ea2b73bb28cf)` (exact string from `ProjectSettings/ProjectVersion.txt`)
- **Render Pipeline:** Universal Render Pipeline (`URP 17.7.0`), Linear color space (`Assets/Settings/Ultra_PipelineAsset.asset`)
- **Build Modules:** `WebGL Build Support` (for GitHub Pages), `Linux Dedicated Server Build Support` (production server), `Windows Dedicated Server Build Support` (optional local playtest)
- **OS / Tooling:** Windows 10/11 recommended for local Cloudflare Tunnel launcher (`ServerDeploy/Start-Playtest-Tunnel.bat`); Linux Ubuntu VM with `caddy`, `rsync`, and `systemd` for production hosting.

| Package | Version | Purpose | Required / Optional |
| :--- | :--- | :--- | :--- |
| `com.unity.netcode.gameobjects` | `3.3.0` | Authoritative multiplayer networking, `NetworkObject`, `NetworkVariable` | Required |
| `com.unity.services.multiplayer` | `2.4.1` | Multiplayer Services / Lobby & Relay integration | Required |
| `com.unity.services.core` | `1.19.1` | Unity Gaming Services initialization | Required |
| `com.unity.render-pipelines.universal` | `17.7.0` | URP rendering (`Ultra_PipelineAsset.asset`) | Required |
| `com.unity.inputsystem` | `6.7.0` | Player input actions (`2D-Platformer-Multiplayer.cs`) | Required |
| `com.unity.cinemachine` | `6.7.0` | Camera framing and confinement | Required |
| `com.unity.2d.sprite` | `1.0.0` | 2D sprite importing & slicing | Required |
| `com.unity.2d.tilemap` | `1.0.0` | Tilemap layers for procedural levels | Required |
| `com.unity.ugui` | `2.7.0` | Menu, HUD, and touch control UI | Required |
| `com.unity.shadergraph` | `17.7.0` | Shader authoring support | Optional |
| `com.unity.nuget.newtonsoft-json` | `3.2.2` | JSON serialization (transitive UGS dependency) | Required |
| `com.unity.multiplayer.playmode` | `3.0.0` | Local multi-instance Editor testing | Optional |
| `com.unity.pipeline` | `1.2.0` | Editor automation & test pipeline package | Optional |
| `com.unity.test-framework` | `1.9.0` | NUnit EditMode tests under `Assets/Tests/Editor/` | Optional |
| `com.unity.toolchain.win-x86_64-linux` | `1.1.1` | Cross-compile Linux server from Windows | Optional (Windows hosts) |
| `com.unity.sdk.linux-x86_64` | `1.1.1` | Linux x86_64 build target SDK | Optional (Linux server) |
| `com.unity.sdk.linux-arm64` | `1.1.1` | Linux ARM64 build target SDK | Optional (ARM64 VMs) |

> Full built-in modules and post-install checklist: see [docs/PACKAGES_AND_SETUP.md](docs/PACKAGES_AND_SETUP.md).

## Quick Start (5 Minutes)

### For Designers / Artists
1. Clone the repository and open the folder in **Unity Hub** using Unity `6000.7.0f1`.
2. Wait for Unity Package Manager to resolve packages on first launch.
3. Open `Assets/Scenes/MainMenu.unity` (or `Assets/Scenes/GamePlay.unity` to preview procedural level generation).
4. In `GamePlay.unity`, select the `LevelGenerator` object and click **Generate Level** or **Random Seed** in the Inspector (see [docs/EDITOR_TOOLS.md](docs/EDITOR_TOOLS.md)).
5. Press **Play** to test locally (in Editor, `NetworkConfigLoader` defaults to loopback `ws://127.0.0.1:7777` when `serverUrl` is blank).

### For Developers / DevOps
1. Clone the repo:
   ```bash
   git clone https://github.com/nileshodedara098/2D-Platformer-Multiplayer.git
   cd 2D-Platformer-Multiplayer
   ```
2. Open in **Unity Hub** with Unity `6000.7.0f1` and ensure `WebGL`, `Linux Dedicated Server`, and (optionally) `Windows Dedicated Server` modules are installed.
3. Run **Build → Verify Build Setup (Pre-Build Checks)** in the Unity menu bar to validate Build Profiles, scenes, `NetworkPrefabsList`, `server-config.json`, and prefabs.
4. Open **Build → Open Build Release Window** to export `WebGLBuild/`, `Builds/LinuxServer/GameServer.x86_64`, or `Builds/WindowsServer/GameServer.exe`.
5. For local multiplayer testing over `wss://`, install `cloudflared` (`winget install --id Cloudflare.cloudflared`) and run **Build → Launch Local Server + Cloudflare Tunnel** (Windows).

## Documentation Index

- [docs/PACKAGES_AND_SETUP.md](docs/PACKAGES_AND_SETUP.md) — Environment setup, Unity packages, external CLIs, project settings checklist, and common error fixes.
- [docs/EDITOR_TOOLS.md](docs/EDITOR_TOOLS.md) — Custom `EditorWindow` tools, Inspectors, `[MenuItem]` paths, authoring workflows, and config schemas.
- [docs/BUILD_AND_DEPLOY.md](docs/BUILD_AND_DEPLOY.md) — Build targets, interactive & CI/batchmode commands, smoke tests, Cloudflare Tunnel playtests, and Linux VM deployment.

## Repository Structure

```text
2D-Platformer-Multiplayer/
├── .github/workflows/          # Secret-free verification and GitHub Pages deploy
├── Assets/
│   ├── _Project/
│   │   ├── Controls/Joystick/  # On-screen touch joystick scripts
│   │   ├── Network/            # Endpoint config & shared NetworkPrefabsList
│   │   ├── Prefabs/            # Networked room & gameplay prefabs
│   │   └── Scripts/Networking/ # MultiRoomManager, NetworkConfigLoader, telemetry
│   ├── Data/                   # Movement config & LevelVisualStyleProfile assets
│   ├── Editor/                 # LevelGenerator & PatrolPath custom Inspectors
│   ├── InputActions/           # Generated Input System wrapper
│   ├── Prefabs/                # Player, Enemy, Alien, Token, UI prefabs
│   ├── Scenes/                 # MainMenu.unity & GamePlay.unity
│   ├── Scripts/
│   │   ├── Core/               # Simulation loop & heap queue helpers
│   │   ├── Editor/             # Build, release & live server monitor windows
│   │   ├── Gameplay/           # Simulation event classes
│   │   ├── Generation/         # Terrain map, style profile & reachability
│   │   ├── Mechanics/          # Player, Enemy, Health, PatrolPath, Zone logic
│   │   ├── Model/              # PlatformerModel data container
│   │   ├── Movement/           # Deterministic 2D movement & collision sweep
│   │   ├── Network/            # MatchMakerManager, owner animator & colors
│   │   ├── UI/                 # HUD, state machine, theme & onboarding UI
│   │   └── View/               # AnimatedTile & ParallaxLayer components
│   ├── Settings/
│   │   ├── Build Profiles/     # WebGL.asset & LinuxDedicatedServer.asset
│   │   └── PlayMode/           # Multiplayer Play Mode configuration
│   ├── StreamingAssets/        # server-config.json & example template
│   ├── Tests/Editor/           # NUnit EditMode verification tests
│   └── Tiles/                  # Tilemap assets referenced by style profiles
├── docs/                       # Setup, editor tools, build & deploy guides
├── Packages/manifest.json      # UPM dependencies & exact versions
├── ProjectSettings/            # Unity version, build scenes, tags & layers
├── ServerDeploy/               # Caddy, systemd, VM bootstrap & tunnel scripts
└── WebGLBuild/                 # Exported WebGL build served by GitHub Pages
```
