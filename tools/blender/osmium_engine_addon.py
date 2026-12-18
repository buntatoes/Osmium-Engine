# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 buntatoes
"""Osmium Engine Official Blender Add-on (Blender 3.6 / 4.x / 5.x).

Install in Blender:
    Edit -> Preferences -> Add-ons -> Install from Disk... -> osmium_engine_addon.py
Or click "Install Blender Add-on" inside Osmium.Editor.

Adds a sidebar panel in 3D Viewport (N -> Osmium) for one-click glTF 2.0 (.glb)
export configured for Osmium Engine PBR, GPU skeletal skinning, and animations.
"""

bl_info = {
    "name": "Osmium Engine Bridge",
    "author": "buntatoes",
    "version": (0, 0, 9),
    "blender": (3, 6, 0),
    "location": "View3D > Sidebar (N) > Osmium",
    "description": "One-click .glb export (meshes, PBR materials, skins, animations) for Osmium Engine",
    "category": "Import-Export",
}

import os
import bpy
from bpy.props import BoolProperty, StringProperty
from bpy.types import Operator, Panel, PropertyGroup


class OsmiumBridgeProps(PropertyGroup):
    export_dir: StringProperty(
        name="Project Meshes Dir",
        description="Target folder for exported .glb models (e.g. your Osmium project's assets/meshes/)",
        subtype="DIR_PATH",
        default="//",
    )
    asset_name: StringProperty(
        name="Asset Name",
        description="Output filename without extension (defaults to active object or .blend name)",
        default="",
    )
    selected_only: BoolProperty(
        name="Selected Only",
        description="Export only selected meshes and armatures",
        default=True,
    )
    apply_modifiers: BoolProperty(
        name="Apply Modifiers",
        description="Apply mesh modifiers before exporting",
        default=True,
    )
    include_animations: BoolProperty(
        name="Skins & Animations",
        description="Export armatures, skin weights (JOINTS_0/WEIGHTS_0), and animation clips",
        default=True,
    )


class OSMIUM_OT_export_glb(Operator):
    bl_idname = "osmium.export_glb"
    bl_label = "Export to Osmium (.glb)"
    bl_description = "Export scene or selection as an Osmium-ready glTF 2.0 binary (.glb)"

    def execute(self, context):
        props = context.scene.osmium_bridge
        out_dir = bpy.path.abspath(props.export_dir)
        if not out_dir or out_dir == "//":
            if bpy.data.filepath:
                out_dir = os.path.dirname(bpy.data.filepath)
            else:
                self.report({"ERROR"}, "Set a Project Meshes Dir or save the .blend file first.")
                return {"CANCELLED"}
        os.makedirs(out_dir, exist_ok=True)

        stem = props.asset_name.strip()
        if not stem:
            if context.active_object:
                stem = context.active_object.name
            elif bpy.data.filepath:
                stem = os.path.splitext(os.path.basename(bpy.data.filepath))[0]
            else:
                stem = "osmium_asset"
        safe_stem = "".join(c if c.isalnum() or c in "_-" else "_" for c in stem)
        out_path = os.path.join(out_dir, f"{safe_stem}.glb")

        op_rna = bpy.ops.export_scene.gltf.get_rna_type()
        valid_props = {p.identifier for p in op_rna.properties}
        desired = {
            "filepath": out_path,
            "export_format": "GLB",
            "use_selection": props.selected_only,
            "export_yup": True,
            "export_apply": props.apply_modifiers,
            "export_texcoords": True,
            "export_normals": True,
            "export_tangents": True,
            "export_materials": "EXPORT",
            "export_skins": props.include_animations,
            "export_animations": props.include_animations,
            "export_force_sampling": True,
            "export_nla_strips": True,
            "export_def_bones": True,
        }
        filtered = {k: v for k, v in desired.items() if k in valid_props}
        bpy.ops.export_scene.gltf(**filtered)
        self.report({"INFO"}, f"Exported Osmium GLB: {out_path}")
        return {"FINISHED"}


class OSMIUM_PT_bridge_panel(Panel):
    bl_label = "Osmium Engine"
    bl_idname = "OSMIUM_PT_bridge_panel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Osmium"

    def draw(self, context):
        layout = self.layout
        props = context.scene.osmium_bridge
        layout.label(text="Osmium Engine v0.0.9 Bridge", icon="MESH_CUBE")
        layout.prop(props, "export_dir")
        layout.prop(props, "asset_name")
        layout.prop(props, "selected_only")
        layout.prop(props, "apply_modifiers")
        layout.prop(props, "include_animations")
        layout.separator()
        layout.operator("osmium.export_glb", icon="EXPORT")


CLASSES = (OsmiumBridgeProps, OSMIUM_OT_export_glb, OSMIUM_PT_bridge_panel)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.osmium_bridge = bpy.props.PointerProperty(type=OsmiumBridgeProps)


def unregister():
    del bpy.types.Scene.osmium_bridge
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)


if __name__ == "__main__":
    register()
