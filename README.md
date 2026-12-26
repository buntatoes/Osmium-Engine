<p align="center">
  <img src="assets/osmium-logo.png" width="136" alt="Osmium Engine Logo" />
</p>

<h1 align="center">Osmium Engine</h1>

<p align="center">
  <strong>Cross-Platform 2D, 3D &amp; Open-World Game Engine Written in H</strong>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/License-Apache--2.0-blue.svg" /></a>
</p>

Osmium Engine is an open-source 2D and 3D game engine written completely in **H**. It includes Vulkan and Direct3D 11 rendering, a built-in pure-H 3D physics engine, a dedicated pure-H 3D particle engine, multi-codec audio and streaming (including HLAV, WAV, FLAC, QOA, and AIFF), UDP multiplayer, `.osave` save/load persistence, hot-reloadable pure-H gameplay scripting (`native/h_sdk/`), a cross-platform pure-H scene editor, and a command-line asset pipeline.

---

## Architecture

| Component | Directory | Responsibility |
| :--- | :--- | :--- |
| **Native Core (H)** | `native/h_engine/` | `@[nogc]` engine runtime (`libosmium_core`), optional Jolt Physics 3D bridge (`libosmium_jolt` / `osmium_jolt.dll`, selectable via `--physics builtin|jolt|auto` or `OSMIUM_PHYSICS`), standalone game player (`osmium_player`), headless preview and automation runner (`osmium_agent_runner`), and Windows setup stub (`osmium_installer_stub`). Implements the ECS, 2D and 3D Vulkan renderers, Windows Direct3D 11 2D backend, built-in 2D and 3D physics, vehicles, ragdolls, dedicated 3D particle engine, skeletal animation, Nav3D pathfinding, voxel and tilemap kernels, world streaming, decals, instancing, job system, multi-codec audio mixer and streaming (HLAV, WAV, FLAC, QOA, AIFF built-in, plus optional runtime OGG Vorbis and MP3), UDP multiplayer and entity replication, `.osave` binary save/load, and hot-reloadable native H script loading. |
| **Gameplay SDK (H)** | `native/h_sdk/` | Pure-H scripting SDK (`osmium_sdk.hln`) with `@[nogc]` bindings for input, 2D/3D transforms, physics, audio, UI, particles, vehicles, ragdolls, and scene management. |
| **Shaders** | `native/shaders/` | GLSL Vulkan shaders for 2D sprites, 3D PBR lighting, cascaded shadows, 3D instanced particles, terrain, water, projected decals, skybox, debug overlays, bloom, Verglas temporal/spatial upscaling, and tonemapping, plus HLSL 2D sprite shaders for Direct3D 11. |
| **CLI Toolchain (H)** | `tools/osmium_cli/` | Single-binary `osmium` CLI for project builds, ABI layout verification (`verify-abi`), release artifact scanning (`verify-release`), `.osmium.json` scene baking to `.oscene`, `.oatlas` packing and slicing, `.glb` to `.omesh` import, pure-H script compilation (`build-script`), starter asset generation (`gen-starter-assets`), headless GPU previews, and standalone packaging. |
| **Scene Editor (H)** | `tools/osmium_editor/` | Cross-platform desktop 2D and 3D scene editor written in H on `hlwin`, `hlgraphics`, and `hlgui`, with headless offscreen rendering and PNG export. |
| **Samples & Assets** | `samples/`, `starter_assets/`, `tools/` | 2D (`sandbox_2d`) and 3D (`open_world_sandbox`) sample projects with pure-H gameplay scripts and CC0 starter asset catalog. |

---

## Install

### Linux, FreeBSD, macOS (`curl`)

Install `osmium`, `osmium_player`, `osmium_agent_runner`, `osmium_editor`, shaders, and sample projects into `~/.local`:

```sh
curl -fsSL https://raw.githubusercontent.com/buntatoes/Osmium-Engine/main/scripts/install.sh | sh
```

The installer downloads the **H** compiler (`hlc`) from `https://h-lang.dev/install.sh` if it is not already on `PATH`. To install from a local checkout or into a custom prefix:

```sh
./scripts/install.sh --local --prefix "$HOME/.local"
```

Pass `--offline` to skip network downloads when `hlc` and cached dependencies are already present.

### Windows (`PowerShell`)

Install into `%LOCALAPPDATA%\Programs\OsmiumEngine` and add `bin` to your user `PATH` (run from a Visual Studio Developer PowerShell if using MSVC):

```powershell
irm https://raw.githubusercontent.com/buntatoes/Osmium-Engine/main/scripts/install.ps1 | iex
```

From a local checkout or custom prefix:

```powershell
.\scripts\install.ps1 -Local -Prefix "$env:LOCALAPPDATA\Programs\OsmiumEngine"
```

Pass `-Offline` to skip network downloads or `-NoPath` to leave your user `PATH` unchanged.

### Homebrew (Linux and macOS)

```sh
brew tap hlangdev/hlang
brew install hlangdev/hlang/osmium-engine
```

Prebuilt release archives and checksums are published on [GitHub Releases](https://github.com/buntatoes/Osmium-Engine/releases). See [CHANGELOG.md](CHANGELOG.md) for release history.

---

## Build from Source

### Prerequisites

- **H** compiler (`hlc`) and a native C linker (`cc`, `clang`, `gcc`, or MSVC on Windows)
- Optional: `glslc` or `glslangValidator` (`glslang-tools`) to compile Vulkan `.spv` shaders (headless tests run without it)

### Build & Test

```sh
# Bootstrap the Osmium CLI
mkdir -p build/bin
hlc build -O2 -I tools/osmium_cli tools/osmium_cli/main.hln -o build/bin/osmium

# Inspect local toolchain availability
./build/bin/osmium doctor

# Verify Engine <-> Pure-H SDK ABI layout parity
./build/bin/osmium verify-abi

# Build native runtime, shaders, scene editor, sample H scripts, and bake scenes
./build/bin/osmium build

# Run ABI, CLI, engine, editor, and native integration tests
./build/bin/osmium test
```

Launch the cross-platform H scene editor or package a standalone sample build:

```sh
./build/bin/osmium editor
./build/bin/osmium package samples/open_world_sandbox --backend vulkan
```

---

## Licensing & Security

- **Engine Source & Binaries**: Licensed under the **Apache License, Version 2.0 (`Apache-2.0`)**. See [LICENSE](LICENSE).
- **Starter Media Assets**: Assets under `starter_assets/` and `samples/sandbox_2d/assets/cc0/` are dedicated to the public domain under **CC0 1.0 Universal**. See [starter_assets/ASSETS_LICENSE.txt](starter_assets/ASSETS_LICENSE.txt).
- **Third-Party Notices**: See [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).
- **Security**: Report vulnerabilities privately via GitHub Private Vulnerability Reporting. See [SECURITY.md](SECURITY.md).
