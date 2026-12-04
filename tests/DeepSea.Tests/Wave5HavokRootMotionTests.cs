using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Wave5HavokRootMotionTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckSynthetic(check);
        CheckSyntheticSkeletonLookup(check);
        NativeConstantPoseTests.Run(check);
    }

    private static void CheckSyntheticSkeletonLookup(Action<string, bool, string?> check)
    {
        var skeleton = new HavokSkeleton(
            "SampleAnimPkg",
            "UAPW_SampleAnimPkg",
            [
                new SkeletonBonePose("Bone01", -1, Vector3.Zero, Quaternion.Identity),
                new SkeletonBonePose("Bone02", 0, new Vector3(1.15f, 0.44f, 2.47f), Quaternion.Identity)
            ]);
        check("wave5_havok_skeleton_resolves_exact_and_socket_stripped_bone",
            skeleton.TryGetBone("Bone02", out var exact) && exact is { Name: "Bone02", ParentIndex: 0 } &&
            skeleton.TryGetBone("SOCKET_Bone02", out var stripped) && stripped == exact &&
            !skeleton.TryGetBone("MissingBone", out _), null);
    }

    private static void CheckSynthetic(Action<string, bool, string?> check)
    {
        var (bytes, bindingTarget, sampleCount, finalYaw, frameClassFixup) = MakeSyntheticPackfile();
        RootMotionLibrary library = RootMotionLibrary.ReadFromHkxBytes(bytes, "fixture.hkx");
        library.TryGetClip("fixture_step", out RootMotionClip? clip);
        check("wave5_havok_follows_local_global_and_virtual_fixups",
            library.Clips.Count == 1 && clip is { ClipName: "Fixture_Step", SourcePackage: "fixture.hkx", DurationSeconds: 4f } &&
            clip.Samples.Count == 3 && !library.TryGetClip("Missing", out _), null);
        check("wave5_havok_converts_xyz_centimeters_and_yaw_to_godot",
            clip is { Samples.Count: 3 } && clip.UpAxis == Vector3.UnitY && clip.ForwardAxis == Vector3.UnitX &&
            Vector3.Distance(clip.Samples[0].PositionMeters, new(1f, 3f, 2f)) < 1e-5f &&
            Vector3.Distance(clip.Samples[1].PositionMeters, new(1.5f, 7.5f, 2.45f)) < 1e-5f &&
            Vector3.Distance(clip.Samples[2].PositionMeters, new(4f, 3.5f, -1f)) < 1e-5f &&
            clip.Samples.Select(sample => sample.YawRadians).SequenceEqual([-0.25f, 0.25f, -0.75f]), null);
        check("wave5_havok_uses_inclusive_duration_and_first_sample_for_deltas",
            clip is { Samples.Count: 3 } && clip.Samples.Select(sample => sample.TimeSeconds).SequenceEqual([0f, 2f, 4f]) &&
            Vector3.Distance(clip.NetDisplacementMeters, new(3f, 0.5f, -3f)) < 1e-5f &&
            MathF.Abs(clip.MaxVerticalDisplacementMeters - 4.5f) < 1e-5f && clip.NetYawRadians == -0.5f, null);

        CheckWrapper(bytes, check);

        check("wave5_havok_rejects_truncation",
            new[] { 0, 7, 63, finalYaw + 3, bytes.Length - 1 }
                .All(length => RootMotionLibrary.ReadFromHkxBytes(bytes.AsSpan(0, length), "truncated").Clips.Count == 0), null);
        check("wave5_havok_rejects_invalid_header_integers",
            RejectsPatch(0, 0) && RejectsPatch(4, 0) && RejectsPatch(12, 5) &&
            RejectsPatch(16, 8) && RejectsPatch(20, int.MaxValue) && RejectsPatch(40, 0) &&
            RejectsPatch(64 + 20, int.MaxValue), null);
        check("wave5_havok_rejects_invalid_fixup_target_or_sample_array",
            RejectsPatch(bindingTarget, int.MaxValue) && RejectsPatch(frameClassFixup, int.MaxValue) &&
            RejectsPatch(sampleCount, int.MaxValue) &&
            RejectsPatch(sampleCount, -1) && RejectsPatch(finalYaw, BitConverter.SingleToInt32Bits(float.NaN)), null);

        bool RejectsPatch(int offset, int value)
        {
            byte[] corrupt = (byte[])bytes.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(offset), value);
            return RootMotionLibrary.ReadFromHkxBytes(corrupt, "corrupt").Clips.Count == 0;
        }
    }

    private static void CheckWrapper(byte[] packfile, Action<string, bool, string?> check)
    {
        var library = RootMotionLibrary.ReadFromPackage(LoadSyntheticWrapper(packfile));
        check("wave5_havok_reads_wrapper_with_multibyte_none_index",
            library.TryGetClip("Fixture_Step", out RootMotionClip? clip) && clip.Samples.Count == 3, null);
    }

    internal static UnrealPackage LoadSyntheticWrapper(byte[] packfile)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        const int nameOffset = 64;
        const int noneIndex = 64;
        string[] names = new string[noneIndex + 1];
        names[0] = "Fixture";
        names[1] = "Class";
        names[2] = "AnimationPackageWrapper";
        names[3] = "UAPW_Fixture";
        for (int i = 4; i < noneIndex; i++)
            names[i] = $"Unused{i}";
        names[noneIndex] = "None";

        file.Position = nameOffset;
        foreach (string name in names)
        {
            writer.Write((byte)(name.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(name + "\0"));
            writer.Write(0L);
        }

        int importOffset = (int)file.Position;
        WriteName(0);
        WriteName(1);
        writer.Write(0);
        WriteName(2);

        int exportOffset = (int)file.Position;
        writer.Write((byte)0x81); // Class import -1.
        writer.Write((byte)0); // No superclass.
        writer.Write(0);
        writer.Write(0);
        WriteName(3);
        writer.Write(0L);
        const int exportTailLength = 8; // Two compact fields of two bytes each and an Int32.
        int payloadOffset = (int)file.Position + exportTailLength;
        const int payloadHeaderLength = 24; // 8-byte prefix, 6-byte FName, 8-byte native header, 2-byte count.
        WriteCompact(packfile.Length + payloadHeaderLength);
        WriteCompact(payloadOffset);
        writer.Write(0);

        writer.Write(0L);
        WriteName(noneIndex);
        writer.Write(0L);
        WriteCompact(packfile.Length);
        writer.Write(packfile);

        file.Position = 0;
        writer.Write(UnrealPackage.Magic);
        writer.Write((ushort)141);
        writer.Write((ushort)56);
        writer.Write(0);
        writer.Write(names.Length);
        writer.Write(nameOffset);
        writer.Write(1);
        writer.Write(exportOffset);
        writer.Write(1);
        writer.Write(importOffset);

        string path = Path.Combine(Path.GetTempPath(), $"deepsea-havok-{Guid.NewGuid():N}.bsm");
        try
        {
            File.WriteAllBytes(path, file.ToArray());
            return new UnrealPackage(path);
        }
        finally
        {
            File.Delete(path);
        }

        void WriteName(int index)
        {
            WriteCompact(index);
            writer.Write(0);
        }

        void WriteCompact(int value)
        {
            writer.Write((byte)((value & 0x3F) | (value >= 64 ? 0x40 : 0)));
            if (value >= 64)
                writer.Write((byte)(value >> 6));
        }
    }

    private static (byte[] Bytes, int BindingTarget, int SampleCount, int FinalYaw, int FrameClassFixup) MakeSyntheticPackfile()
    {
        const int classStart = 0x100;
        const int classSize = 0xA0;
        const int animationStart = classStart + classSize;
        const int rootStart = animationStart + 0xD0;

        const int frame = 0x30;
        const int samples = 0x70;
        const int animationLocals = 0xA0;
        const int animationGlobals = animationLocals + 8;
        const int animationVirtuals = animationGlobals + 16;
        const int animationEnd = animationVirtuals + 24;

        const int binding = 0x30;
        const int entry = 0x50;
        const int clipName = 0x60;
        const int groupName = 0x70;
        const int rootLocals = 0x80;
        const int rootGlobals = rootLocals + 24;
        const int rootVirtuals = rootGlobals + 24;
        const int rootEnd = rootVirtuals + 24;

        var bytes = new byte[rootStart + rootEnd];
        int classCursor = classStart;
        bytes.AsSpan(classStart, classSize).Fill(0xFF);
        int rootType = AddClass("ap4AnimationPackageRoot");
        int bindingType = AddClass("hkAnimationBinding");
        int animationType = AddClass("hkWaveletSkeletalAnimation");
        int frameType = AddClass("hkDefaultAnimatedReferenceFrame");

        WriteInt(0, 0x57E0E057);
        WriteInt(4, 0x10C0C010);
        WriteInt(12, 4);
        WriteInt(16, 0x01000104);
        WriteInt(20, 3);
        WriteInt(24, 2);
        WriteInt(32, 0);
        WriteInt(36, rootType);
        WriteString(40, "Havok-4.1.0-r1");
        WriteSection(0, "__classnames__", classStart, classSize, classSize, classSize, classSize, classSize);
        WriteSection(1, "scriptedFixture", animationStart, animationLocals, animationGlobals, animationVirtuals,
            animationEnd, animationEnd);
        WriteSection(2, "__data__", rootStart, rootLocals, rootGlobals, rootVirtuals, rootEnd, rootEnd);

        WriteVector(animationStart + frame + 16, 0f, 0f, 1f, 0f);
        WriteVector(animationStart + frame + 32, 1f, 0f, 0f, 0f);
        WriteFloat(animationStart + frame + 48, 4f);
        WriteInt(animationStart + frame + 56, 3);
        WriteVector(animationStart + samples, 100f, 200f, 300f, 0.25f);
        WriteVector(animationStart + samples + 16, 150f, 245f, 750f, -0.25f);
        WriteVector(animationStart + samples + 32, 400f, -100f, 350f, 0.75f);

        // Local fixups use byte offsets relative to their own section. Global and
        // virtual fixups name a target section explicitly.
        WriteInts(animationStart + animationLocals, frame + 52, samples);
        WriteInts(animationStart + animationGlobals, 20, 1, frame, -1); // The final word pads the fixup table.
        WriteInts(animationStart + animationVirtuals, 0, 0, animationType, frame, 0, frameType);

        WriteInt(rootStart + 20, 1);
        WriteString(rootStart + clipName, "Fixture_Step");
        WriteString(rootStart + groupName, "syntheticGroup");
        WriteInts(rootStart + rootLocals, 16, entry, entry, clipName, entry + 4, groupName);
        WriteInts(rootStart + rootGlobals, entry + 8, 2, binding, binding, 1, 0);
        WriteInts(rootStart + rootVirtuals, 0, 0, rootType, binding, 0, bindingType);
        return (bytes, rootStart + rootGlobals + 20, animationStart + frame + 56, animationStart + samples + 44,
            animationStart + animationVirtuals + 20);

        int AddClass(string name)
        {
            WriteInt(classCursor, 0x12345678);
            bytes[classCursor + 4] = 9;
            int nameOffset = classCursor + 5;
            WriteString(nameOffset, name);
            classCursor = nameOffset + name.Length + 1;
            return nameOffset - classStart;
        }

        void WriteSection(int index, string name, int start, int locals, int globals, int virtuals, int exports, int end)
        {
            int header = 64 + index * 48;
            WriteString(header, name);
            bytes[header + 19] = 0xFF;
            WriteInts(header + 20, start, locals, globals, virtuals, exports, end, end);
        }

        void WriteString(int offset, string value)
        {
            Encoding.ASCII.GetBytes(value, bytes.AsSpan(offset, value.Length));
            bytes[offset + value.Length] = 0;
        }

        void WriteInts(int offset, params int[] values)
        {
            foreach (int value in values)
            {
                WriteInt(offset, value);
                offset += sizeof(int);
            }
        }

        void WriteVector(int offset, float x, float y, float z, float w)
        {
            WriteFloat(offset, x);
            WriteFloat(offset + 4, y);
            WriteFloat(offset + 8, z);
            WriteFloat(offset + 12, w);
        }

        void WriteFloat(int offset, float value) => WriteInt(offset, BitConverter.SingleToInt32Bits(value));

        void WriteInt(int offset, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    public static void RunGameData(string root, Action<string, bool, string?> check)
    {
        string mapDirectory = Path.Combine(root, "Content", "Maps");

        Dictionary<string, (int Wrappers, int Clips)> expected = new(StringComparer.OrdinalIgnoreCase)
        {
            ["0-Lighthouse.bsm"] = (37, 71),
            ["1-Medical.bsm"] = (44, 434),
            ["1-Welcome.bsm"] = (53, 364),
            ["2-Fisheries.bsm"] = (48, 350),
            ["2-SubBay.bsm"] = (31, 220),
            ["3-Arcadia.bsm"] = (45, 310),
            ["3-Market.bsm"] = (40, 308),
            ["4-Recreation.bsm"] = (50, 384),
            ["5-Hephaestus.bsm"] = (48, 373),
            ["5-Ryan.bsm"] = (34, 87),
            ["6-Resi.bsm"] = (40, 388),
            ["6-Slums.bsm"] = (37, 369),
            ["7-BossFight.bsm"] = (32, 348),
            ["7-Gauntlet.bsm"] = (41, 419),
            ["7-Science.bsm"] = (48, 443)
        };

        var maps = BsmLevelLoader.DiscoverCampaignMaps(root);
        check("wave5_havok_original_campaign_maps", maps.Count == expected.Count && maps.All(expected.ContainsKey),
            string.Join(", ", maps));
        int totalClips = 0;
        int totalWrappers = 0;
        foreach (string map in maps)
        {
            var package = new UnrealPackage(Path.Combine(mapDirectory, map));
            var library = RootMotionLibrary.ReadFromPackage(package);
            int wrappers = package.Exports.Count(export => package.GetClassName(export) == "AnimationPackageWrapper");
            int movingClips = library.Clips.Count(clip => clip.NetDisplacementMeters.LengthSquared() > 0.0001f);
            string metrics = $"wrappers={wrappers}, clips={library.Clips.Count}, moving={movingClips}";
            Console.WriteLine($"  WAVE5_REAL {map} {metrics}");
            check($"wave5_havok_original_{map}",
                expected.TryGetValue(map, out var counts) && wrappers == counts.Wrappers &&
                library.Clips.Count == counts.Clips &&
                library.Skeletons.Count > 0 &&
                movingClips > 0 && library.Clips.All(clip => clip.SourcePackage == package.PackageName && IsValidRealClip(clip)),
                $"{metrics}, skeletons={library.Skeletons.Count}");

            totalClips += library.Clips.Count;
            totalWrappers += wrappers;
            if (map == "1-Welcome.bsm")
            {
                CheckWelcomeClips(library, check);
                bool hasSphereSkel = library.TryGetSkeleton("WelcomeBathyAnim.WelcomeBat_Mesh", out var sphereSkel) &&
                    sphereSkel is not null &&
                    sphereSkel.TryGetBone("Bone01", out var b1) && b1 is not null &&
                    Vector3.Distance(b1.ModelPositionMeters, Vector3.Zero) < 1e-4f &&
                    sphereSkel.TryGetBone("Bone02", out var b2) && b2 is not null &&
                    Vector3.Distance(b2.ModelPositionMeters, new Vector3(1.15108f, 0.44138f, 2.47002f)) < 0.002f &&
                    MathF.Abs(b2.ModelRotation.X - (-0.0871557f)) < 0.001f;
                check("wave5_havok_original_welcome_bathysphere_skeleton_bone02", hasSphereSkel,
                    sphereSkel is null ? "skeleton missing" : $"bones={sphereSkel.Bones.Count}");

                var cabin = BsmLevelLoader.ReadPlacementMetadata(package, BsmLevelLoader.CreateClassDefaultsReader(root))
                    .SingleOrDefault(actor => actor.Label == "WelcomeBat");
                string? meshHint = cabin?.SkeletalMesh is { } mesh ? mesh.Package.GetFullName(mesh.Index) : null;
                string? firstClip = cabin?.ScriptedSequenceSteps.FirstOrDefault()?.AnimationName;
                var expectedRotation = new Quaternion(0.045437f, 0.705645f, 0.045437f, 0.705645f);
                check("native_welcome_placed_cabin_uses_authored_constant_hinge_pose",
                    firstClip == "BlastDoorPost_Fall" && library.TryGetInitialConstantPose(meshHint, firstClip, out var parked) &&
                    parked.TryGetBone("Bone02", out var hinge) &&
                    Vector3.Distance(hinge.ModelPositionMeters, new(-1.14f, 0.62708f, -2.47f)) < 0.002f &&
                    MathF.Abs(Quaternion.Dot(hinge.ModelRotation, expectedRotation)) > 0.99999f &&
                    !library.TryGetInitialConstantPose(meshHint, "WelcomeBat_Shake", out _), $"mesh={meshHint}, first={firstClip}");
            }
        }
        Console.WriteLine($"  WAVE5_REAL Original campaign: maps={maps.Count}, wrappers={totalWrappers}, clips={totalClips} (sum per map)");
    }

    private static bool IsValidRealClip(RootMotionClip clip)
    {
        if (string.IsNullOrWhiteSpace(clip.ClipName) ||
            !float.IsFinite(clip.DurationSeconds) || clip.DurationSeconds < 0 || clip.Samples.Count == 0 ||
            clip.Samples[0].TimeSeconds != 0 ||
            (clip.Samples.Count > 1 && MathF.Abs(clip.Samples[^1].TimeSeconds - clip.DurationSeconds) > 0.0001f))
            return false;

        float previousTime = 0;
        foreach (var sample in clip.Samples)
        {
            if (!float.IsFinite(sample.TimeSeconds) || sample.TimeSeconds < previousTime ||
                !float.IsFinite(sample.PositionMeters.X) || !float.IsFinite(sample.PositionMeters.Y) ||
                !float.IsFinite(sample.PositionMeters.Z) || !float.IsFinite(sample.YawRadians))
                return false;

            previousTime = sample.TimeSeconds;
        }

        return true;
    }

    private static void CheckWelcomeClips(RootMotionLibrary library, Action<string, bool, string?> check)
    {
        // Signed values measured from the serialized Havok samples. The wall climb
        // and Bathysphere jump encode height on +Z, and their minor Y displacement
        // stays horizontal in Godot. The death scenes confirm 100 raw units per meter.
        // The paired turns verify the yaw sign changes with the handedness.
        (string Name, float Duration, int Samples, Vector3 NetCentimeters, float? PeakVerticalCentimeters, float NetYawRadians)[] expected =
        [
            ("CS_CharlieDeathKiller", 43.266666f, 1299, new(750.34064f, 0, 0), null, 0),
            ("CS_CharlieDeathVictim", 27.266666f, 819, new(-575.66858f, 0, 0), null, 0),
            ("CS_CharlieDeathJumpBathy", 8.8f, 265, new(1258.44312f, -12.46090f, 2522.74756f), 2522.74756f, 0),
            ("CR_S_WelcomeAmbush", 9.2f, 277, new(-289.65466f, -462.82574f, 1138.86743f), 1138.86743f, 0),
            ("RyanAmbushJump_A", 1.7333333f, 53, new(362.74512f, 0, -277.05017f), 311.85645f, 0),
            ("RyanAmbushJump_C", 2.5f, 76, new(376.31104f, 0, -277.05017f), 311.85645f, 0),
            ("RyanAmbushJump_D", 1.6666666f, 51, new(274.69141f, 0, -275.73840f), 311.99609f, 0),
            ("ME_turnRIGHT90toRunLOW_Agg", 0.4333333f, 14, new(0, 171.43590f, 0), null, -MathF.PI / 2),
            ("ME_turnLEFT90toRunLOW_Agg", 0.4333333f, 14, new(0, -171.43591f, 0), null, MathF.PI / 2)
        ];

        foreach (var row in expected)
        {
            if (!library.TryGetClip(row.Name, out var clip) || clip is null)
            {
                check($"wave5_havok_original_welcome_{row.Name}", false, "Named root-motion clip missing");
                continue;
            }

            var raw = row.NetCentimeters;
            var expectedGodotMeters = new Vector3(raw.X, raw.Z, raw.Y) * 0.01f;
            var net = clip.NetDisplacementMeters;
            float horizontal = new Vector2(net.X, net.Z).Length();
            string metrics = FormattableString.Invariant(
                $"duration={clip.DurationSeconds:F6}s, samples={clip.Samples.Count}, net XYZ=({net.X:F6}, {net.Y:F6}, {net.Z:F6})m, horizontal={horizontal:F6}m, peak vertical={clip.MaxVerticalDisplacementMeters:F6}m, net yaw={clip.NetYawRadians:F6}rad");
            Console.WriteLine($"  WAVE5_REAL 1-Welcome.bsm {row.Name}: {metrics}");
            check($"wave5_havok_original_welcome_{row.Name}",
                clip.ClipName == row.Name && MathF.Abs(clip.DurationSeconds - row.Duration) < 0.0001f &&
                clip.Samples.Count == row.Samples && Vector3.Distance(net, expectedGodotMeters) < 0.001f &&
                clip.UpAxis == Vector3.UnitY && clip.ForwardAxis == Vector3.UnitX &&
                MathF.Abs(clip.NetYawRadians - row.NetYawRadians) < 0.0001f &&
                (row.PeakVerticalCentimeters is not float peak ||
                    MathF.Abs(clip.MaxVerticalDisplacementMeters - peak * 0.01f) < 0.001f),
                metrics);
        }
    }
}
