"""Verify the player ZIP against the inputs used by the Windows build. Requires Python 3.10+."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import struct
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[1]
DATA = "data_DeepSea.Game_windows_x86_64/"
SHADERS = ("HighlightOutline LensDroplets LightBeam Modulate OceanSurface "
           "ParticleAdd ParticleAddLit ParticleAlpha ParticleAlphaLit ParticleDistortion "
           "PbrAdditive PbrCutout PbrOpaque PbrOpaque2S PbrTransparent PbrTransparent2S "
           "Projector35mm Refraction ScreenDepthOfField UnderwaterPostFx Water "
           "WaveRefraction WeatherParticle").split()
PRIVATE_PATH_PATTERN = re.compile(r":[/\\]+users[/\\]+|(?<![a-z0-9._-])\.[a-z][a-z0-9]*(?:-[a-z][a-z0-9]*)+[/\\]",
                                  re.ASCII | re.IGNORECASE)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def compare_inventory(actual, expected, label):
    missing, extra = sorted(expected - actual), sorted(actual - expected)
    require(not missing and not extra, f"{label}: missing {missing}, unexpected {extra}")


def fail_shader_scan(error):
    raise ValueError("Cannot inventory shader sources") from error


def check_pck(data, game, version):
    magic, fmt, major, minor, patch, flags, base, index = struct.unpack_from("<4s5IQQ", data)
    require((magic, fmt, flags) == (b"GDPC", 4, 2) and (major, minor, patch) == version,
            "Expected an unencrypted standalone PCK from the pinned Godot build")
    require(40 <= base <= index < len(data), "Invalid PCK offsets")
    reader = io.BytesIO(data)
    reader.seek(index)
    count, = struct.unpack("<I", reader.read(4))
    packed = {}
    spans = []
    for _ in range(count):
        length, = struct.unpack("<I", reader.read(4))
        name = reader.read(length).rstrip(b"\0").decode()
        offset, size, digest, flags = struct.unpack("<QQ16sI", reader.read(36))
        require(name not in packed and flags == 0 and base + offset + size <= index,
                f"Invalid PCK entry: {name}")
        payload = data[base + offset:base + offset + size]
        require(hashlib.md5(payload).digest() == digest, f"PCK digest mismatch: {name}")
        packed[name] = payload
        spans.append((base + offset, base + offset + size))
    require(reader.tell() == len(data), "Trailing data in PCK directory")
    previous = 40
    for start, end in sorted(spans) + [(index, index)]:
        require(previous <= start and not any(data[previous:start]), "Unindexed data in PCK")
        previous = end

    scene_remap = "scenes/Main.tscn.remap"
    scene = re.fullmatch(rb'\[remap\]\s+path="res://(\.godot/exported/\d+/export-[0-9a-f]{32}-Main\.scn)"\s*',
                         packed[scene_remap])
    require(scene, "Unexpected main scene remap")
    scene_path = scene[1].decode()
    expected = {scene_path, scene_remap, "project.binary", ".godot/uid_cache.bin",
                ".godot/global_script_class_cache.cfg"}
    for path in (game / "Scripts").glob("*.cs"):
        name = path.relative_to(game).as_posix()
        require(packed.get(name) == b"\n", f"Missing export stub or bundled C# source: {name}")
        expected.add(name)
    # Discovery detects drift. Only the reviewed list authorizes export.
    required_shaders = {f"shaders/{shader}.gdshader" for shader in SHADERS}
    source_shaders = {Path(folder, name).relative_to(game).as_posix()
                      for folder, _, files in os.walk(game, onerror=fail_shader_scan)
                      for name in files if name.lower().endswith(".gdshader")}
    compare_inventory(source_shaders, required_shaders, "Shader sources")
    expected.update(required_shaders)
    compare_inventory(set(packed), expected, "PCK resources")
    for name in sorted(required_shaders):
        require(packed[name] and packed[name] == (game / name).read_bytes(), f"Shader mismatch: {name}")
    require(packed[scene_path] == (game / scene_path).read_bytes() and packed["project.binary"].startswith(b"ECFG"),
            "Missing Godot scene or project settings")
    print(f"PCK: verified {count} project resources, including {len(SHADERS)} shaders.")


def private_markers():
    paths = [str(ROOT), str(Path.home())]
    for key in ("DEEPSEA_ORIGINAL_ROOT", "DEEPSEA_REMASTERED_ROOT",
                "APPDATA", "LOCALAPPDATA", "GITHUB_WORKSPACE", "NUGET_PACKAGES"):
        if os.environ.get(key):
            paths.append(os.path.abspath(os.environ[key]))
    markers = set()
    for path in paths:
        normalized = path.replace("\\", "/").lower()
        for separator in ("/", "\\", "\\\\"):
            for encoding in ("utf-8", "utf-16le"):
                markers.add(normalized.replace("/", separator).encode(encoding))
    return markers


def contains_private_path(data, markers):
    lower = data.lower()
    if any(marker in lower for marker in markers):
        return True
    # Generated files may store paths as single-byte text or as unaligned UTF-16LE.
    return (PRIVATE_PATH_PATTERN.search(data.decode("latin-1")) is not None
            or PRIVATE_PATH_PATTERN.search(data.decode("utf-16le", errors="replace")) is not None
            or PRIVATE_PATH_PATTERN.search(data[1:].decode("utf-16le", errors="replace")) is not None)


def check_readme(data, source_reference=None):
    lines = [line for line in data.splitlines() if line.lstrip().startswith(b"Source for this build:")]
    require(len(lines) == 1 and b"@SOURCE@" not in data and
            re.fullmatch(rb"Source for this build: (?:.*[ /])?(?!0{40})[0-9a-f]{40}", lines[0]),
            "Player README must identify one exact source revision")
    if source_reference is not None:
        template = (ROOT / "packaging/windows/README-RELEASE.txt").read_bytes().decode("utf-8-sig")
        require(template.count("@SOURCE@") == 1 and
                data == template.replace("@SOURCE@", source_reference).encode("utf-8"),
                "Player README differs from the build template or source reference")


def check_godot_notices(data, godot, build):
    lines = data.splitlines()
    version = re.escape(f"Godot Engine and GodotSharp {godot}".encode())
    source = re.escape(f"https://github.com/godotengine/godot/tree/{build}".encode())
    require(len(lines) >= 5 and re.match(version + rb"(?:[. -]|$)", lines[0])
            and re.fullmatch(source + rb"[0-9a-f]*", lines[1])
            and lines[2] == b"https://godotengine.org/license/"
            and all(any(line.startswith(label) and line[len(label):].strip() for line in lines[3:])
                    for label in (b"Files: ", b"License: ")), "Unexpected Godot notices")


def verify(archive, game, templates, nuget, source_reference=None):
    pins = json.loads((ROOT / "toolchain.json").read_text())
    engine_version = pins["godotVersion"].split(".")[:3]
    godot = ".".join(engine_version)
    runtime = json.loads(archive.read(DATA + "DeepSea.Game.runtimeconfig.json"))["runtimeOptions"]
    framework, = runtime["includedFrameworks"]
    require(runtime["tfm"] == "net10.0" and framework["name"] == "Microsoft.NETCore.App"
            and re.fullmatch(r"10\.0\.\d+", framework["version"]), "Expected self-contained .NET 10")
    runtime_pack = nuget / "microsoft.netcore.app.runtime.win-x64" / framework["version"]
    sources = {
        "DeepSeaRuntime.exe": templates / "windows_release_x86_64.exe",
        "LICENSE": ROOT / "LICENSE",
        "notices/DOTNET-LICENSE.txt": runtime_pack / "LICENSE.TXT",
        "notices/DOTNET-THIRD-PARTY-NOTICES.txt": runtime_pack / "THIRD-PARTY-NOTICES.TXT",
        DATA + "GodotSharp.dll": nuget / "godotsharp" / godot / "lib/net8.0/GodotSharp.dll",
    }
    for entry in ET.parse(runtime_pack / "data/RuntimeList.xml").getroot().findall("File"):
        source = runtime_pack / entry.attrib["Path"]
        sources[DATA + source.name] = source

    generated = {"DeepSeaRuntime.pck", "notices/GODOT.txt", "README-RELEASE.txt"}
    for name in ("DeepSea.Game.dll", "DeepSea.Packages.dll", "DeepSea.Core.dll",
                 "DeepSea.Game.runtimeconfig.json", "DeepSea.Game.deps.json"):
        sources[DATA + name] = game / ".godot/mono/temp/bin/ExportRelease/win-x64" / name
        generated.add(DATA + name)
    names = archive.namelist()
    require(len(names) == len(set(names)), "Duplicate ZIP entries")
    compare_inventory(set(names), sources.keys() | generated, "ZIP files")
    for name, source in sources.items():
        require(archive.read(name) == source.read_bytes(), f"Mismatch with build input: {name}")
    markers = private_markers()
    for name in generated:
        data = archive.read(name)
        require(data and not contains_private_path(data, markers), f"Empty file or private path: {name}")
        if name == "README-RELEASE.txt":
            check_readme(data, source_reference)
        if name == "notices/GODOT.txt":
            check_godot_notices(data, godot, pins["godotVersion"].split(".")[-1])
        if name.endswith(".pck"):
            check_pck(data, game, tuple(map(int, engine_version)))
    print(f"ZIP: verified {len(names)} files, including the Godot {godot} template "
          f"and .NET {framework['version']} win-x64 runtime.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("zip", type=Path)
    parser.add_argument("--templates", type=Path, default=ROOT / "artifacts/tools/godot/templates")
    parser.add_argument("--game", type=Path, default=ROOT / "game")
    parser.add_argument("--source-reference", help="Exact source reference inserted into the player README")
    parser.add_argument("--nuget", type=Path,
                        default=Path(os.environ.get("NUGET_PACKAGES", ROOT / "tmp/toolchain/packages")))
    args = parser.parse_args()
    with zipfile.ZipFile(args.zip) as archive:
        verify(archive, args.game, args.templates, args.nuget, args.source_reference)
