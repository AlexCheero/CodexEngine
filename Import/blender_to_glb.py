"""Turns a file Blender reads into a .glb, for BlenderConverter.cs: blender -b --factory-startup -P blender_to_glb.py -- in out.glb"""
import os
import sys

import bpy

source, target = sys.argv[sys.argv.index('--') + 1:][:2]
kind = os.path.splitext(source)[1].lower()

if kind == '.blend':
    # (its scripts stay off: a source file is data)
    bpy.ops.wm.open_mainfile(filepath=source, load_ui=False, use_scripts=False)
else:
    bpy.ops.wm.read_factory_settings(use_empty=True)
    if kind == '.fbx':
        # The add-on's importer: it takes in clips as actions by their names, and its results are the ones people know.
        if hasattr(bpy.types, 'IMPORT_SCENE_OT_fbx'):
            bpy.ops.import_scene.fbx(filepath=source, use_anim=True, ignore_leaf_bones=True, automatic_bone_orientation=False)
        else:
            bpy.ops.wm.fbx_import(filepath=source)
    elif kind == '.dae':
        bpy.ops.wm.collada_import(filepath=source)
    else:
        raise SystemExit('no importer for ' + kind)

options = dict(filepath=target, export_format='GLB', export_yup=True, export_apply=not bpy.data.shape_keys, export_animations=True,
               export_skins=True, export_materials='EXPORT', export_image_format='AUTO')
known = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
# Every action a clip of its own, where this Blender can say so.
if 'export_animation_mode' in known:
    options['export_animation_mode'] = 'ACTIONS'
bpy.ops.export_scene.gltf(**{name: value for name, value in options.items() if name in known})
