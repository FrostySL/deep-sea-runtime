using System.Numerics;
using System.Text;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave11EmitterAndWaterTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckWorldEffectsDirectorEmittersAndWater(check);
        CheckActorStateDirectorHiddenEmitters(check);
        CheckLevelDoorAndLightRecordCompatibility(check);
        CheckMaterialReaderSurfaceTypePreservation(check);
        CheckEmitterColorStopsAndOneShot(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        CheckRealMapsEmittersTexturesAndSurfaces(originalRoot, check);
        CheckRealDoorsAndHeroBeacons(originalRoot, check);
    }

    private static void CheckWorldEffectsDirectorEmittersAndWater(Action<string, bool, string?> check)
    {
        var sub = new SubEmitterTemplate(
            ClassName: "SpriteEmitter",
            MaxParticles: 32,
            ParticlesPerSecond: 12f,
            CoordinateSystem: EmitterCoordinateSystem.World,
            BlendMode: EmitterBlendMode.Additive,
            TextureRef: 42,
            StaticMeshRef: 0,
            LifetimeMin: 0.5f,
            LifetimeMax: 1.5f,
            SizeMin: Vector3.One,
            SizeMax: Vector3.One * 2f,
            VelocityMin: Vector3.Zero,
            VelocityMax: Vector3.UnitY,
            Acceleration: Vector3.Zero,
            ColorStart: new UnrealColor(255, 255, 255, 255),
            ColorEnd: new UnrealColor(255, 128, 0, 0),
            AutoDestroy: false,
            RespawnDeadParticles: true,
            StartLocationOffset: Vector3.Zero,
            StartLocationSpread: Vector3.Zero,
            SubdivisionsU: 1,
            SubdivisionsV: 1,
            SecondsBeforeInactive: 0f);

        var template = new EffectEmitterTemplate("GenericCustomBurst", [sub]);
        var templates = new Dictionary<string, EffectEmitterTemplate>(StringComparer.OrdinalIgnoreCase)
        {
            ["FXClass.GenericCustomBurst"] = template,
            ["GenericCustomBurst"] = template,
        };

        var director = new WorldEffectsDirector(catalog: null, playSound: null, effectEmitters: templates);
        var started = new List<ActiveVisualEffect>();
        var waterScreens = new List<string>();
        director.VisualEffectStarted += started.Add;
        director.ScreenWaterEffectTriggered += waterScreens.Add;

        bool lookupDirect = director.TryGetEmitterTemplate("GenericCustomBurst", out var t1) && ReferenceEquals(t1, template);
        bool lookupQualified = director.TryGetEmitterTemplate("FXClass.GenericCustomBurst", out var t2) && ReferenceEquals(t2, template);
        bool lookupMissing = !director.TryGetEmitterTemplate("MissingEmitterClass", out _);

        bool genericHandled = director.HandleWorldAction(new WorldActionRequest(
            0.5, 1, 10, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "GenericCustomBurst", ["ActorLabel"] = "EmitterMarker" },
            [101]));

        bool waterScreenHandled = director.HandleWorldAction(new WorldActionRequest(
            1.0, 1, 11, "ActionPlayEffect",
            new Dictionary<string, object?> { ["EffectTag"] = "WaveWash", ["ActorLabel"] = "Player" },
            []));

        bool waterPredicates =
            WorldEffectsDirector.IsWaterScreenEffect("WaveWash") &&
            WorldEffectsDirector.IsWaterScreenEffect("FXClass.Int_SheetingWater") &&
            WorldEffectsDirector.IsWaterScreenEffect("WaterOnCamera") &&
            WorldEffectsDirector.IsWaterScreenEffect("UnderwaterScreenTrigger") &&
            !WorldEffectsDirector.IsWaterScreenEffect("GenericCustomBurst");

        check("wave11_world_effects_emitter_templates_and_water_screen",
            lookupDirect && lookupQualified && lookupMissing &&
            genericHandled && started.Count >= 1 &&
            started[0].EffectClassName == "GenericCustomBurst" &&
            started[0].Kind == VisualEffectKind.Generic &&
            waterScreenHandled &&
            waterScreens.Count == 1 && waterScreens[0] == "WaveWash" &&
            waterPredicates,
            $"started={started.Count}, waterScreens={waterScreens.Count}");
    }

    private static void CheckActorStateDirectorHiddenEmitters(Action<string, bool, string?> check)
    {
        var director = new ActorStateDirector();
        var changes = new List<ActorVisibilityChange>();
        director.VisibilityChanged += changes.Add;

        bool defaultVisible = !director.IsActorHidden(501, "EmitterA", defaultHidden: false);
        bool defaultHidden = director.IsActorHidden(502, "EmitterB", defaultHidden: true);

        bool shownOk = director.HandleWorldAction(new WorldActionRequest(
            1.0, 1, 20, "ActionHideOrShowActor",
            new Dictionary<string, object?> { ["ActorLabel"] = "EmitterB", ["HideActor"] = false },
            [502]));
        bool nowVisible = !director.IsActorHidden(502, "EmitterB", defaultHidden: true);

        bool hiddenOk = director.HandleWorldAction(new WorldActionRequest(
            2.0, 1, 21, "ActionHideOrShowActor",
            new Dictionary<string, object?> { ["ActorLabel"] = "EmitterA", ["bHide"] = true },
            [501]));
        bool nowHidden = director.IsActorHidden(501, "EmitterA", defaultHidden: false);

        var snap = director.CaptureSnapshot();
        var restored = new ActorStateDirector();
        restored.RestoreSnapshot(snap);

        check("wave11_actor_state_toggles_placed_emitter_visibility",
            defaultVisible && defaultHidden &&
            shownOk && nowVisible &&
            hiddenOk && nowHidden &&
            changes.Count == 2 && !changes[0].IsHidden && changes[1].IsHidden &&
            !restored.IsActorHidden(502, "EmitterB", defaultHidden: true) &&
            restored.IsActorHidden(501, "EmitterA", defaultHidden: false),
            $"changes={changes.Count}");
    }

    private static void CheckLevelDoorAndLightRecordCompatibility(Action<string, bool, string?> check)
    {
        var door = new LevelDoor(1, "Door0", "ShockDoor", "DoorLabel", Vector3.Zero, 0f, 2f, 2.5f, false);
        bool doorDefaults = door.CanBeUsed && door.OpenSoundSchema is null && door.CloseSoundSchema is null;
        var customDoor = door with
        {
            CanBeUsed = false,
            OpenSoundSchema = "Door_Metal_Open",
            CloseSoundSchema = "Door_Metal_Close"
        };

        var light = new LevelLight(2, "Light0", LevelLightKind.Spot, Vector3.One, Vector3.UnitZ,
            new UnrealColor(255, 220, 180, 255), 1.5f, 12f, 45f, CastShadows: false);
        bool lightDefaults = !light.IsHeroBeacon && light.AttachTag is null && light.RotationRateDegreesPerSec is null;
        var customLight = light with
        {
            IsHeroBeacon = true,
            AttachTag = "BeaconHead",
            RotationRateDegreesPerSec = new Vector3(0f, 45f, 0f)
        };

        check("wave11_door_and_light_init_properties_preserve_defaults",
            doorDefaults &&
            !customDoor.CanBeUsed && customDoor.OpenSoundSchema == "Door_Metal_Open" && customDoor.CloseSoundSchema == "Door_Metal_Close" &&
            lightDefaults &&
            customLight.IsHeroBeacon && customLight.AttachTag == "BeaconHead" &&
            customLight.RotationRateDegreesPerSec == new Vector3(0f, 45f, 0f),
            null);
    }

    private static void CheckMaterialReaderSurfaceTypePreservation(Action<string, bool, string?> check)
    {
        var fixture = Directory.CreateTempSubdirectory("deepsea-surface-mat-");
        try
        {
            string pkgPath = Path.Combine(fixture.FullName, "FixtureMaterials.u");
            WriteSurfaceMaterialPackage(pkgPath);
            var pkg = new UnrealPackage(pkgPath);
            var cache = new Dictionary<int, ResolvedMaterial>();
            var sizes = new Dictionary<int, (int W, int H)>();

            int texIdx = pkg.Exports.Single(e => e.Name == "WetStoneTex").Index;
            int shaderIdx = pkg.Exports.Single(e => e.Name == "WetStoneShader").Index;
            int switchIdx = pkg.Exports.Single(e => e.Name == "WetStoneSwitch").Index;
            int explicitShaderIdx = pkg.Exports.Single(e => e.Name == "MetalGrateShader").Index;

            var texMat = MaterialReader.Resolve(pkg, texIdx, cache, sizes);
            var shaderMat = MaterialReader.Resolve(pkg, shaderIdx, cache, sizes);
            var switchMat = MaterialReader.Resolve(pkg, switchIdx, cache, sizes);
            var explicitMat = MaterialReader.Resolve(pkg, explicitShaderIdx, cache, sizes);

            check("wave11_material_reader_preserves_surface_type",
                texMat.SurfaceType == "Stone" &&
                shaderMat.SurfaceType == "Stone" &&
                switchMat.SurfaceType == "Stone" &&
                explicitMat.SurfaceType == "ThickMetal",
                $"tex={texMat.SurfaceType}, shader={shaderMat.SurfaceType}, switch={switchMat.SurfaceType}, explicit={explicitMat.SurfaceType}");
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void CheckEmitterColorStopsAndOneShot(Action<string, bool, string?> check)
    {
        var fixture = Directory.CreateTempSubdirectory("deepsea-emitter-props-");
        try
        {
            string pkgPath = Path.Combine(fixture.FullName, "FixtureEmitter.u");
            WriteSyntheticEmitterPackage(pkgPath);
            var pkg = new UnrealPackage(pkgPath);
            var defaults = new ClassDefaultsReader(_ => null);
            int emitterActorRef = pkg.Exports.Single(e => e.Name == "EmitterActor0").Index;

            var placed = EmitterReader.ReadPlacedEmitters(
                pkg,
                [emitterActorRef],
                defaults,
                (_, _) => 0,
                _ => 0);

            bool hasEmitter = placed.Count == 1 && placed[0].SubEmitters.Count == 3;
            var subs = hasEmitter ? placed[0].SubEmitters : [];

            bool stopsOk = false;
            if (subs.Count >= 1)
            {
                var continuous = subs[0];
                stopsOk = continuous.BlendMode == EmitterBlendMode.Additive &&
                          !continuous.RespawnDeadParticles &&
                          MathF.Abs(continuous.ParticlesPerSecond - 30f) < 1e-4f &&
                          !continuous.AutoDestroy &&
                          !continuous.IsOneShot &&
                          continuous.ColorStops is { Count: 3 } stops &&
                          MathF.Abs(stops[0].Time - 0.0f) < 1e-5f &&
                          MathF.Abs(stops[1].Time - 0.2f) < 1e-5f &&
                          MathF.Abs(stops[2].Time - 1.0f) < 1e-5f &&
                          stops[0].Color == new UnrealColor(0, 0, 0, 0) &&
                          stops[1].Color == new UnrealColor(255, 255, 255, 255) &&
                          stops[2].Color == new UnrealColor(0, 0, 0, 0) &&
                          continuous.ColorStart == new UnrealColor(255, 255, 255, 255) &&
                          continuous.ColorEnd == new UnrealColor(0, 0, 0, 0);
            }

            check("wave11_emitter_color_stops_additive_and_peak_fallback",
                hasEmitter && stopsOk,
                hasEmitter
                    ? $"stops={subs[0].ColorStops?.Count ?? 0}, start={subs[0].ColorStart}, end={subs[0].ColorEnd}"
                    : $"placed={placed.Count}");

            bool oneShotOk = subs.Count == 3 &&
                             !subs[0].IsOneShot &&
                             subs[1].AutoDestroy && subs[1].IsOneShot &&
                             !subs[2].AutoDestroy && subs[2].ParticlesPerSecond == 0f && subs[2].IsOneShot;

            check("wave11_emitter_is_oneshot_rules",
                hasEmitter && oneShotOk,
                hasEmitter
                    ? $"s0={subs[0].IsOneShot}, s1={subs[1].IsOneShot}, s2={subs[2].IsOneShot}"
                    : $"placed={placed.Count}");
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void CheckRealMapsEmittersTexturesAndSurfaces(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");
        string catalogPath = Path.Combine(originalRoot, "Content", "BulkContent", "Catalog.bdc");
        var origBulk = File.Exists(catalogPath) ? new BulkTextureCatalog(catalogPath) : null;
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];

        foreach (string mapName in maps)
        {
            string stem = Path.GetFileNameWithoutExtension(mapName);
            var level = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, mapName), origBulk, null, decodeTextures: true);

            var missingPlacedTextures = new List<int>();
            foreach (var pe in level.PlacedEmitters)
            {
                foreach (var sub in pe.SubEmitters)
                {
                    if (sub.TextureRef > 0 && !level.Textures.ContainsKey(sub.TextureRef))
                        missingPlacedTextures.Add(sub.TextureRef);
                }
            }

            var missingEffectTextures = new List<int>();
            foreach (var fx in level.EffectEmitters.Values)
            {
                foreach (var sub in fx.SubEmitters)
                {
                    if (sub.TextureRef > 0 && !level.Textures.ContainsKey(sub.TextureRef))
                        missingEffectTextures.Add(sub.TextureRef);
                }
            }

            int surfaceMatCount = level.Materials.Values.Count(m => !string.IsNullOrWhiteSpace(m.SurfaceType));

            check($"wave11_real_emitters_textures_surfaces_{stem}",
                level.PlacedEmitters.Count > 0 &&
                level.EffectEmitters.Count > 0 &&
                missingPlacedTextures.Count == 0 &&
                missingEffectTextures.Count == 0 &&
                surfaceMatCount > 0,
                $"placed={level.PlacedEmitters.Count}, effect={level.EffectEmitters.Count}, missingPlacedTex={missingPlacedTextures.Count}, missingFxTex={missingEffectTextures.Count}, surfaceMats={surfaceMatCount}");
        }
    }

    private static void CheckRealDoorsAndHeroBeacons(string originalRoot, Action<string, bool, string?> check)
    {
        string mapsDir = Path.Combine(originalRoot, "Content", "Maps");

        var lighthouse = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, "0-Lighthouse.bsm"), decodeTextures: false);
        var frontDoor = lighthouse.Doors.FirstOrDefault(d => d.Label.Equals("Int_FrontDoor0", StringComparison.OrdinalIgnoreCase));
        int heroBeacons = lighthouse.Lights.Count(l => l.IsHeroBeacon);
        check("wave11_real_lighthouse_nonusable_door_and_hero_beacons",
            frontDoor is { CanBeUsed: false } && heroBeacons > 0,
            $"frontDoor={(frontDoor is null ? "missing" : $"CanBeUsed={frontDoor.CanBeUsed}")}, heroBeacons={heroBeacons}");

        foreach (string mapName in new[] { "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string stem = Path.GetFileNameWithoutExtension(mapName);
            var level = BsmLevelLoader.LoadMap(Path.Combine(mapsDir, mapName), decodeTextures: false);
            var usableDoors = level.Doors.Where(d => d.CanBeUsed).ToArray();
            int withSchemas = usableDoors.Count(d =>
                !string.IsNullOrWhiteSpace(d.OpenSoundSchema) || !string.IsNullOrWhiteSpace(d.CloseSoundSchema));

            check($"wave11_real_usable_doors_and_sound_schemas_{stem}",
                usableDoors.Length > 0 && withSchemas > 0,
                $"usable={usableDoors.Length}/{level.Doors.Count}, withSchemas={withSchemas}");
        }
    }

    private static void WriteSurfaceMaterialPackage(string path)
    {
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();

        int texClass = Add("Texture", 0, []);
        int shaderClass = Add("Shader", 0, []);
        int switchClass = Add("MaterialSwitch", 0, []);

        int wetStoneTex = Add("WetStoneTex", texClass, MaterialObject(w =>
            Tag(w, "MaterialVisualType", PropertyKind.Byte, b => b.Write((byte)2)))); // Stone
        int wetStoneShader = Add("WetStoneShader", shaderClass, MaterialObject(w =>
            Reference(w, "Diffuse", wetStoneTex)));
        Add("WetStoneSwitch", switchClass, MaterialObject(w =>
            Reference(w, "Material", wetStoneShader)));
        Add("MetalGrateShader", shaderClass, MaterialObject(w =>
            Tag(w, "MaterialVisualType", PropertyKind.Byte, b => b.Write((byte)8)))); // ThickMetal

        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        stream.Position = 64;
        byte[] exportTable = Encode(writer =>
        {
            foreach (var export in exports)
            {
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0L);
                Name(writer, export.Name);
                writer.Write(0L);
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, (int)stream.Position);
                writer.Write(0);
                output.Write(export.Payload);
            }
        });

        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + '\0'));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        int exportOffset = (int)stream.Position;
        output.Write(exportTable);

        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Count);
        output.Write(nameOffset);
        output.Write(exports.Count);
        output.Write(exportOffset);
        output.Write(0);
        output.Write(importOffset);

        int Add(string name, int cls, byte[] payload)
        {
            if (!names.ContainsKey(name)) names.Add(name, names.Count);
            exports.Add((name, cls, 0, payload));
            return exports.Count;
        }

        byte[] MaterialObject(Action<BinaryWriter> tags) => Encode(w =>
        {
            w.Write(4);
            w.Write(3);
            tags(w);
            Name(w, "None");
        });

        void Reference(BinaryWriter w, string field, int reference) =>
            Tag(w, field, PropertyKind.Object, body => Compact(body, reference));

        void Tag(BinaryWriter w, string field, PropertyKind kind, Action<BinaryWriter> write)
        {
            byte[] body = Encode(write);
            Name(w, field);
            w.Write((byte)(0x50 | (byte)kind));
            w.Write(checked((byte)body.Length));
            w.Write(body);
        }

        void Name(BinaryWriter w, string name)
        {
            if (!names.TryGetValue(name, out int idx)) names.Add(name, idx = names.Count);
            Compact(w, idx);
            w.Write(0);
        }
    }

    private static void WriteSyntheticEmitterPackage(string path)
    {
        var names = new Dictionary<string, int> { ["None"] = 0 };
        var exports = new List<(string Name, int Class, int Super, byte[] Payload)>();

        int emitterClass = Add("Emitter", 0, []);
        int spriteClass = Add("SpriteEmitter", 0, []);

        int subContinuous = Add("SubContinuous", spriteClass, ObjectPayload(w =>
        {
            IntProp(w, "Blending", 2); // Additive
            BoolProp(w, "RespawnDeadParticles", false);
            FloatProp(w, "ParticlesPerSecond", 30f);
            BoolProp(w, "AutoDestroy", false);
            BoolProp(w, "UseColorScale", true);
            Tag(w, "ColorScale", PropertyKind.Array, body =>
            {
                Compact(body, 3);
                // Intentionally unsorted to verify sorting by RelativeTime.
                ColorStop(body, 1.0f, 0, 0, 0, 0);
                ColorStop(body, 0.0f, 0, 0, 0, 0);
                ColorStop(body, 0.2f, 255, 255, 255, 0);
            });
        }));

        int subAutoDestroy = Add("SubAutoDestroy", spriteClass, ObjectPayload(w =>
        {
            BoolProp(w, "AutoDestroy", true);
            FloatProp(w, "ParticlesPerSecond", 30f);
        }));

        int subZeroRate = Add("SubZeroRate", spriteClass, ObjectPayload(w =>
        {
            BoolProp(w, "AutoDestroy", false);
            FloatProp(w, "ParticlesPerSecond", 0f);
        }));

        Add("EmitterActor0", emitterClass, ObjectPayload(w =>
        {
            Tag(w, "Emitters", PropertyKind.Array, body =>
            {
                Compact(body, 3);
                Compact(body, subContinuous);
                Compact(body, subAutoDestroy);
                Compact(body, subZeroRate);
            });
        }));

        using var stream = File.Create(path);
        using var output = new BinaryWriter(stream);
        stream.Position = 64;
        byte[] exportTable = Encode(writer =>
        {
            foreach (var export in exports)
            {
                Compact(writer, export.Class);
                Compact(writer, export.Super);
                writer.Write(0L);
                Name(writer, export.Name);
                writer.Write(0L);
                Compact(writer, export.Payload.Length);
                if (export.Payload.Length > 0) Compact(writer, (int)stream.Position);
                writer.Write(0);
                output.Write(export.Payload);
            }
        });

        int nameOffset = (int)stream.Position;
        foreach (string name in names.Keys)
        {
            Compact(output, name.Length + 1);
            output.Write(Encoding.Unicode.GetBytes(name + '\0'));
            output.Write(0L);
        }

        int importOffset = (int)stream.Position;
        int exportOffset = (int)stream.Position;
        output.Write(exportTable);

        stream.Position = 0;
        output.Write(UnrealPackage.Magic);
        output.Write((ushort)141);
        output.Write((ushort)56);
        output.Write(0);
        output.Write(names.Count);
        output.Write(nameOffset);
        output.Write(exports.Count);
        output.Write(exportOffset);
        output.Write(0);
        output.Write(importOffset);

        int Add(string name, int cls, byte[] payload)
        {
            if (!names.ContainsKey(name)) names.Add(name, names.Count);
            exports.Add((name, cls, 0, payload));
            return exports.Count;
        }

        byte[] ObjectPayload(Action<BinaryWriter> tags) => Encode(w =>
        {
            w.Write(4);
            w.Write(3);
            tags(w);
            Name(w, "None");
        });

        void BoolProp(BinaryWriter w, string field, bool value)
        {
            Name(w, field);
            w.Write((byte)((value ? 0x80 : 0x00) | (byte)PropertyKind.Bool));
        }

        void IntProp(BinaryWriter w, string field, int value) =>
            Tag(w, field, PropertyKind.Int, body => body.Write(value));

        void FloatProp(BinaryWriter w, string field, float value) =>
            Tag(w, field, PropertyKind.Float, body => body.Write(value));

        void ColorStop(BinaryWriter w, float time, byte r, byte g, byte b, byte a)
        {
            FloatProp(w, "RelativeTime", time);
            Name(w, "Color");
            w.Write((byte)(0x20 | (byte)PropertyKind.Struct));
            Name(w, "Color");
            w.Write(b);
            w.Write(g);
            w.Write(r);
            w.Write(a);
            Name(w, "None");
        }

        void Tag(BinaryWriter w, string field, PropertyKind kind, Action<BinaryWriter> write)
        {
            byte[] body = Encode(write);
            Name(w, field);
            w.Write((byte)(0x50 | (byte)kind));
            w.Write(checked((byte)body.Length));
            w.Write(body);
        }

        void Name(BinaryWriter w, string name)
        {
            if (!names.TryGetValue(name, out int idx)) names.Add(name, idx = names.Count);
            Compact(w, idx);
            w.Write(0);
        }
    }

    private static byte[] Encode(Action<BinaryWriter> write)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        write(w);
        return ms.ToArray();
    }

    private static void Compact(BinaryWriter w, int value)
    {
        uint v = checked((uint)value);
        if (v < 0x40) { w.Write((byte)v); return; }
        w.Write((byte)((v & 0x3F) | 0x40));
        v >>= 6;
        while (v >= 0x80)
        {
            w.Write((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        w.Write((byte)v);
    }
}
