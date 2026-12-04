Deep Sea Runtime | Windows x64 player preview

Extract the entire ZIP into a folder of its own. Double-click
DeepSeaRuntime.exe. Use your own installation of the original BioShock
(2007) PC game. If the launcher opens, select the folder containing
Content\Maps if needed, then choose Play.
Keep the files from the ZIP together. You need a Direct3D 12-capable GPU
and driver. Godot and the .NET runtime are included.

The original installation supplies the maps, sound and textures. A separate
BioShock Remastered installation can supply optional high-resolution textures.
Both installations are read-only. This preview covers part of the campaign.
Hands and some enemies use procedural motion when animation clips are absent.

To open Welcome directly with original textures, open Command Prompt in the
extracted folder. Enter your original installation folder at the prompt.

    set /p "DEEPSEA_ORIGINAL_ROOT=Original BioShock (2007) folder: "
    DeepSeaRuntime.exe -- --map 1-Welcome.bsm --texture-mode original

Click in the window, then use WASD and the mouse to move and look. Press E
to interact. If something differs from the original, press F10, describe
what happened, then choose Save Report and Open Folder to inspect the local
report. Open GitHub Issue lets you review a draft before submitting it.

This unsigned preview may trigger a Windows SmartScreen warning. To check a
download, run the following in Command Prompt beside the ZIP and compare the
result with the SHA-256 supplied by the distributor.

    certutil -hashfile DeepSeaRuntime-windows-x64.zip SHA256

Source for this build: @SOURCE@
Copyright (c) 2026 FrostySL. Deep Sea Runtime is an independent, clean-room
engine reimplementation licensed under GPL-3.0-only. See LICENSE and the
notices folder for the terms covering this engine and its dependencies.
You supply all commercial game data. BioShock and its assets belong to their
respective owners. This project has no affiliation with 2K or Take-Two.
