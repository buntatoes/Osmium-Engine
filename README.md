<p align="center">
  <img src="assets/osmium-logo.png" width="136" alt="Osmium Engine Logo" />
</p>

<h1 align="center">Osmium Engine</h1>

<p align="center">
  <strong>Cross-Platform 2D, 3D &amp; Open-World Game Engine Written in H</strong>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/License-Apache_2.0-blue.svg" /></a>
</p>

Osmium Engine is an open-source 2D and 3D game engine with a native core written in **H**, paired with Vulkan and Direct3D 11 rendering, a cross-platform scene editor, a command-line asset pipeline, and an optional C# (`.NET 10`) gameplay layer.

---

## Architecture

| Component | Directory | Responsibility |
| :--- | :--- | :--- |
| **Native Core (H)** | `native/h_engine/` | `@[nogc]` engine runtime (`libosmium_core`), standalone game player (`osmium_player`), headless preview/automation runner (`osmium_agent_runner`), and Windows setup stub (`osmium_installer_stub`). Implements ECS, 2D/3D Vulkan renderers, Windows Direct3D 11 2D backend, 2D/3D physics, vehicles, ragdolls, skeletal animation, Nav3D pathfinding, voxel/tilemap kernels, world streaming, decals, instancing, job system, audio mixer, and native/managed script loading. |
| **Shaders** | `native/shaders/` | GLSL Vulkan shaders for 2D sprites, 3D PBR lighting, cascaded shadows, terrain, water, projected decals, skybox, debug overlays, bloom, and tonemapping, plus HLSL 2D sprite shaders for Direct3D 11. |
| **CLI Toolchain (H)** | `tools/osmium_cli/` | Single-binary `osmium` CLI for project builds, ABI layout verification (`verify-abi`), release artifact scanning (`verify-release`), `.osmium.json` scene baking to `.oscene`, `.oatlas` packing/slicing, `.glb`/`.blend` to `.omesh` import, pure-H script compilation (`build-script`), headless GPU previews, and standalone packaging. |
| **Scene Editor (H)** | `tools/osmium_editor/` | Cross-platform desktop 2D/3D scene editor built in H on `hlwin`, `hlgraphics`, and `hlgui`, with headless offscreen rendering and PNG export. |
| **Managed SDK (C#)** | `managed/` | Optional `.NET 10` gameplay SDK (`Osmium.Sdk`), CoreCLR host (`Osmium.RuntimeHost`), multi-sensory AI and crowd/traffic simulation (`Osmium.Ai`), DSP voice/foley/acoustic zones (`Osmium.Audio`), and Windows WPF desktop editor (`Osmium.Editor`). |
| **Samples & Assets** | `samples/`, `starter_assets/`, `tools/` | 2D (`sandbox_2d`) and 3D (`open_world_sandbox`) sample projects, CC0 starter asset catalog and generator (`Osmium.AssetGen`), and a Blender glTF 2.0 export add-on (`tools/blender/`). |

---

## Install

### Quick Install (Linux, FreeBSD, macOS)

Install `osmium`, `osmium_player`, `osmium_agent_runner`, `osmium_editor`, shaders, and sample projects into `~/.local`:

```sh
curl -fsSL https://raw.githubusercontent.com/buntatoes/Osmium-Engine/main/scripts/install.sh | sh
```

The installer downloads the **H** compiler (`hlc`) from `https://h-lang.dev/install.sh` if it is not already on `PATH`. To install from a local checkout or into a custom prefix:

```sh
./scripts/install.sh --local --prefix "$HOME/.local"
```

Pass `--offline` to skip network downloads when `hlc` and cached dependencies are already present.

---

## Build from Source

### Prerequisites

- **H** compiler (`hlc`) and a native C linker (`cc`, `clang`, `gcc`, or MSVC on Windows)
- Optional: `glslc` or `glslangValidator` (`glslang-tools`) to compile Vulkan `.spv` shaders (headless tests run without it)
- Optional: `.NET 10 SDK` to build the managed C# assemblies and `Osmium.Tests`
- Optional: Blender 3.6+ for direct `.blend` imports (`.glb` imports work directly without Blender)

### Build & Test

```sh
# Bootstrap the Osmium CLI
mkdir -p build/bin
hlc build -O2 -I tools/osmium_cli tools/osmium_cli/main.hln -o build/bin/osmium

# Inspect local toolchain availability
./build/bin/osmium doctor

# Verify H <-> C# ABI layout parity
./build/bin/osmium verify-abi

# Build native runtime, shaders, scene editor, managed SDK (if dotnet is installed), and bake samples
./build/bin/osmium build

# Run ABI, CLI, engine, editor, native integration, and managed tests
./build/bin/osmium test
```

To build or test without the `.NET 10 SDK`:

```sh
./build/bin/osmium build --skip-dotnet
./build/bin/osmium test --skip-dotnet
```

Launch the cross-platform H scene editor or package a standalone sample build:

```sh
./build/bin/osmium editor --pure-h
./build/bin/osmium package samples/open_world_sandbox --backend vulkan
```

---

## Licensing & Security

- **Engine Source & Binaries**: Licensed under the **Apache License 2.0** — see [LICENSE](LICENSE).
- **Starter Media Assets**: Assets under `starter_assets/` and `samples/sandbox_2d/assets/cc0/` are dedicated to the public domain under **CC0 1.0 Universal** — see [starter_assets/ASSETS_LICENSE.txt](starter_assets/ASSETS_LICENSE.txt).
- **Third-Party Notices**: See [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).
- **Security**: Report vulnerabilities privately via GitHub Private Vulnerability Reporting — see [SECURITY.md](SECURITY.md).
