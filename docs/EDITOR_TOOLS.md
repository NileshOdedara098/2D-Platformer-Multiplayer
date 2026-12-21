# Custom Editor Tools & Authoring Workflows

This guide documents every custom `EditorWindow`, `[MenuItem]`, and `[CustomEditor]` inspector in the repository, grouped by audience.

## Quick Tool Index

| Tool / Inspector | Menu Path / Trigger | Script | Audience |
| :--- | :--- | :--- | :--- |
| **Build & Release Window** | `Build/Open Build Release Window` | `Assets/Scripts/Editor/BuildReleaseWindow.cs` | Developers / DevOps |
| **Build WebGL (GitHub Pages)** | `Build/Build WebGL (GitHub Pages)` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | Developers / DevOps |
| **Build Linux Dedicated Server** | `Build/Build Linux Dedicated Server` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | DevOps |
| **Build Windows Dedicated Server** | `Build/Build Windows Dedicated Server (Local Test)` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | Developers |
| **Build All (WebGL + Linux Server)** | `Build/Build All (WebGL + Linux Server)` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | DevOps |
| **Launch Server + Tunnel** | `Build/Launch Local Server + Cloudflare Tunnel` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | Developers / QA |
| **Live Server Monitor** | `Build/Open Live Server Monitor` | `Assets/Scripts/Editor/ServerMonitorWindow.cs` | Developers / QA |
| **Pre-Build Checks** | `Build/Verify Build Setup (Pre-Build Checks)` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | Developers / DevOps |
| **Verify Existing Artifacts** | `Build/Verify Existing Build Artifacts` | `Assets/Scripts/Editor/BuildAutomationTool.cs` | DevOps |
| **SampleScene Style Profile Creator** | `Tools/Platformer/Create SampleScene Visual Style Profile` | `Assets/Editor/LevelGeneratorEditor.cs` | Designers / Artists |
| **LevelGenerator Inspector** | Select `LevelGenerator` in scene | `Assets/Editor/LevelGeneratorEditor.cs` | Designers / Artists |
| **PatrolPath Scene Gizmo** | Select `PatrolPath` in scene | `Assets/Editor/PatrolPathEditor.cs` | Designers |
| **AnimatedTile Inspector** | Select an `AnimatedTile` asset | `Assets/Scripts/View/AnimatedTile.cs` | Artists |
| **Reporter Creator** | `Reporter/Create` | `Assets/Unity-Logs-Viewer/Reporter/Editor/ReporterEditor.cs` | Developers / QA |

---

## Designer & Artist Tools

### 1. Procedural Level Generator & Style Profile (`LevelGeneratorEditor`)

- **Menu Path:** `Tools/Platformer/Create SampleScene Visual Style Profile`
- **Inspector Target:** `LevelGenerator` (`Assets/Editor/LevelGeneratorEditor.cs`)
- **Purpose:** Previews deterministic 4-pass procedural levels (terrain, props, parallax bands, tokens, enemies) in Edit Mode and builds/populates `Assets/Data/SampleSceneVisualStyle.asset` from tiles in `Assets/Tiles/`.

#### Step-by-Step Workflow
1. Import sprites into `Assets/Environment/Sprites/` and create corresponding `TileBase` assets under `Assets/Tiles/`.
2. Run **Tools → Platformer → Create SampleScene Visual Style Profile** (or click **Create & Assign SampleScene Style Profile** inside the `LevelGenerator` Inspector) to create/update `Assets/Data/SampleSceneVisualStyle.asset`.
3. Select the `LevelGenerator` GameObject in `Assets/Scenes/GamePlay.unity` and verify `styleProfile` and `farBackgroundTilemap` (sorting behind `Background`) are assigned.
4. Click **Generate Level** to preview using `editorPreviewSeed`, or **Random Seed** to pick a new seed and regenerate immediately.
5. Expand **Generation Telemetry & Debug** and click **Verify Reachability** to run `LevelReachabilityVerifier` against the current layout.
6. Click **Print Level Info** to log cell counts, flat spans, gaps, floating platforms, props, parallax elements, tokens, and enemy counts to the Console.

#### Key Controls & Data Schema

| Control / Field | Purpose |
| :--- | :--- |
| **Generate Level** | Calls `RegenerateWithSeed(editorPreviewSeed)` with Undo support. |
| **Random Seed** | Picks a positive seed from `Environment.TickCount` and regenerates. |
| **Clear Level** | Calls `ClearAllTilemaps()` and resets `levelGenerated = false`. |
| **Create & Assign SampleScene Style Profile** | Loads/creates `Assets/Data/SampleSceneVisualStyle.asset`, populates rules from `Assets/Tiles/`, and assigns it to `generator.styleProfile`. |
| **Verify Reachability** | Runs `generator.VerifyCurrentLevel()` and displays pass/fail status in a HelpBox. |
| **Print Level Info** | Prints seed and element counts for the generated level. |

