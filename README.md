# Deep Sea Runtime

[![CI](https://github.com/FrostySL/deep-sea-runtime/actions/workflows/ci.yml/badge.svg)](https://github.com/FrostySL/deep-sea-runtime/actions/workflows/ci.yml)
[![License: GPL-3.0-only](https://img.shields.io/badge/License-GPL--3.0--only-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20LTS-512BD4.svg)](global.json)
[![Godot 4.7.2 .NET](https://img.shields.io/badge/Godot-4.7.2%20.NET-478CBF.svg)](toolchain.json)

Deep Sea Runtime is an independent open-source C# engine rewrite for the original BioShock (2007) PC campaign. It reads maps, scripts, textures and sound directly from your own installation and renders scenes with Godot's Forward+ renderer, physically based materials, volumetric fog and animated water.

> **Work in progress:** Campaign support is under active development. The opening of `1-Welcome.bsm`—from the Bathysphere arrival through opening the first tunnel door with Electro Bolt—is playable in the [**Welcome Showcase – Windows Preview**](https://github.com/FrostySL/deep-sea-runtime/releases/tag/welcome-preview-2026-12-04) using your own BioShock (2007) PC installation. `0-Lighthouse.bsm`, `1-Welcome.bsm` and `1-Medical.bsm` load and render with both original textures and the optional Remastered high-resolution texture overlay, while several gameplay systems and controls remain early prototypes. See [Testing Guide & Known Issues (#113)](https://github.com/FrostySL/deep-sea-runtime/issues/113) to try it or help test.

![Kashmir Restaurant Art-Deco Doors and Clock rendered in Deep Sea Runtime (1-Welcome.bsm)](https://github.com/user-attachments/assets/42c780c2-1207-4ebf-b412-e0223f1e0755)

## Showcase

*Captured directly in Deep Sea Runtime (Godot 4.7.2 .NET, Forward+ / Vulkan, 1440×900) from locally installed original campaign maps with the optional Remastered high-resolution texture overlay. No game assets are stored in this repository.*

| Welcome — Plasmids Neon Staircase (`1-Welcome.bsm`) | Welcome — Gatherer's Garden Balcony (`1-Welcome.bsm`) |
| --- | --- |
| ![Plasmids Neon Staircase](https://github.com/user-attachments/assets/ac339714-f2b5-442e-bccd-5e128339b0a5) | ![Gatherer's Garden Balcony](https://github.com/user-attachments/assets/168df116-4e70-49a3-85f8-339e4d81a57e) |

| Medical Pavilion — Entrance Archway (`1-Medical.bsm`) | Medical Pavilion — Flooded Corridor (`1-Medical.bsm`) |
| --- | --- |
| ![Medical Pavilion Entrance](https://github.com/user-attachments/assets/e33e72e9-8628-4794-90c6-0adbd568f766) | ![Flooded Medical Corridor](https://github.com/user-attachments/assets/5dbba1d2-bc75-4c7d-90b8-25a9b38742eb) |

## Current status

| Area | Status | Notes |
| --- | --- | --- |
| Package, BSP, StaticMesh & SkeletalMesh loaders | Implemented | Generic UE 141/56 readers across campaign maps (no hardcoded map controllers). |
| Textures & optional Remastered overlay | Implemented | Native DXT VRAM upload from original `.blk` archives, optional Remastered HiRes textures and opt-in decorative scenery. Skeletal scenery renders in its rest pose. |
| Forward+ PBR, atmosphere & animated water | Implemented | Automatic UE2.5-to-PBR translation, ZoneInfo fog/atmosphere, volumetric fog and refraction water. |
| Audio, saves & core scripting foundation | Implemented | `FSB3` / embedded audio decoding, JSON quicksave/quickload (`user://saves/`), generic VengeanceScript execution and AI pathing core. |
| Weapon & plasmid controls, HUD & menus | Prototype / Placeholder | Temporary hand-switching (`Right-click` / `Q`), starter weapon hotkeys (`1`/`2`) and minimal HUD are drafts until original weapon/plasmid wheel, inventory and UI parity are implemented. |
| Character & viewmodel animations | In progress | Native Havok 4.1 skeletal decoding plays animations directly from the installed 2007 game (#76); broader campaign playback coverage remains tracked in #3. |
| Full campaign progression & AI parity | In progress | `1-Welcome.bsm` is playable through opening the first tunnel door; campaign progress is tracked across [level milestones](https://github.com/FrostySL/deep-sea-runtime/milestones) and [testing guide #113](https://github.com/FrostySL/deep-sea-runtime/issues/113). |

## Game files and project scope

You need a legally acquired copy of the original PC game to play. The engine ships without game files. A separate BioShock Remastered installation can supply high-resolution textures and additional decorative scenery. Campaign maps, gameplay, collision and audio come from the original 2007 game. Both installations are read-only inputs.

Deep Sea Runtime is written from scratch in C# and Godot by reading the original package and asset formats and matching observed behavior. Contributions must be independently written or come from a verifiable source with a compatible license. Proprietary source code, decompiler output and extracted game assets have no place in the repository. The game and its assets belong to their respective rights holders. Deep Sea Runtime has no affiliation with or endorsement from 2K Games or Take-Two Interactive.

**Mainline targets the base game only.** Faithful movement, combat, plasmids, scripts, AI, sound and saves are in scope, as are rendering improvements that preserve campaign behavior. Immersive controls, dual-wield combat, custom modes, custom campaigns and gameplay overhauls belong in separate GPLv3 forks.

Authored skeletal animations are decoded natively from the installed BioShock (2007) game data (#76), with procedural motion acting as a fallback where native playback is not yet covered (#3).

## Try the Windows x64 preview (no dev tools needed)

Download `DeepSeaRuntime-windows-x64.zip` and its `.sha256` checksum from [**Welcome Showcase – Windows Preview (`welcome-preview-2026-12-04`)**](https://github.com/FrostySL/deep-sea-runtime/releases/tag/welcome-preview-2026-12-04). Extract the archive, run `DeepSeaRuntime.exe`, select your local BioShock (2007) PC folder if needed and click **Play Welcome**. Press `Esc` to pause or quit, and press `F10` to capture diagnostics and report differences against the original game. See [Testing Guide, Known Issues & Where to Start (#113)](https://github.com/FrostySL/deep-sea-runtime/issues/113) for preview boundaries and known findings.

## Quick start on Windows x64

Use PowerShell 7 and the **.NET 10 LTS SDK** (`10.0.x`). PR captures require PowerShell 7.2 or later. All five projects target `net10.0`. The tested combination is SDK `10.0.103` and Godot `4.7.2 .NET`, with CLR `10.0.3` in both editor and player. Use a GPU and driver that support Forward+ for the editor and player. **D3D12 is the Windows default** and Vulkan is optional.

Run these commands from the repository root. Bootstrap downloads the pinned Godot .NET editor if needed and checks the archive's SHA-256 before extraction. The build compiles the Debug solution and imports the Godot project. The unit suite can also run on its own with the SDK and PowerShell, without Godot or a game installation.

```powershell
./scripts/bootstrap.ps1
./scripts/build.ps1
./scripts/test.ps1 -Mode UnitOnly -Configuration Release
```

### Linux x64

The same scripts run natively on Linux x64 with [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/install-other-linux) (`pwsh`), the .NET 10 SDK, `curl` and a Vulkan driver. Bootstrap downloads the pinned Linux build of Godot 4.7.2 .NET (`engineLinux` in [toolchain.json](toolchain.json)) and checks its SHA-256. **Vulkan is the Linux default** and `-Driver d3d12` is rejected. Steam installations under `$XDG_DATA_HOME/Steam` (default `~/.local/share/Steam`), `~/.steam/steam` and Flatpak Steam (`~/.var/app/com.valvesoftware.Steam/.local/share/Steam`) are discovered automatically. Otherwise, set `DEEPSEA_ORIGINAL_ROOT`. Linux paths are case-sensitive, so `DEEPSEA_ORIGINAL_ROOT` must name the folder that contains `Content/Maps` with exactly that spelling. The window check (`verify-window.ps1`) and Windows packaging remain Windows-only.

```sh
pwsh ./scripts/bootstrap.ps1
pwsh ./scripts/build.ps1
pwsh ./scripts/test.ps1 -Mode UnitOnly -Configuration Release
DEEPSEA_ORIGINAL_ROOT=/path/to/BioShock pwsh ./scripts/play.ps1
```

Starting the player without game arguments opens the launcher. It looks for the original BioShock (2007) PC game on Steam. You can also choose the folder containing `Content/Maps`. **Play Welcome** becomes available when the required files pass the checks. With Remastered textures enabled, select **Add Remastered decorative scenery** to show extra props from the Remastered maps. Scenery defaults to off. The launcher remembers your folders and visual settings in `user://launcher.cfg`.

The command-line tools also discover Steam installations automatically. To select an installation explicitly, set its variable in the same PowerShell session.

| Variable | Purpose |
| --- | --- |
| `DEEPSEA_ORIGINAL_ROOT` | Original PC installation for the campaign and data-backed checks. |
| `DEEPSEA_REMASTERED_ROOT` | Optional Remastered installation supplying `ContentBaked/pc/BulkContent` for high-resolution textures and `ContentBaked/pc/Maps` for decorative scenery. |

```powershell
$env:DEEPSEA_ORIGINAL_ROOT = Read-Host 'Original game installation folder'
./scripts/play.ps1
```

`play.ps1` opens `1-Welcome.bsm` directly and uses its command-line options independently of the launcher settings. Use the `F7` debug menu to switch maps. The first command below loads Lighthouse in Original mode. The second launches Medical with Vulkan and requests Remastered scenery. When launching the engine directly, use `--remastered-scenery` to enable scenery or `--no-remastered-scenery` to disable it. Either `--texture-mode original` or `--no-remastered-textures` disables both overlays.

```powershell
./scripts/play.ps1 -Map 0-Lighthouse.bsm -NoRemasteredTextures
./scripts/play.ps1 -Map 1-Medical.bsm -Driver vulkan -RemasteredScenery
```

Quicksaves go to `user://saves/` in Godot's per-user data directory. To see the inspector commands, list the installed maps, or run the full local test suite against game data, use the corresponding command below. The data suite needs a complete original installation. To exercise the high-resolution texture overlay, set `DEEPSEA_REMASTERED_ROOT` to your Remastered installation.

```powershell
./scripts/inspect.ps1
./scripts/inspect.ps1 list-maps
./scripts/test.ps1 -Mode WithGameData -Configuration Release
```

### Check all 15 campaign maps in separate processes

Use the original installation, .NET 10 and Node.js 22 or later. Run the synthetic checks without game data using `node --test tests/scripts/check-campaign.test.cjs`. For a full run, build the Inspector once and launch the checker from the repository root.

```powershell
dotnet build tools/DeepSea.Inspector/DeepSea.Inspector.csproj -c Release -m:1
node scripts/check-campaign.cjs
```

The checker starts one Inspector process at a time with texture decoding off. Each JSON line reports a map's status and, on success, its loader time and the process's peak working set. These measurements exclude Godot rendering. A process has 120 seconds to finish. The checker skips a load if less than 4 GiB of RAM is free. Missing, duplicate or unexpected maps, skipped loads and failures result in a nonzero exit code. To check a single map, run `./scripts/inspect.ps1 load-stats 1-Welcome.bsm`.

### Build the portable Windows x64 preview

Start from a clean Git checkout on Windows x64 with PowerShell 7.2 or later, the .NET 10 SDK and Python 3.10 or later. From the repository root, run the command below. It downloads the pinned Godot .NET tools and export templates as needed. Packaging works without either game installation.

```powershell
pwsh -File scripts/package-windows.ps1
```

To select a specific Python installation for the archive audit, pass its absolute path with `-PythonExecutable`. The output is `artifacts/preview/DeepSeaRuntime-windows-x64.zip` and its `.zip.sha256` file. To verify the ZIP after copying it, run these commands from the folder containing both files.

```powershell
$zip = 'DeepSeaRuntime-windows-x64.zip'
$expected = ((Get-Content -Raw "$zip.sha256").Trim() -split '\s+')[0]
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $expected) { throw 'ZIP checksum mismatch' }
```

Local candidates identify the source by the full local commit ID. For a distributable candidate, run **Windows x64 preview** in GitHub Actions on the branch or tag containing the reviewed source. The workflow builds that exact commit, includes its repository link in the player README and attaches the ZIP and checksum to the run. [Windows preview workflow](.github/workflows/windows-preview.yml)

## Controls

### Gameplay controls

Weapon and plasmid selection follows the original PC defaults (`DefUser.ini`). Only the base-game model is supported: one hand is raised at a time, no dual-wield.

| Input | Action | Notes |
| --- | --- | --- |
| `WASD`, mouse | Walk and look. Left-click the game window to capture the mouse. | Base movement |
| `Space`, `Ctrl` or `C` | Jump (`Space`), crouch (`Ctrl` or `C`). | Base movement |
| `Left mouse button` | Use the active weapon or cast the active plasmid. | Base game |
| `Right mouse button` | Switch between the weapon hand and the plasmid hand. | Base game |
| `Mouse wheel` | Wheel down selects the next weapon or plasmid of the raised hand, wheel up the previous one (wraps around). | Base game |
| `1`-`8` | Equip the weapon in that slot (`1` wrench, `2` pistol); raises the weapon hand. Empty slots do nothing. | Base game |
| `F1`-`F6` | Equip the plasmid in that slot; raises the plasmid hand. Empty slots do nothing. | Base game |
| `Shift` (hold) | Show the weapon and plasmid list with the selected items marked. | Simple list, not the full wheel artwork |
| `R` | Reload. | Base game |
| `E` | Interact with world objects or loot a defeated enemy. | Prototype |
| `H`, `V` | Use a first aid kit or an EVE hypo. | Prototype |
| `F8`, `F9` | Quicksave or quickload (`user://saves/`). | Implemented |

### Developer and debug shortcuts

These bindings are temporary inspection and testing helpers for engine development and PR verification, not original game controls.

| Input | Action |
| --- | --- |
| `Esc` | `Esc` pauses play. Choose **Resume** or press `Esc` again to continue, or choose **Quit to Desktop** to exit. If the debug menu or F10 dialog is open, `Esc` closes it first. |
| `M`, `J` | Toggle mute or skip the current music track. |
| `F7` | Open or close the debug menu: switch maps, toggle the diagnostic HUD, cycle lighting presets, return to the map spawn or jump to the next landmark. |
| `F10` | Open the in-game bug report and diagnostics overlay. Save reports to `user://bugreports/`. |
| `N` | Toggle noclip (`Space` ascends, `Ctrl` descends, `Shift` increases speed). |
| `Tab`, `F11` | `Tab` skips the active cutscene and releases movement locks. `F11` triggers the level intro. |

## Architecture

[DeepSea.sln](DeepSea.sln) contains five projects.

| Project | Responsibility |
| --- | --- |
| [DeepSea.Packages](src/DeepSea.Packages/DeepSea.Packages.csproj) | Pure .NET readers for UE packages, map geometry, materials, textures, sound banks and script graphs. |
| [DeepSea.Core](src/DeepSea.Core/DeepSea.Core.csproj) | Godot-independent campaign rules, including VengeanceScript execution, combat, AI and persistent state. |
| [DeepSea.Game](game/DeepSea.Game.csproj) | Godot adapter for scene construction, materials, player input, audio and the HUD. |
| [DeepSea.Inspector](tools/DeepSea.Inspector/DeepSea.Inspector.csproj) | Command-line inspection of local campaign maps and cross-map diagnostics. |
| [DeepSea.Tests](tests/DeepSea.Tests/DeepSea.Tests.csproj) | Console runner for synthetic tests and integration checks against local game data. |

## License and forks

Copyright (c) 2026 FrostySL. Deep Sea Runtime's own code, scripts and documentation are licensed under the GNU General Public License, version 3 only (`GPL-3.0-only`). Third-party components retain their own notices. The license covers neither the original game nor its assets. [Full license](LICENSE)

Forks are welcome. If you distribute a modified version, preserve the applicable notices, identify and date your changes, and meet the GPL's corresponding-source requirements when distributing binaries. If you publish your fork, we would appreciate a link back to the upstream project. [Deep Sea Runtime](https://github.com/FrostySL/deep-sea-runtime)

For contributions, see the review requirements, open starter tasks, campaign milestones and community standards. Security, source-provenance and copyright concerns have a private reporting channel. [Testing guide (#113)](https://github.com/FrostySL/deep-sea-runtime/issues/113) · [Campaign milestones](https://github.com/FrostySL/deep-sea-runtime/milestones) · [Good first issues](https://github.com/FrostySL/deep-sea-runtime/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22) · [Discussions](https://github.com/FrostySL/deep-sea-runtime/discussions) · [Contributing](CONTRIBUTING.md) · [Code of conduct](CODE_OF_CONDUCT.md) · [Security and rights reports](SECURITY.md)
