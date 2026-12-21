
## Windows Quick Playtest (Cloudflare Tunnel — Mode B)
Test the 10-room Unity Dedicated Server locally on Windows 10/11 and expose it over encrypted `wss://` using a free Cloudflare Quick Tunnel — no domain, VM, or port forwarding required.

1. **Install `cloudflared` (one time):**
   ```powershell
   winget install --id Cloudflare.cloudflared
   ```
2. **Optional:** Create a gitignored `ServerDeploy/.env` so the launcher builds your exact GitHub Pages link automatically:
   ```env
   WEBGL_BASE_URL=https://YOUR_GITHUB_USER.github.io/YOUR_REPO
   ```
3. **Export the Windows Dedicated Server in Unity:**
   `Build -> Build Windows Dedicated Server (Local Test)` (outputs `Builds/WindowsServer/GameServer.exe`).
4. **Launch server + tunnel:**
   Double-click `ServerDeploy/Start-Playtest-Tunnel.bat` (or run `powershell -NoProfile -ExecutionPolicy Bypass -File ServerDeploy/start-windows-tunnel.ps1`).
   - Automatically stops any stale `GameServer.exe` on port `7777` (with confirmation or `-KillExisting`).
   - Starts `GameServer.exe` in headless mode on `ws://127.0.0.1:7777`.
   - Extracts the live `https://<random>.trycloudflare.com` tunnel hostname, prints both the Quick Match URL and an example `&room=ABCD` invite URL, and copies the Quick Match URL to your clipboard.
   - Press `Ctrl+C` (or close the window) to cleanly terminate both `cloudflared` and `GameServer.exe`.