`LevelVisualStyleProfile` (`Assets/Scripts/Generation/LevelVisualStyleProfile.cs`) stores:
- Layer sorting/parallax/tint rules (`LevelRenderLayer`: `FarBackground`, `Background`, `PlayableLevel`, `Decoratives`, `Foreground`)
- `terrainSkin` (`groundTopTiles`, `groundFillTiles`, floating edge tiles)
- `propRules` (`PropSurfaceContext`: `FlatGround`, `LedgeEdge`, `WallSurface`, `Ceiling`, `MidgroundFloating`, `ForegroundFrame`, `GoalLandmark`)
- `parallaxBands` (`ParallaxBandMode`: `TiledHorizon`, `ScatteredSky`, `AccentCluster`)
- `foregroundFrame`, `tokenArcs`, `enemies`, `reachabilityVerification`, `readability`

#### Validation & Reset
- **Validate:** Click **Verify Reachability**; any unreachable gap/platform is reported as an error box.
- **Reset:** Click **Clear Level** to wipe generated tilemaps, or revert `Assets/Data/SampleSceneVisualStyle.asset` via Git. Note that running **Create SampleScene Visual Style Profile** overwrites rules inside `Assets/Data/SampleSceneVisualStyle.asset` with the hardcoded defaults in `PopulateFromSampleSceneAudit`.

### 2. Patrol Path Scene Editor (`PatrolPathGizmo`)

- **Trigger:** Select any GameObject with a `PatrolPath` component (`Assets/Editor/PatrolPathEditor.cs`).
- **Purpose:** Visually drags enemy patrol start and end points directly in the Scene view with a dotted yellow line and distance label.
- **Workflow:** Select the object → drag the two position handles (automatically snapped to local `y = 0`) → the distance between points updates live at the transform origin.
- **Validation & Reset:** Both endpoints remain visible as yellow gizmo discs even when unselected. Reset by setting `startPosition` and `endPosition` directly in the Inspector.

### 3. Animated Tile Inspector (`AnimatedTileEditor`)

- **Trigger:** Select an `AnimatedTile` asset (`Assets/Scripts/View/AnimatedTile.cs`).
- **Controls:**
  - `Number of Animated Sprites` — resizes the frame array.
  - `Sprite 1..N` — ordered animation frames.
  - `Minimum Speed` / `Maximum Speed` — clamped to `>= 0` with `max >= min`.
  - `Start Time` — initial phase offset.
  - `Collider Type` — Tilemap collider mode (`None`, `Sprite`, `Grid`).

---

## Developer & DevOps Tools

### 4. Build & Release Window (`BuildReleaseWindow`)

- **Menu Path:** `Build/Open Build Release Window` (`Assets/Scripts/Editor/BuildReleaseWindow.cs`)
- **Purpose:** One-button build, verification, and local tunnel launcher for WebGL and Dedicated Server targets. Persists paths and toggles in `EditorPrefs`.

#### Controls

| Control | Action / Default |
| :--- | :--- |
| `WebGL Folder` | Default: `WebGLBuild` |
| `Linux Server Binary` | Default: `Builds/LinuxServer/GameServer.x86_64` |
| `Windows Server Exe` | Default: `Builds/WindowsServer/GameServer.exe` |
| `Development Build` | Toggles `BuildOptions.Development` (default `false`). |
| `Clean Output` | Deletes target output directory before building (default `true`). |
| `Reveal Folder` | Opens output folder in Explorer/Finder after success (default `true`). |
| **Build WebGL -> WebGLBuild/ (GitHub Pages)** | Runs pre-build checks, builds `WebGL.asset`, creates `.nojekyll`, verifies artifacts, writes `Logs/build-verification-webgl.json`. |
| **Build Linux Dedicated Server** | Runs pre-build checks, builds `LinuxDedicatedServer.asset`, verifies runtime payload, writes `Logs/build-verification-linuxserver.json`. |
| **Build Windows Dedicated Server (Local Test)** | Runs pre-build checks, builds `StandaloneWindows64` (`Server` subtarget), verifies payload, writes `Logs/build-verification-windowsserver.json`. |
| **Launch Local Server + Cloudflare Tunnel** | Windows only: launches `ServerDeploy/Start-Playtest-Tunnel.bat`. |
| **Open Live Server Monitor** | Opens `ServerMonitorWindow`. |
| **Build All (WebGL + Linux Server)** | Runs WebGL and Linux Server builds sequentially. |
| **Run Pre-Build Checks** / **Verify Existing Artifacts** | Runs checks without rebuilding. |

