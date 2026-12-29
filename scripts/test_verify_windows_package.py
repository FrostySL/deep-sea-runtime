"""Exercise the Windows package verifier with synthetic sources and indexed payloads."""

import hashlib
from pathlib import Path
import runpy
import struct
import tempfile
import unittest
from unittest.mock import patch


verifier = runpy.run_path(str(Path(__file__).with_name("verify-windows-package.py")))
VERSION = (4, 7, 2)
# Independent fixture inventory, grouped by the preview and subsequent additions.
PREVIEW = ("LightBeam Modulate PbrAdditive PbrCutout PbrOpaque PbrOpaque2S "
           "PbrTransparent Refraction ScreenDepthOfField Water")
ADDED = ("HighlightOutline LensDroplets OceanSurface ParticleAdd ParticleAddLit ParticleAlpha "
         "ParticleAlphaLit ParticleDistortion PbrTransparent2S Projector35mm UnderwaterPostFx "
         "WaveRefraction WeatherParticle")


def make_pck(files):
    payload = bytearray()
    directory = bytearray(struct.pack("<I", len(files)))
    for name, data in files.items():
        path = name.encode()
        path += b"\0" * (-len(path) % 4)
        directory += struct.pack("<I", len(path)) + path
        directory += struct.pack("<QQ16sI", len(payload), len(data), hashlib.md5(data).digest(), 0)
        payload += data
    header = struct.pack("<4s5IQQ", b"GDPC", 4, *VERSION, 2, 40, 40 + len(payload))
    return header + payload + directory


class ShaderInventoryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.game = Path(temp.name)
        scene = ".godot/exported/1/export-" + "0" * 32 + "-Main.scn"
        self.files = {
            scene: b"scene",
            "scenes/Main.tscn.remap": f'[remap]\npath="res://{scene}"'.encode(),
            "project.binary": b"ECFG",
            ".godot/uid_cache.bin": b"ids",
            ".godot/global_script_class_cache.cfg": b"classes",
            "Scripts/Example.cs": b"\n",
        }
        self.write_source(scene, self.files[scene])
        self.write_source("Scripts/Example.cs", b"source")
        for shader in PREVIEW.split() + ADDED.split():
            path = f"shaders/{shader}.gdshader"
            self.write_source(path, shader.encode())
            self.files[path] = shader.encode()
        self.write_source("shaders/Water.gdshader.uid", b"sidecar")

    def write_source(self, name, data):
        path = self.game / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)

    def verify(self):
        verifier["check_pck"](make_pck(self.files), self.game, VERSION)

    def test_complete_export(self):
        self.verify()

    def test_preview_inventory_is_incomplete(self):
        for shader in ADDED.split():
            del self.files[f"shaders/{shader}.gdshader"]
        with self.assertRaisesRegex(ValueError, "PCK resources: missing .*HighlightOutline"):
            self.verify()

    def test_missing_packed_shader(self):
        del self.files["shaders/ParticleAddLit.gdshader"]
        with self.assertRaisesRegex(ValueError, "PCK resources: missing .*ParticleAddLit"):
            self.verify()

    def test_unexpected_packed_shader(self):
        self.files["shaders/Unknown.gdshader"] = b"extra"
        with self.assertRaisesRegex(ValueError, "PCK resources: .*unexpected .*Unknown"):
            self.verify()

    def test_unexpected_nonshader_resource(self):
        self.files["shaders/Water.gdshader.uid"] = b"sidecar"
        with self.assertRaisesRegex(ValueError, r"PCK resources: .*unexpected .*Water\.gdshader\.uid"):
            self.verify()

    def test_unreviewed_source_without_export(self):
        self.write_source("other/Nested.gdshader", b"extra")
        with self.assertRaisesRegex(ValueError, "Shader sources: .*unexpected .*other/Nested"):
            self.verify()

    def test_matching_unreviewed_source_and_export(self):
        name = "shaders/Unknown.gdshader"
        self.write_source(name, b"extra")
        self.files[name] = b"extra"
        with self.assertRaisesRegex(ValueError, "Shader sources: .*unexpected .*Unknown"):
            self.verify()

    def test_missing_source(self):
        (self.game / "shaders/Water.gdshader").unlink()
        with self.assertRaisesRegex(ValueError, "Shader sources: missing .*Water"):
            self.verify()

    def test_changed_shader_with_valid_digest(self):
        self.files["shaders/WeatherParticle.gdshader"] = b"changed"
        with self.assertRaisesRegex(ValueError, "Shader mismatch: shaders/WeatherParticle"):
            self.verify()

    def test_empty_shader_and_source(self):
        name = "shaders/Water.gdshader"
        self.write_source(name, b"")
        self.files[name] = b""
        with self.assertRaisesRegex(ValueError, "Shader mismatch: shaders/Water"):
            self.verify()


class ReleaseTextTests(unittest.TestCase):
    def test_readme_matches_template_and_build_reference(self):
        template = b"Player\r\nSource for this build: @SOURCE@\r\n"
        for prefix in ("Unpublished local candidate, Git commit ", "https://example.org/org/repo/tree/"):
            reference = prefix + "a" * 40
            data = template.replace(b"@SOURCE@", reference.encode())
            with self.subTest(prefix=prefix), patch.object(Path, "read_bytes") as read_template:
                read_template.return_value = b"\xef\xbb\xbf" + template
                verifier["check_readme"](data)
                verifier["check_readme"](data, reference)
                for bad in (data + b"extra", data.replace(b"a" * 40, b"b" * 40), data.replace(b"\r\n", b"\n")):
                    with self.assertRaisesRegex(ValueError, "README differs"):
                        verifier["check_readme"](bad, reference)
                read_template.return_value = data
                with self.assertRaisesRegex(ValueError, "README differs"):
                    verifier["check_readme"](data, reference)

    def test_invalid_source_line_without_reference(self):
        line = b"Source for this build: " + b"a" * 40
        for bad in (b"prefix " + line, line + b"\n" + line, line + b"a", line + b".", line[:-1],
                    line.replace(b"a" * 40, b"0" * 40), line.replace(b"a" * 40, b"A" * 40)):
            with self.subTest(data=bad), self.assertRaisesRegex(ValueError, "one exact source revision"):
                verifier["check_readme"](bad)

    def test_godot_notice_structure(self):
        header = (b"Godot Engine and GodotSharp 4.7.2\nhttps://github.com/godotengine/godot/tree/abc123\n"
                  b"https://godotengine.org/license/\n")
        data = header + b"Component\nFiles: sample\nLicense: example\n"
        verifier["check_godot_notices"](data, "4.7.2", "abc123")
        full = data.replace(b"4.7.2", b"4.7.2.stable.mono.official").replace(b"abc123", b"abc123" + b"d" * 34)
        verifier["check_godot_notices"](full, "4.7.2", "abc123")
        for bad in (header, data.replace(b"sample", b" "), data.replace(b"example", b""),
                    full.replace(b"4.7.2", b"4.7.20"), full.replace(b"abc123", b"def456") + b"abc123\n",
                    data.replace(b"/license/", b"/"), data.replace(b"abc123", b"def456")):
            with self.subTest(data=bad), self.assertRaisesRegex(ValueError, "Unexpected Godot notices"):
                verifier["check_godot_notices"](bad, "4.7.2", "abc123")


if __name__ == "__main__":
    unittest.main()
