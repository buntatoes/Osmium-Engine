# Security Policy

## Reporting a Vulnerability

If you discover a security vulnerability, memory safety issue, or parser crash in **Osmium Engine**, please report it privately rather than opening a public issue:

- Use **GitHub Private Vulnerability Reporting** (`Security` -> `Report a vulnerability`) on the repository.
- Include reproduction steps, target platform/backend (`Vulkan` or `Direct3D 11`), OS version, and minimal sample input if applicable.

## Scope

In-scope components include the native H engine runtime (`native/h_engine/`, `libosmium_core`, `osmium_player`, `osmium_agent_runner`, `osmium_installer_stub`), the pure-H CLI and scene editor (`tools/osmium_cli/`, `tools/osmium_editor/`), binary asset and scene loaders (`.oscene`, `.omesh`, `.glb`, `.oworld`, `.oatlas`, `.ovox`), and the C# managed SDK, AI, Audio, RuntimeHost, and WPF editor (`managed/`).

External dependencies (`hllibs`, Khronos Vulkan loaders/drivers, and the .NET runtime) follow their upstream security advisories.