### 5. Live Server Monitor (`ServerMonitorWindow`)

- **Menu Path:** `Build/Open Live Server Monitor` (`Assets/Scripts/Editor/ServerMonitorWindow.cs`)
- **Purpose:** Real-time UI Toolkit dashboard monitoring the local `GameServer.exe` and Cloudflare Quick Tunnel via loopback-only HTTP telemetry (`http://127.0.0.1:7778/snapshot`), with automatic tail fallback to `Builds/WindowsServer/server.log`.

#### Step-by-Step Workflow
1. Start the local server via **Start Server + Tunnel** (or `ServerDeploy/Start-Playtest-Tunnel.bat`), which sets `ENABLE_LOCAL_TELEMETRY=true` and `TELEMETRY_PORT=7778`.
2. Toggle **Auto-Refresh** and pick polling interval (`0.5s`, `1s`, `2s`).
3. Use **Copy Quick Match**, **Copy Invite (`&room=ABCD`)**, or **Open in Browser** once the tunnel pill reads `TUNNEL: LIVE`.
4. Click any of the 10 room cards (`ROOM 0`–`ROOM 9`) to inspect connected client IDs, pending approvals, room code, spawned object count, and origin X.
5. Filter the live event feed by `All`, `Rooms`, `Auth`, `Transport`, `Errors`, or search text.
6. Click **Stop** to terminate `cloudflared` and `GameServer.exe` and delete `Builds/WindowsServer/tunnel-status.json`.

#### External Files Read
- `Builds/WindowsServer/tunnel-status.json` (gitignored; written by `start-windows-tunnel.ps1`):
  ```json
  {
    "tunnelHost": "example-name.trycloudflare.com",
    "quickMatchUrl": "https://YOUR_GITHUB_USER.github.io/YOUR_REPO/?server=example-name.trycloudflare.com&port=443",
    "privateExampleUrl": "https://YOUR_GITHUB_USER.github.io/YOUR_REPO/?server=example-name.trycloudflare.com&port=443&room=ABCD",
    "serverPid": 12345,
    "tunnelPid": 67890,
    "serverPort": 7777,
    "telemetryPort": 7778,
    "startedAtUtc": "2026-01-01T00:00:00.0000000Z"
  }
  ```
- `Builds/WindowsServer/server.log` (read-only tail fallback when telemetry HTTP is unreachable).

### 6. In-Game Log Viewer Creator (`ReporterEditor`)

- **Menu Path:** `Reporter/Create` (`Assets/Unity-Logs-Viewer/Reporter/Editor/ReporterEditor.cs`)
- **Purpose:** Creates a `Reporter` GameObject in the active scene with `Reporter` and `ReporterMessageReceiver` components, sets execution order to `-12000`, and wires UI icons from `Assets/Unity-Logs-Viewer/Reporter/Images/`.
- **Side Effect:** `ReporterModificationProcessor.BuildInfo` writes local machine name and timestamp to `Assets/StreamingAssets/build_info` (gitignored) after every script compile.

---

## Runtime Network Config Schema (`server-config.json`)

Used by `NetworkConfigLoader` (`Assets/_Project/Scripts/Networking/NetworkConfigLoader.cs`) and verified by `BuildAutomationTool` and CI.

Priority order (highest → lowest):
1. WebGL URL query parameters: `?server=<host>&port=<port>&ws=<bool>&tls=<bool>&path=<wsPath>&room=<CODE>`
2. Environment variables / CLI flags (non-WebGL): `SERVER_HOST` / `--server`, `SERVER_PORT` / `--port`, `SERVER_LISTEN_ADDRESS` / `--listen`, `USE_WEBSOCKETS` / `--ws`, `WS_PATH` / `--ws-path`, `USE_ENCRYPTION` / `--tls`, `TLS_CERT_PATH` / `--tls-cert`, `TLS_KEY_PATH` / `--tls-key`
3. `Assets/StreamingAssets/server-config.json`
4. `Assets/_Project/Network/DefaultNetworkEndpointConfig.asset`
5. Unity Editor loopback fallback (`ws://127.0.0.1:7777`)

Minimal valid example (from `Assets/StreamingAssets/server-config.example.json`):
```json
{
  "serverUrl": "play.your-domain.example",
  "port": 443,
  "serverListenAddress": "0.0.0.0",
  "serverListenPort": 7777,
  "webSocketPath": "/",
  "useWebSockets": true,
  "useEncryption": true
}
```
> Keep `"serverUrl": ""` in the committed `Assets/StreamingAssets/server-config.json`. Never commit `127.0.0.1`, `192.168.*`, or TLS private keys (`BEGIN PRIVATE KEY`).
