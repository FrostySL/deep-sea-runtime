extends SceneTree


func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1:
		printerr("Expected the destination path for the Godot notices.")
		quit(1)
		return

	var file := FileAccess.open(args[0], FileAccess.WRITE)
	if file == null:
		printerr("Cannot open Godot notices file: ", error_string(FileAccess.get_open_error()))
		quit(1)
		return

	var version := Engine.get_version_info()
	file.store_line("Godot Engine and GodotSharp " + version["string"])
	file.store_line("https://github.com/godotengine/godot/tree/" + version["hash"])
	file.store_line("https://godotengine.org/license/")
	file.store_line(Engine.get_license_text())

	for component in Engine.get_copyright_info():
		file.store_line(component.name)
		for part in component.parts:
			file.store_line("Files: " + ", ".join(part.files))
			file.store_line("\n".join(part.copyright))
			file.store_line("License: " + part.license)
		file.store_line("")

	var licenses := Engine.get_license_info()
	var names := licenses.keys()
	names.sort()
	for name in names:
		file.store_line(name)
		file.store_line(licenses[name])

	file.flush()
	var result := file.get_error()
	file.close()
	if result != OK:
		printerr("Writing Godot notices failed: ", error_string(result))
	quit(0 if result == OK else 1)
