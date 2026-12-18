"""Headless Blender -> Osmium Engine glTF 2.0 (.glb) exporter.

Invoked automatically by Osmium.Editor and `bin/osmium import-mesh <file.blend>`:
    blender --background scene.blend --python osmium_blender_export.py -- out.glb

Preserves meshes, PBR materials, UVs, tangents, armatures, skin weights
(JOINTS_0 / WEIGHTS_0), and Action/NLA animations for Osmium v0.0.9 GPU skinning.
Compatible with Blender 3.6, 4.x, and 5.x.
"""

import inspect
import os
import sys
import bpy


def _parse_out_path() -> str:
    if "--" in sys.argv:
        idx = sys.argv.index("--")
        if idx + 1 < len(sys.argv):
            return os.path.abspath(sys.argv[idx + 1])
    raise SystemExit("Usage: blender -b input.blend -P osmium_blender_export.py -- <output.glb>")


def export_for_osmium(out_path: str) -> None:
    os.makedirs(os.path.dirname(out_path), exist_ok=True)

    # Ensure Object mode before exporting
    if bpy.context.active_object and bpy.context.active_object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")

    # Select all mesh and armature objects cleanly
    bpy.ops.object.select_all(action="DESELECT")
    for obj in bpy.context.scene.objects:
        if obj.type in {"MESH", "ARMATURE"} and not obj.hide_viewport:
            obj.select_set(True)

    # Build kwargs dynamically so Blender 3.6 / 4.x / 5.x API differences never fail
    op_rna = bpy.ops.export_scene.gltf.get_rna_type()
    valid_props = {p.identifier for p in op_rna.properties}

    desired = {
        "filepath": out_path,
        "export_format": "GLB",
        "use_selection": True,
        "export_yup": True,
        "export_apply": True,
        "export_texcoords": True,
        "export_normals": True,
        "export_tangents": True,
        "export_materials": "EXPORT",
        "export_skins": True,
        "export_all_influences": False,
        "export_animations": True,
        "export_frame_range": False,
        "export_force_sampling": True,
        "export_nla_strips": True,
        "export_def_bones": True,
    }
    filtered = {k: v for k, v in desired.items() if k in valid_props}
    bpy.ops.export_scene.gltf(**filtered)
    print(f"[Osmium Blender Bridge] Exported -> {out_path}")


if __name__ == "__main__":
    export_for_osmium(_parse_out_path())
