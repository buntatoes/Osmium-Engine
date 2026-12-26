# Third-Party Licenses

Osmium Engine builds against or distributes the external packages and media assets listed below under their respective licenses. Those components remain governed by their own license terms, alongside the root Osmium Engine license (`LICENSE`, `Apache-2.0`).

## Current External Components

| Component | License | Scope |
| :--- | :--- | :--- |
| **`hllibs` (`hlwin`, `hlgraphics`, `hlgui`)** | Apache-2.0 | H windowing, 2D graphics, and immediate-mode GUI packages used by `tools/osmium_editor/` |
| **Jolt Physics (`jrouwe/JoltPhysics`)** | MIT | Vendored upstream C++17 3D rigid-body, constraint, ragdoll, and character physics engine (`v5.7.0`, `third_party/jolt_physics/`) compiled into the optional `libosmium_jolt` runtime bridge |
| **AMD FidelityFX FSR 1.0 (EASU / RCAS)** | MIT | Spatial upscaling and contrast-adaptive sharpening fallback formulas used in `native/shaders/tonemap3d.frag` |
| **AgX Filmic Tonemapper (`minimal_agx_shader`, Benjamin Wrensch)** | MIT | AgX analytical contrast polynomial and inset/outset matrices used in `native/shaders/tonemap3d.frag` (based on Troy Sobotka's AgX color transform) |
| **Godot Engine 4 (`godotengine/godot`)** | MIT | Design and architecture adaptations for the Jolt Physics 3D bridge (`modules/jolt_physics/` layer encoding, group filtering, and 6DOF/SwingTwist joint bridge idioms in `native/jolt_bridge/osmium_jolt_bridge.cpp` and `native/h_engine/jolt_physics_3d.hln`), plus pure-H/GLSL adaptations for animation state machine/blend spaces (`native/h_engine/anim_tree.hln`), `CharacterBody3D`-style motion policy (`native/h_engine/character_motion_ext.hln`), and toon/rim/grow-outline shading (`native/shaders/toon3d.frag`, `native/shaders/outline3d.vert`, `native/shaders/outline3d.frag`) |
| **Starter Assets (`starter_assets/`, `samples/sandbox_2d/assets/cc0/`)** | CC0 1.0 Universal (Public Domain) | Included sample textures, sprites, models, UI, and audio |

## Optional Runtime System Libraries & External Toolchains (Not Bundled)

Osmium Engine does not bundle, statically link, or redistribute the libraries and tools below. Native engine modules dynamically probe and load host system libraries at runtime when present and fall back cleanly when absent.

| Component | Upstream License | Usage in Osmium Engine |
| :--- | :--- | :--- |
| **System Vulkan Loader & ICD** (`libvulkan.so.1`, `libvulkan.so`, `vulkan-1.dll`) | Apache-2.0 / MIT / Vendor ICD | Dynamically loaded at runtime by `native/h_engine/vk_context.hln`. Vulkan ABI types and constants are defined directly in H with no vendored Khronos C headers. |
| **Optional Audio Decoders** (`libvorbisfile`, `libmpg123`) | BSD-3-Clause (`libvorbisfile`), LGPL-2.1 (`libmpg123`) | Optionally loaded at runtime via `dlopen` / `LoadLibraryA` by `native/h_engine/audio_codecs.hln` to decode OGG Vorbis (`libvorbisfile.so.3` / `vorbisfile.dll`) and MP3 (`libmpg123.so.0` / `mpg123.dll`) if installed on the host. WAV, FLAC, QOA, and AIFF decoding are built directly into Osmium Engine in pure H. |
| **Host OS Display, Graphics, Audio & Input Libraries** | OS / System | Dynamically loaded from the host OS when available: `libX11.so.6`, `libpulse-simple.so.0`, and `libasound.so.2` on Unix; `d3d11.dll`, `dxgi.dll`, `d3dcompiler_47.dll`, `ole32.dll`, `winmm.dll`, `cabinet.dll`, `xinput1_4.dll`, and `xinput9_1_0.dll` on Windows. |
| **External Shader Compiler** (`glslc` / `glslangValidator`) | Apache-2.0 (external process) | Invoked as a standalone external tool when compiling GLSL shaders to SPIR-V. |

---

## `hllibs` (`hlwin`, `hlgraphics`, `hlgui`)

Source: `https://github.com/hlangdev/hllibs`  
Copyright 2026 buntatoes  
Licensed under the **Apache License, Version 2.0** (full text below).

---

## AMD FidelityFX FSR 1.0 (MIT License)

Used in `native/shaders/tonemap3d.frag`.

```text
Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

---

## AgX Filmic Tonemapper (`minimal_agx_shader`, MIT License)

Analytical AgX contrast polynomial and inset/outset matrices used in `native/shaders/tonemap3d.frag`, adapted from Benjamin Wrensch's `minimal_agx_shader` (`https://iolite-engine.com/blog_posts/minimal_agx_implementation`), based on Troy Sobotka's AgX color transform.

```text
MIT License

Copyright (c) 2024 Missing Deadlines (Benjamin Wrensch)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

---

## Jolt Physics (MIT License)

Vendored upstream C++17 3D physics library in `third_party/jolt_physics/` (built into the optional `libosmium_jolt` dynamic bridge via `native/jolt_bridge/` and dynamically loaded by `native/h_engine/jolt_physics_3d.hln`).

- Upstream repository: `https://github.com/jrouwe/JoltPhysics`
- Vendored release: `v5.7.0` (`cf16769bb0ede9c45d57d06068ff0689e9702f5c`)
- Source file copyright notices: `SPDX-FileCopyrightText: 2021-2026 Jorrit Rouwe`
- Verbatim license (`third_party/jolt_physics/LICENSE`):

```text
Copyright 2021 Jorrit Rouwe

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

---

## Godot Engine 4 (MIT License)

Design, bridge architecture, and mathematical adaptations derived from Godot Engine 4:
- `native/jolt_bridge/osmium_jolt_bridge.cpp`, `native/jolt_bridge/osmium_jolt_bridge.h`, and `native/h_engine/jolt_physics_3d.hln` (adapted from Godot's `modules/jolt_physics/`: 5-broadphase-layer + 32-bit `(collision_layer, collision_mask)` `ObjectLayer` bit-packing from `spaces/jolt_layers.{h,cpp}`, group and body-pair collision exception filtering from `objects/jolt_group_filter.{h,cpp}`, and 6DOF/SwingTwist/Hinge joint bridge setup from `joints/jolt_generic_6dof_joint_3d.cpp`)
- `native/h_engine/anim_tree.hln` (state machine transition semantics, 1D/2D blend space barycentric interpolation, and one-shot fade/retrigger behavior)
- `native/h_engine/character_motion_ext.hln` (`CharacterBody3D`-style floor constant-speed projection, wall minimum slide angle suppression, platform-on-leave modes, and floor/wall/ceiling flag classification)
- `native/shaders/toon3d.frag`, `native/shaders/outline3d.vert`, `native/shaders/outline3d.frag` (toon diffuse/specular band shaping, Fresnel rim tint, and vertex grow/extrusion outline convention)

Source: `https://github.com/godotengine/godot`

```text
Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md).
Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

---

## Starter Assets (`starter_assets/`)

Media assets bundled in `starter_assets/` and `samples/sandbox_2d/assets/cc0/` (Osmium Engine Original Starter Assets, Kenney.nl asset packs from `https://kenney.nl`, and Poly Haven PBR textures from `https://polyhaven.com`) are dedicated to the public domain under **CC0 1.0 Universal (CC0 1.0) Public Domain Dedication** (`https://creativecommons.org/publicdomain/zero/1.0/`).

This CC0 dedication applies only to those media assets. The Osmium Engine software, runtime, SDK, and tools are licensed under the root `LICENSE` (Apache License 2.0).

---

## Apache License 2.0 (Root Engine & `hllibs`)

```text
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS
```
