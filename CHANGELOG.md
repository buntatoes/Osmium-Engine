# Changelog

All notable changes to Osmium Engine are recorded in this file.

## [0.1.16] - 2026-12-26

### Added
- Optional **Jolt Physics 3D** backend (`libosmium_jolt` / `osmium_jolt.dll`) built from vendored Jolt Physics `v5.7.0` (MIT, `third_party/jolt_physics/`), with pure-H `physics_3d` kept as the default fallback.
- Selectable runtime physics backend via `OsmiumViewportDesc.reserved[1]` (`0`=default/env, `1`=builtin, `2`=jolt, `3`=auto), `OSMIUM_PHYSICS`, `--physics builtin|jolt|auto` in `osmium_player` and `osmium_agent_runner`, optional `"physics_backend"` scene manifest field, `osmium_engine_physics_backend_name`, and SDK helpers `physics_backend_*`.
- Windows PowerShell installer (`scripts/install.ps1`) and updated `README.md` install instructions for `curl`, PowerShell, and Homebrew (`hlangdev/hlang/osmium-engine`).
- New regression test suites: `tests/jolt_physics_3d_test.hln`, `tests/verglas_standalone_test.hln`, `tests/editor_tools_test.hln`, and dual-backend parity coverage (`test_jolt_selectable_backend_parity`) in `tests/physics_3d_test.hln`.

### Changed
- Bumped CLI, Windows installer, and release workflow version defaults from `0.0.14` to `0.1.16`.
- Refactored `osmium_h_mesh_load_glb` in `native/h_engine/mesh_3d.hln` into focused helper functions while keeping existing GLB loading behavior.
- Expanded `osmium verify-abi` to check all 115 shared `Osmium*`/`Eng*` structs, 291 vtable fields (2320 bytes), `abi_version`, camera/audio/gamepad enums.
- Updated `.github/workflows/release.yml` to check out `hllibs v0.5.3` and inspect `libosmium_jolt.so` in FreeBSD builds.
- Added `$ORIGIN` / `@loader_path` `RUNPATH` entries on `libosmium_core.so` and `osmium_editor` and improved `osmium test` coverage to include previously omitted suites.

### Fixed
- Fixed Jolt bridge supporting-volume sign, atomic layer collision slots, joint/body destruction guards, refcounted group filters, `Static->Dynamic/Kinematic` guard, heightfield/hull/mesh bounds checks, hinge axis orthonormalization, locking `GetBodyInterface()` usage, sensor skip in response estimation, and `extern "C"` exception boundaries.
- Fixed Vulkan renderer terrain TLAS registration, terrain index alignment when `heights == nil`, BLAS invalidation on mesh updates, HW BLAS cleanup on ID reuse, `vkpt_sync_blas_gpu` wait race, discrete GPU selection, and mid-pass `vkctx_device_wait_idle` stalls in `vk_renderer_2d.hln`.
- Fixed `hal_audio` backend reporting (`pulseaudio`/`alsa`/`wasapi`/`winmm`/`headless`), atomic decoder caching and bounds checks in `audio_codecs.hln`, OOM rollback in `army_sim.hln`, BVH/`safe_dt`/sleep guards in `physics_3d.hln`, and math/overflow issues in standalone Verglas modules (`verglas_pacing.hln`, `verglas_cut_detect.hln`, `verglas_denoise.hln`, `verglas_masks.hln`, `verglas_optflow.hln`).
- Fixed `engine.hln` motion-vector ID tag and removed fake gradient fallback in `eng_api_capture_viewport_png`, fixed `osmium_sdk.hln` `cam3d_*`/`pad_*` enums and struct layout sync, and fixed gamepad button indices in `samples/sandbox_2d/scripts/game_script.hln`.
- Fixed `viewport_canvas.hln` rotated box culling/shading and PNG encoding, `editor_app.hln` theme index mapping and command-stack dirty tracking, `builder.hln` scene merge and Jolt cache invalidation, and `release_gate.hln` `file:///` path bypass and symlink loop handling.

### Known Limits
- Jolt `raycast` skips sensor bodies.
- `OsmiumLayers` 16-bit layer slots alias beyond 8,192 unique `(layer, mask)` pairs to slot `1u`.
- `jolt_physics_3d.hln` uses `LoadLibraryA` on Windows.
- `third_party/jolt_physics/` has no `.git` metadata, so the upstream commit SHA in `THIRD_PARTY_LICENSES.md` is not locally verified.
