<#
.SYNOPSIS
    Starts the local Windows Unity Dedicated Server (ws://127.0.0.1:7777), exposes it over
    encrypted wss:// via Cloudflare Quick Tunnel, prints & copies the ready-to-share WebGL URL,
    and cleanly shuts down both processes on Ctrl+C.
#>
[CmdletBinding()]
param(
    [string]$WebGlBaseUrl = "",
    [string]$ServerExe = "",
    [int]$Port = 7777,
    [int]$TelemetryPort = 7778,
    [string]$ListenAddress = "127.0.0.1",
    [switch]$KillExisting,
    [int]$ServerStartTimeoutSeconds = 30,
    [int]$TunnelTimeoutSeconds = 45
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir

if ([string]::IsNullOrWhiteSpace($ServerExe)) {
    $ServerExe = Join-Path $repoRoot "Builds\WindowsServer\GameServer.exe"
}
$serverDir = Split-Path -Parent $ServerExe
$serverLogPath = Join-Path $serverDir "server.log"
$tunnelStatusPath = Join-Path $serverDir "tunnel-status.json"
$envFilePath = Join-Path $scriptDir ".env"

# Load optional WEBGL_BASE_URL from gitignored ServerDeploy/.env
if ([string]::IsNullOrWhiteSpace($WebGlBaseUrl) -and (Test-Path $envFilePath)) {
    Get-Content $envFilePath | ForEach-Object {
        $line = $_.Trim()
        if ($line -and -not $line.StartsWith("#") -and $line.StartsWith("WEBGL_BASE_URL=")) {
            $WebGlBaseUrl = $line.Substring("WEBGL_BASE_URL=".Length).Trim().Trim('"').Trim("'")
        }
    }
}

$usingPlaceholderUrl = $false
if ([string]::IsNullOrWhiteSpace($WebGlBaseUrl)) {
    $WebGlBaseUrl = "https://YOUR_GITHUB_USER.github.io/YOUR_REPO"
    $usingPlaceholderUrl = $true
}
$WebGlBaseUrl = $WebGlBaseUrl.TrimEnd("/")

Write-Host ""
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  2D Platformer Multiplayer - Local Playtest Tunnel (Mode B)" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Verify GameServer.exe exists
if (-not (Test-Path $ServerExe)) {
    Write-Host "[ERROR] Windows Dedicated Server build not found at:" -ForegroundColor Red
    Write-Host "        $ServerExe" -ForegroundColor Red
    Write-Host ""
    Write-Host "Build it in Unity first:" -ForegroundColor Yellow
    Write-Host "  Menu: Build -> Build Windows Dedicated Server (Local Test)" -ForegroundColor Yellow
    Write-Host "  (Requires 'Windows Dedicated Server Build Support' in Unity Hub.)" -ForegroundColor DarkGray
    exit 1
}

# 2. Verify cloudflared is installed (refresh PATH and check standard Windows install paths if needed)
$cloudflaredExe = $null
$cloudflaredCmd = Get-Command cloudflared -ErrorAction SilentlyContinue
if ($cloudflaredCmd) {
    $cloudflaredExe = $cloudflaredCmd.Source
} else {
    $machinePath = [Environment]::GetEnvironmentVariable("Path", "Machine")
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if ($machinePath -or $userPath) {
        $env:Path = "$machinePath;$userPath"
        $cloudflaredCmd = Get-Command cloudflared -ErrorAction SilentlyContinue
        if ($cloudflaredCmd) {
            $cloudflaredExe = $cloudflaredCmd.Source
        }
    }
}
if (-not $cloudflaredExe) {
    $fallbackPaths = @(
        "C:\Program Files (x86)\cloudflared\cloudflared.exe",
        "C:\Program Files\cloudflared\cloudflared.exe",
        (Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Links\cloudflared.exe"),
        (Join-Path $env:USERPROFILE "scoop\shims\cloudflared.exe")
    )
    foreach ($candidate in $fallbackPaths) {
        if ($candidate -and (Test-Path $candidate)) {
            $cloudflaredExe = $candidate
            break
        }
    }
}
if (-not $cloudflaredExe) {
    Write-Host "[ERROR] 'cloudflared' was not found in PATH." -ForegroundColor Red
    Write-Host ""
    Write-Host "Install it on Windows with:" -ForegroundColor Yellow
    Write-Host "  winget install --id Cloudflare.cloudflared" -ForegroundColor White
    Write-Host ""
    Write-Host "After installing, restart this terminal and run again." -ForegroundColor DarkGray
    exit 1
}

# 3. Check if TCP port is already in use
$existingConns = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
if ($existingConns.Count -gt 0) {
    $owningPids = $existingConns | Select-Object -ExpandProperty OwningProcess -Unique
    Write-Host "[WARN] TCP port $Port is already in use by PID(s): $($owningPids -join ', ')" -ForegroundColor Yellow
    foreach ($pidVal in $owningPids) {
        $proc = Get-Process -Id $pidVal -ErrorAction SilentlyContinue
        $procName = if ($proc) { $proc.ProcessName } else { "unknown" }
        Write-Host "       - PID $pidVal ($procName)" -ForegroundColor Yellow

        $shouldStop = $KillExisting.IsPresent
        if (-not $shouldStop -and $procName -like "*GameServer*") {
            $answer = Read-Host "Stop leftover '$procName' (PID $pidVal)? [Y/n]"
            if ([string]::IsNullOrWhiteSpace($answer) -or $answer -match "^[Yy]") {
                $shouldStop = $true
            }
        }

        if ($shouldStop) {
            Stop-Process -Id $pidVal -Force -ErrorAction SilentlyContinue
            Write-Host "       Stopped PID $pidVal ($procName)." -ForegroundColor Green
        } else {
            Write-Host "[ERROR] Port $Port is still occupied. Stop the process or pass -KillExisting." -ForegroundColor Red
            exit 1
        }
    }
    Start-Sleep -Seconds 1
}

# Ensure fresh server log and clear any stale tunnel status metadata
if (Test-Path $serverLogPath) {
    Remove-Item $serverLogPath -Force -ErrorAction SilentlyContinue
}
if (Test-Path $tunnelStatusPath) {
    Remove-Item $tunnelStatusPath -Force -ErrorAction SilentlyContinue
}

$serverProc = $null
$tunnelProc = $null
$tunnelLogPath = [System.IO.Path]::GetTempFileName()

try {
    # 4. Launch Windows Dedicated Server
    Write-Host "[1/3] Starting Unity Dedicated Server on ws://${ListenAddress}:${Port} ..." -ForegroundColor Green
    $env:SERVER_LISTEN_ADDRESS = $ListenAddress
    $env:SERVER_PORT = "$Port"
    $env:USE_WEBSOCKETS = "true"
    $env:USE_ENCRYPTION = "false"
    # Loopback-only telemetry for Unity Editor Live Server Monitor (never exposed through Cloudflare Tunnel).
    $env:ENABLE_LOCAL_TELEMETRY = "true"
    $env:TELEMETRY_PORT = "$TelemetryPort"

    $serverArgs = @(
        "-batchmode",
        "-nographics",
        "-logFile", "`"$serverLogPath`""
    )
    $serverProc = Start-Process -FilePath $ServerExe -ArgumentList $serverArgs -WorkingDirectory $serverDir -PassThru -NoNewWindow

    # Wait until port is listening
    $serverDeadline = (Get-Date).AddSeconds($ServerStartTimeoutSeconds)
    $isListening = $false
    while ((Get-Date) -lt $serverDeadline) {
        if ($serverProc.HasExited) {
            Write-Host "[ERROR] GameServer.exe exited early with code $($serverProc.ExitCode)." -ForegroundColor Red
            if (Test-Path $serverLogPath) {
                Write-Host "--- Last 30 lines of server.log ---" -ForegroundColor DarkGray
                Get-Content $serverLogPath -Tail 30
            }
            exit 1
        }
        $conn = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
        if ($conn) {
            $isListening = $true
            break
        }
        Start-Sleep -Milliseconds 500
    }

    if (-not $isListening) {
        Write-Host "[ERROR] Timed out waiting for GameServer.exe to listen on port $Port." -ForegroundColor Red
        if (Test-Path $serverLogPath) {
            Write-Host "--- Last 30 lines of server.log ---" -ForegroundColor DarkGray
            Get-Content $serverLogPath -Tail 30
        }
        exit 1
    }
    Write-Host "      Server is listening on ws://${ListenAddress}:${Port} (PID $($serverProc.Id))." -ForegroundColor Green

    # 5. Start Cloudflare Quick Tunnel
    Write-Host "[2/3] Starting Cloudflare Quick Tunnel (wss:// -> http://127.0.0.1:${Port}) ..." -ForegroundColor Green
    $tunnelErrPath = "$tunnelLogPath.err"
    $tunnelProc = Start-Process -FilePath $cloudflaredExe `
        -ArgumentList @("tunnel", "--no-autoupdate", "--url", "http://127.0.0.1:$Port") `
        -RedirectStandardOutput $tunnelLogPath `
        -RedirectStandardError $tunnelErrPath `
        -PassThru `
        -NoNewWindow

    $tunnelHost = $null
    $tunnelDeadline = (Get-Date).AddSeconds($TunnelTimeoutSeconds)
    $urlRegex = [regex]"https://([a-zA-Z0-9-]+\.trycloudflare\.com)"

    while ((Get-Date) -lt $tunnelDeadline) {
        if ($tunnelProc.HasExited) {
            Write-Host "[ERROR] cloudflared exited early with code $($tunnelProc.ExitCode)." -ForegroundColor Red
            if (Test-Path $tunnelErrPath) {
                Get-Content $tunnelErrPath -Tail 20
            }
            exit 1
        }

        foreach ($candidateLog in @($tunnelErrPath, $tunnelLogPath)) {
            if (Test-Path $candidateLog) {
                $content = Get-Content $candidateLog -Raw -ErrorAction SilentlyContinue
                if ($content) {
                    $m = $urlRegex.Match($content)
                    if ($m.Success) {
                        $tunnelHost = $m.Groups[1].Value
                        break
                    }
                }
            }
        }
        if ($tunnelHost) { break }
        Start-Sleep -Milliseconds 400
    }

    if (-not $tunnelHost) {
        Write-Host "[ERROR] Could not extract trycloudflare.com URL within ${TunnelTimeoutSeconds}s." -ForegroundColor Red
        if (Test-Path $tunnelErrPath) {
            Get-Content $tunnelErrPath -Tail 20
        }
        exit 1
    }

    # 6. Build URLs, write gitignored tunnel-status.json, and copy Quick Match URL to clipboard
    $quickMatchUrl = "${WebGlBaseUrl}/?server=${tunnelHost}&port=443"
    $privateInviteUrl = "${WebGlBaseUrl}/?server=${tunnelHost}&port=443&room=ABCD"
    $startedAtUtc = [DateTime]::UtcNow.ToString("o")

    $tunnelStatus = [ordered]@{
        tunnelHost        = $tunnelHost
        quickMatchUrl     = $quickMatchUrl
        privateExampleUrl = $privateInviteUrl
        serverPid         = $serverProc.Id
        tunnelPid         = $tunnelProc.Id
        serverPort        = $Port
        telemetryPort     = $TelemetryPort
        startedAtUtc      = $startedAtUtc
    }
    try {
        $tunnelStatus | ConvertTo-Json -Depth 3 | Set-Content -Path $tunnelStatusPath -Encoding UTF8
    } catch {
        Write-Host "[WARN] Could not write tunnel-status.json: $($_.Exception.Message)" -ForegroundColor Yellow
    }

    $clipboardCopied = $false
    try {
        Set-Clipboard -Value $quickMatchUrl
        $clipboardCopied = $true
    } catch {
        $clipboardCopied = $false
    }

    Write-Host ""
    Write-Host "[3/3] READY! Share this link with friends:" -ForegroundColor Cyan
    Write-Host "----------------------------------------------------------" -ForegroundColor DarkCyan
    Write-Host "  Tunnel Hostname : $tunnelHost" -ForegroundColor White
    Write-Host "  Quick Match URL : $quickMatchUrl" -ForegroundColor Green
    Write-Host "  Private Example : $privateInviteUrl" -ForegroundColor Yellow
    Write-Host "  Local Telemetry : http://127.0.0.1:${TelemetryPort}/snapshot (loopback only)" -ForegroundColor DarkCyan
    if ($clipboardCopied) {
        Write-Host "  Clipboard       : Quick Match URL copied!" -ForegroundColor DarkGreen
    }
    if ($usingPlaceholderUrl) {
        Write-Host ""
        Write-Host "  Tip: Set your real GitHub Pages URL in ServerDeploy\.env:" -ForegroundColor DarkYellow
        Write-Host "       WEBGL_BASE_URL=https://your-name.github.io/your-repo" -ForegroundColor DarkYellow
    }
    Write-Host "----------------------------------------------------------" -ForegroundColor DarkCyan
    Write-Host "  Press Ctrl+C to stop both GameServer.exe and cloudflared." -ForegroundColor DarkGray
    Write-Host ""

    # 7. Tail server log highlights while both processes run
    $lastLineCount = 0
    $highlightPattern = "MultiRoomManager|NetworkConfigLoader|RoomClientConnector|Error|Exception|Warning|Listening|Approved|Rejected|joined Room|left Room|Destroyed empty"
    while ($true) {
        if ($serverProc.HasExited) {
            Write-Host "[WARN] GameServer.exe exited (code $($serverProc.ExitCode))." -ForegroundColor Yellow
            break
        }
        if ($tunnelProc.HasExited) {
            Write-Host "[WARN] cloudflared exited (code $($tunnelProc.ExitCode))." -ForegroundColor Yellow
            break
        }

        if (Test-Path $serverLogPath) {
            $lines = @(Get-Content $serverLogPath -ErrorAction SilentlyContinue)
            if ($lines.Count -gt $lastLineCount) {
                for ($i = $lastLineCount; $i -lt $lines.Count; $i++) {
                    $line = $lines[$i]
                    if ($line -match $highlightPattern) {
                        Write-Host "[SERVER] $line" -ForegroundColor Gray
                    }
                }
                $lastLineCount = $lines.Count
            }
        }
        Start-Sleep -Milliseconds 750
    }
}
finally {
    Write-Host ""
    Write-Host "Shutting down playtest processes..." -ForegroundColor Cyan

    if ($tunnelProc -and -not $tunnelProc.HasExited) {
        Stop-Process -Id $tunnelProc.Id -Force -ErrorAction SilentlyContinue
        Write-Host "  Stopped cloudflared (PID $($tunnelProc.Id))." -ForegroundColor DarkGray
    }
    if ($serverProc -and -not $serverProc.HasExited) {
        Stop-Process -Id $serverProc.Id -Force -ErrorAction SilentlyContinue
        Write-Host "  Stopped GameServer.exe (PID $($serverProc.Id))." -ForegroundColor DarkGray
    }

    foreach ($tempFile in @($tunnelLogPath, "$tunnelLogPath.err", $tunnelStatusPath)) {
        if ($tempFile -and (Test-Path $tempFile)) {
            Remove-Item $tempFile -Force -ErrorAction SilentlyContinue
        }
    }
    Write-Host "Clean shutdown complete." -ForegroundColor Green
}
