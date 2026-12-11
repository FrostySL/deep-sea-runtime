extends SceneTree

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
	var scenery := level.get_node_or_null("RemasteredSceneryOverlay")
	var expect_scenery := "--expect-scenery" in OS.get_cmdline_user_args()
	var visual_count := 0
	var invalid_count := 0
	if scenery != null:
		for node in scenery.find_children("*", "", true, false):
			if node is MeshInstance3D and node.mesh != null and node.get_script() == null:
				visual_count += 1
			else:
				invalid_count += 1
		if scenery.get_class() != "Node3D" or scenery.get_script() != null:
			invalid_count += 1
	var colliders := level.find_children("*", "CollisionObject3D", true, false).size()
	print("Scenery smoke | visuals=%d invalid=%d level_colliders=%d" % [visual_count, invalid_count, colliders])
	var matches := (expect_scenery and visual_count > 0) or (not expect_scenery and scenery == null)
	quit(0 if matches and invalid_count == 0 else 1)
