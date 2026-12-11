extends SceneTree

const NON_SHADOW_SHADERS := [
	"LightBeam.gdshader", "Water.gdshader", "OceanSurface.gdshader", "PbrAdditive.gdshader"
]

# Exercise the normal C# startup and inspect the scene after level creation.
func _initialize() -> void:
	call_deferred("check_level")

func check_level() -> void:
	if change_scene_to_file("res://scenes/Main.tscn") != OK:
		quit(1)
		return
	await scene_changed
	await process_frame
	var level := current_scene.find_child("Level_*", false, false)
	if level == null:
		push_error("The campaign level did not load.")
		quit(1)
		return
	var groups := level.find_children("RemasteredSceneryOverlay", "", true, false)
	var sky_viewport := level.get_node_or_null("SkyZoneRenderer/SkyZoneViewport")
	var expect_scenery := "--expect-scenery" in OS.get_cmdline_user_args()
	var visual_count := 0
	var invalid_count := 0
	var surfaces := 0
	var effect_instances := 0
	var sky_instances := 0
	for scenery in groups:
		var sky := scenery.get_parent() == sky_viewport
		if not sky and scenery.get_parent() != level:
			invalid_count += 1
		for node in scenery.find_children("*", "", true, false):
			if not node is MeshInstance3D or node.mesh == null or node.get_script() != null:
				invalid_count += 1
				continue
			visual_count += 1
			if sky:
				sky_instances += 1
				if node.cast_shadow != GeometryInstance3D.SHADOW_CASTING_SETTING_OFF:
					invalid_count += 1
			var bounds: AABB = node.global_transform * node.get_aabb()
			if not bounds.is_finite() or not bounds.has_surface() or not node.is_visible_in_tree() or node.layers == 0:
				invalid_count += 1
			if node.mesh.get_surface_count() == 0:
				invalid_count += 1
			var effect_surfaces := 0
			for i in node.mesh.get_surface_count():
				surfaces += 1
				var material: Material = node.get_active_material(i)
				if material == null:
					invalid_count += 1
				elif material is ShaderMaterial:
					if material.shader == null:
						invalid_count += 1
					elif material.shader.resource_path.get_file() in NON_SHADOW_SHADERS:
						effect_surfaces += 1
			if effect_surfaces > 0 and effect_surfaces == node.mesh.get_surface_count():
				effect_instances += 1
				if node.cast_shadow != GeometryInstance3D.SHADOW_CASTING_SETTING_OFF:
					invalid_count += 1
		if scenery.get_class() != "Node3D" or scenery.get_script() != null:
			invalid_count += 1
	var colliders := level.find_children("*", "CollisionObject3D", true, false).size()
	var shapes := level.find_children("*", "CollisionShape3D", true, false).size()
	var base_meshes := level.find_children("*", "MeshInstance3D", true, false).size() - visual_count
	print("Scenery smoke | visuals=%d surfaces=%d invalid=%d level_colliders=%d level_shapes=%d effect_instances=%d sky=%d base_meshes=%d"
		% [visual_count, surfaces, invalid_count, colliders, shapes, effect_instances, sky_instances, base_meshes])
	var matches := (expect_scenery and visual_count > 0) or (not expect_scenery and groups.is_empty())
	quit(0 if matches and invalid_count == 0 else 1)
