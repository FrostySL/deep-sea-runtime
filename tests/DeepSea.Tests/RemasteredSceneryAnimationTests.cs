using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class RemasteredSceneryAnimationTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckMaterialPannerWaveformAndPlantProperties(check);
    }

    public static void RunGameData(TestGameData data, Action<string, bool, string?> check)
    {
        if (data.RemasteredRoot is null) return;
        var catalog = new BulkTextureCatalog(Path.Combine(data.RemasteredRoot, "ContentBaked", "pc", "BulkContent", "Catalog.bdc"));

        foreach (string map in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string key = Path.GetFileNameWithoutExtension(map).Replace('-', '_').ToLowerInvariant();
            var origLevel = BsmLevelLoader.LoadMap(Path.Combine(data.OriginalRoot, "Content", "Maps", map), decodeTextures: false);
            var overlay = RemasteredSceneryOverlayReader.Read(origLevel, data.RemasteredRoot, enabled: true, catalog);
            bool skinnedOk = overlay is not null && overlay.SkeletalInstances.Count > 0 &&
                overlay.SkeletalMeshes.All(kv => kv.Value.Skin is not null && overlay.SkeletalRigs.ContainsKey(kv.Key));
            int animatedPlacements = 0;
            if (overlay is not null)
            {
                foreach (var inst in overlay.SkeletalInstances)
                {
                    if (!overlay.SkeletalRigs.TryGetValue(inst.MeshRef, out var rig)) continue;
                    var ci = NativeAnimationResolver.ResolveNamedClip(rig.Clips, inst.DefaultAnimation, allowPartial: false) ??
                        NativeAnimationResolver.ResolveInitialSetpieceClip(rig.Clips, inst.DefaultAnimation, null, isAmbient: true);
                    if (ci is not null && rig.TryReadClip(ci.Name, out var clip) && clip.FrameCount >= 2 && clip.DurationSeconds > 0f)
                        animatedPlacements++;
                }
            }
            check($"remastered_scenery_overlay_skeletal_rigs_and_clips_{key}",
                skinnedOk && animatedPlacements == overlay!.SkeletalInstances.Count,
                $"skinnedOk={skinnedOk} animated={animatedPlacements}/{overlay?.SkeletalInstances.Count} rigs={overlay?.SkeletalRigs.Count}");

            if (map == "0-Lighthouse.bsm" && overlay is not null)
            {
                var jellyOuter = overlay.Materials.Values.FirstOrDefault(m => m.FullName.EndsWith(".Jellyfish2", StringComparison.OrdinalIgnoreCase));
                var jellyInner = overlay.Materials.Values.FirstOrDefault(m => m.FullName.EndsWith(".Jellyfish", StringComparison.OrdinalIgnoreCase) && m.ClassName == "Shader");
                var kelpLong = overlay.Materials.Values.FirstOrDefault(m => m.FullName.EndsWith(".Kelp_Long_01", StringComparison.OrdinalIgnoreCase));
                var kelpPlant = overlay.Materials.Values.FirstOrDefault(m => m.FullName.EndsWith(".kelp_01", StringComparison.OrdinalIgnoreCase));
                check("remastered_scenery_0_lighthouse_overlay_jellyfish_and_kelp_materials",
                    jellyOuter is { EmissiveColor: { R: 0, G: 100, B: 100 }, EmissiveUvAnimator: { PanWaveform: 1, PanPeriodSeconds: 5f } } &&
                    jellyInner is { EmissiveColorCycle: { DurationSeconds: 11f, Colors.Count: 2 } } &&
                    kelpLong is { DiffuseUvAnimator: { PanWaveform: 1, PanPeriodSeconds: 5f } } &&
                    kelpPlant is { ShaderKind: MaterialShaderKind.Plant, PlantTimeScale: -0.5f, PlantVertDisplacement: 30f },
                    $"outer={jellyOuter?.EmissiveUvAnimator} inner={jellyInner?.EmissiveColorCycle?.DurationSeconds} kelp={kelpLong?.DiffuseUvAnimator} plant=({kelpPlant?.PlantTimeScale},{kelpPlant?.PlantVertDisplacement})");
            }
            else if (map == "1-Welcome.bsm" && overlay is not null)
            {
                var streamer = overlay.Materials.Values.FirstOrDefault(m => m.FullName.EndsWith(".Streamer_Diffuse", StringComparison.OrdinalIgnoreCase));
                check("remastered_scenery_1_welcome_overlay_opaque2s_plant_streamer",
                    streamer is { ShaderKind: MaterialShaderKind.Plant, BlendMode: MaterialBlendMode.Opaque, TwoSided: true, PlantTimeScale: -1f, PlantVertDisplacement: 8f },
                    $"streamer=({streamer?.ShaderKind},{streamer?.BlendMode},{streamer?.TwoSided},{streamer?.PlantTimeScale},{streamer?.PlantVertDisplacement})");
            }
        }
    }

    private static void CheckMaterialPannerWaveformAndPlantProperties(Action<string, bool, string?> check)
    {
        var dir = Directory.CreateTempSubdirectory("deepsea-mat-sway-");
        try
        {
            var names = new List<string> { "None" };
            var exports = new List<(string Name, int Class, int Super, int Outer, byte[] Payload)>();
            int pannerCls = Add("TexturePanner"), shaderCls = Add("Shader"), plantCls = Add("PlantShader");
            int oscPan = Add("OscPan", pannerCls, MatObj(w => { Byte(w, "Waveform", 1); Float(w, "PanTime", 5f); Float(w, "VPan", 0.05f); }));
            int linPan = Add("LinPan", pannerCls, MatObj(w => { Float(w, "PanTime", 2f); Float(w, "VPan", 1f); }));
            int oscShader = Add("OscShader", shaderCls, MatObj(w => Obj(w, "DiffuseTextureAnimator", oscPan)));
            int linShader = Add("LinShader", shaderCls, MatObj(w => Obj(w, "DiffuseTextureAnimator", linPan)));
            int swayPlant = Add("SwayPlant", plantCls, MatObj(w => { Float(w, "TimeScale", -0.5f); Float(w, "VertDisplacement", 30f); }));
            int stillPlant = Add("StillPlant", plantCls, MatObj(_ => { }));
            string path = Path.Combine(dir.FullName, "Fixture.u");
            RemasteredSceneryOverlayTests.WritePackage(path, 142, names, exports, []);

            var pkg = new UnrealPackage(path);
            var cache = new Dictionary<int, ResolvedMaterial>();
            var sizes = new Dictionary<int, (int, int)>();
            var mOsc = MaterialReader.Resolve(pkg, oscShader, cache, sizes);
            var mLin = MaterialReader.Resolve(pkg, linShader, cache, sizes);
            var mSway = MaterialReader.Resolve(pkg, swayPlant, cache, sizes);
            var mStill = MaterialReader.Resolve(pkg, stillPlant, cache, sizes);

            check("remastered_scenery_material_panner_waveform1_and_plant_sway_defaults",
                mOsc.DiffuseUvAnimator is { PanWaveform: 1, PanPeriodSeconds: 5f, VPan: 0.05f } &&
                mLin.DiffuseUvAnimator is { PanWaveform: 0, PanPeriodSeconds: 0f, VPan: 0.5f } &&
                mSway is { ShaderKind: MaterialShaderKind.Plant, PlantTimeScale: -0.5f, PlantVertDisplacement: 30f } &&
                mStill is { ShaderKind: MaterialShaderKind.Plant, PlantTimeScale: 0f, PlantVertDisplacement: 0f },
                $"osc={mOsc.DiffuseUvAnimator} lin={mLin.DiffuseUvAnimator} sway=({mSway.PlantTimeScale},{mSway.PlantVertDisplacement}) still=({mStill.PlantTimeScale},{mStill.PlantVertDisplacement})");

            int Add(string n, int c = 0, byte[]? p = null) { NameIdx(n); exports.Add((n, c, 0, 0, p ?? [])); return exports.Count; }
            int NameIdx(string n) { int i = names.IndexOf(n); if (i >= 0) return i; names.Add(n); return names.Count - 1; }
            void Name(BinaryWriter w, string n) { Compact(w, NameIdx(n)); w.Write(0); }
            byte[] MatObj(Action<BinaryWriter> fn) => Encode(w => { w.Write(4); w.Write(3); fn(w); Name(w, "None"); });
            void Float(BinaryWriter w, string f, float v) { Name(w, f); w.Write((byte)0x24); w.Write(v); }
            void Byte(BinaryWriter w, string f, byte v) { Name(w, f); w.Write((byte)0x01); w.Write(v); }
            void Obj(BinaryWriter w, string f, int r) { Name(w, f); w.Write((byte)PropertyKind.Object); Compact(w, r); }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static byte[] Encode(Action<BinaryWriter> fn) { using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms); fn(bw); return ms.ToArray(); }
    private static void Compact(BinaryWriter w, int v)
    {
        int sign = v < 0 ? 128 : 0; v = Math.Abs(v);
        w.Write((byte)(sign | (v & 63) | (v > 63 ? 64 : 0)));
        for (v >>= 6; v > 0; v >>= 7) w.Write((byte)((v & 127) | (v > 127 ? 128 : 0)));
    }
}
