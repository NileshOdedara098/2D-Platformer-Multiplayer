# 2D-Platformer-Multiplayer

This repository is for 2d platformer mutiplayer implementation.

## Play Live Demo

Play the latest WebGL build on GitHub Pages:

**[https://nileshodedara098.github.io/2D-Platformer-Multiplayer/](https://nileshodedara098.github.io/2D-Platformer-Multiplayer/)**

### Updating the WebGL Build

Pushing an updated export inside `WebGLBuild/` to `main` automatically deploys it to GitHub Pages via `.github/workflows/deploy-webgl.yml` (no Unity CI build required).

#### Option A: One-Button Build in Unity Editor
1. Open **Build → Open Build Release Window** (or click **Build → Build WebGL (GitHub Pages)** / **Build → Build Linux Dedicated Server** directly).
2. Click **Build WebGL -> WebGLBuild/ (GitHub Pages)**. This automatically runs pre-build verification checks, builds using `Assets/Settings/Build Profiles/WebGL.asset`, creates `WebGLBuild/.nojekyll`, runs post-build artifact verification, and writes a JSON report to `Logs/build-verification-webgl.json`.
3. Commit and push `WebGLBuild/` to `main`:
   ```bash
   git add WebGLBuild
   git commit -m "Update WebGL build"
   git push origin main
   ```
4. The **Deploy Unity WebGL to GitHub Pages** workflow runs automatically (and can also be triggered manually via `workflow_dispatch`).

#### Option B: Local Build + Secret-Free GitHub Actions Verification
This public portfolio repository intentionally requires **no Unity license or account secrets** in GitHub Actions:
- Build locally with one click in **Build → Open Build Release Window** (WebGL and/or Linux Dedicated Server). Each build automatically runs pre-build checks, builds from `Assets/Settings/Build Profiles/`, verifies the output artifacts, and writes a JSON report to `Logs/build-verification-*.json`.
- `.github/workflows/build-and-verify.yml` runs on every push/PR with **zero secrets**, validating `ProjectSettings.asset`, Build Profiles, scene lists, `server-config.json` security, MonoBehaviour file-naming rules, workflow YAML syntax, and exported `WebGLBuild/` artifacts.
- `.github/workflows/deploy-webgl.yml` publishes `WebGLBuild/` directly to GitHub Pages whenever you push a fresh export to `main` (using only GitHub's built-in OIDC token, zero Unity build minutes).
