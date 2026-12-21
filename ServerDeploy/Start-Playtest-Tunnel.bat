@echo off
title 2D Platformer - Local Server + Cloudflare Tunnel (Mode B)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-windows-tunnel.ps1" %*
echo.
pause
