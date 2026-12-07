using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class NativeConstantPoseTests
{
    private const int Data = 512, FirstAnimation = 320, SecondAnimation = 416;
    private const int FirstBinding = 64, SecondBinding = 88;
    private const int FirstBuffer = 528, SecondBuffer = 592, TrackMap = 512;
    private const int LocalRest = 640, LocalBuffer = 784;

    public static void Run(Action<string, bool, string?> check)
    {
        CheckCameraClip(check);
        CheckLocalClips(check);
        CheckRagdoll(check);
        byte[] bytes = Packfile();
        var library = RootMotionLibrary.ReadFromHkxBytes(bytes, "Fixture");
        var expected = new Vector3(0.3f, 1, 1.2f);
        check("native_initial_attachment_pose_composes_rotated_parent_and_reordered_child_track",
            library.TryGetInitialConstantPose("Fixture.Mesh", null, out var initial) &&
            initial.TryGetBone("Tip", out var tip) && Vector3.Distance(tip.ModelPositionMeters, expected) < 1e-5f &&
            Vector3.Distance(Vector3.Transform(Vector3.UnitZ, tip.ModelRotation), Vector3.UnitY) < 1e-5f,
            initial?.Bones.Last().ModelPositionMeters.ToString());
        check("native_constant_pose_preserves_bind_and_selects_explicit_or_first_table_entry",
            library.TryGetSkeleton("Fixture.Mesh", out var bind) && bind.TryGetBone("Tip", out var rest) &&
            Vector3.Distance(rest.ModelPositionMeters, new(0, 0, 0.6f)) < 1e-5f &&
            library.TryGetInitialConstantPose("Fixture.Mesh", "Alpha", out var named) &&
            named.TryGetBone("Root", out var namedRoot) && namedRoot.ModelPositionMeters == Vector3.Zero &&
            named.TryGetBone("Tip", out var namedTip) && Vector3.Distance(namedTip.ModelPositionMeters, new(0, 0, 2)) < 1e-5f &&
            library.TryGetInitialConstantPose("Fixture.Mesh", "ForeignClip", out var fallback) &&
            fallback.TryGetBone("Tip", out var fallbackTip) && Vector3.Distance(fallbackTip.ModelPositionMeters, expected) < 1e-5f &&
            !library.TryGetInitialConstantPose("Other.Mesh", "Zulu", out _), null);
        check("native_constant_pose_rejects_unhandled_clip_without_advancing_or_substituting",
            !Patched(FirstAnimation + 44, 1).TryGetInitialConstantPose("Fixture", null, out _) &&
            !Patched(SecondBinding + 12, 1).TryGetInitialConstantPose("Fixture", "Alpha", out _) &&
            !Patched(SecondAnimation + 80, 8).TryGetInitialConstantPose("Fixture", "Alpha", out _) &&
            !Patched(FirstBuffer + 60, 0x7fff).TryGetInitialConstantPose("Fixture", "Zulu", out _), null);
        check("native_constant_pose_rejects_truncated_overlapping_or_duplicate_tracks",
            !Patched(FirstAnimation + 88, 63).TryGetInitialConstantPose("Fixture", "Zulu", out _) &&
            !Patched(FirstAnimation + 60, 54).TryGetInitialConstantPose("Fixture", "Zulu", out _) &&
            !Patched(TrackMap, 0).TryGetInitialConstantPose("Fixture", "Zulu", out _) &&
            !RootMotionLibrary.ReadFromHkxBytes(bytes.AsSpan(0, bytes.Length - 1), "Fixture")
                .TryGetInitialConstantPose("Fixture", null, out _), null);

        RootMotionLibrary Patched(int offset, int value)
        {
            var copy = (byte[])bytes.Clone();
            BitConverter.TryWriteBytes(copy.AsSpan(Data + offset), value);
            return RootMotionLibrary.ReadFromHkxBytes(copy, "Fixture");
        }
    }

    private static void CheckCameraClip(Action<string, bool, string?> check)
    {
        byte[] bytes = Packfile(camera: true);
        var library = RootMotionLibrary.ReadFromHkxBytes(bytes, "CameraFixture");
        check("native_camera_wavelet_composes_reordered_tracks_and_reads_partial_final_block",
            library.TryGetCameraClip("zulu", out var clip) && clip.DurationSeconds == 2 && clip.Samples.Count == 3 &&
            clip.Samples.Select(p => p.PositionMeters).Zip(new[] { 0.8025f, 1.2075f, 2.0025f })
                .All(pair => Vector3.Distance(pair.First, pair.Second * Vector3.UnitZ) < 1e-5f) &&
            clip.Samples.All(p => Vector3.Distance(Vector3.Transform(Vector3.UnitX, p.Rotation), Vector3.UnitZ) < 1e-5f) &&
            !library.TryGetClip("Zulu", out _), null);
        check("native_camera_keeps_absolute_orientation_without_dynamic_channels",
            library.TryGetCameraClip("Alpha", out var loop) && loop.Samples.Count == 2 &&
            loop.Samples[0] == loop.Samples[1] && loop.Samples[0].PositionMeters == new Vector3(0, 0, 2) &&
            Vector3.Distance(Vector3.Transform(Vector3.UnitX, loop.Samples[0].Rotation), Vector3.UnitY) < 1e-5f, null);
        byte[] swapped = (byte[])bytes.Clone();
        BitConverter.TryWriteBytes(swapped.AsSpan(Data + TrackMap), 0x00010000); // The moving track drives the parent.
        check("native_camera_reads_motion_carried_by_the_parent_joint",
            RootMotionLibrary.ReadFromHkxBytes(swapped, "ParentMotion").TryGetCameraClip("Zulu", out var carried) &&
            carried.Samples.Select(p => p.PositionMeters).Distinct().Count() == 3, null);
        var eight = RootMotionLibrary.ReadFromHkxBytes(Packfile(camera: true, eightFrames: true), "EightFrames");
        check("native_camera_lifts_eight_bit_coefficients_at_three_scales",
            eight.TryGetCameraClip("Zulu", out var fullBlock) && fullBlock.Samples.Count == 8 &&
            fullBlock.Samples.Zip(new[] { 6, 11.5f, 9, 10.5f, 12, 12, 12, 12 })
                .All(pair => MathF.Abs(pair.First.PositionMeters.Z * 100 - pair.Second) < 1e-4f), null);
        check("native_camera_rejects_truncated_blocks_invalid_bindings_and_unsupported_formats",
            Rejects(FirstAnimation + 80, 7) && Rejects(FirstBuffer + 44, int.MaxValue) &&
            Rejects(FirstBuffer + 36, 12) && Rejects(FirstAnimation + 40, 0x110) && Rejects(FirstAnimation + 48, 4) &&
            Rejects(TrackMap, 0) && Rejects(FirstBuffer + 28, BitConverter.SingleToInt32Bits(float.NaN)) &&
            !RootMotionLibrary.ReadFromHkxBytes(Packfile(), "OrdinaryRig").TryGetCameraClip("Zulu", out _), null);

        bool Rejects(int offset, int value)
        {
            byte[] copy = (byte[])bytes.Clone();
            BitConverter.TryWriteBytes(copy.AsSpan(Data + offset), value);
            return !RootMotionLibrary.ReadFromHkxBytes(copy, "Malformed").TryGetCameraClip("Zulu", out _);
        }
    }

    private static void CheckLocalClips(Action<string, bool, string?> check)
    {
        byte[] bytes = Packfile(local: true);
        var rig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(bytes);
        check("native_local_rig_preserves_parent_order_socket_names_and_converted_reference_scale",
            rig is not null && rig.Bones.Count == 3 && rig.FindBone("SOCKET") == 2 && rig.FindBone("Missing") == -1 &&
            rig.Bones.Select(bone => bone.ParentIndex).SequenceEqual(new[] { -1, 0, 1 }) &&
            Near(rig.Bones[1].ReferencePose.PositionMeters, new(0, 0, 0.6f)) &&
            rig.Bones[1].ReferencePose.Scale == new Vector3(1, 3, 2), null);
        var pose = new HavokLocalPose[3];
        bool decoded = rig is not null && rig.TryReadClip("zulu", out var clip) && CheckMotion(clip);
        check("native_local_wavelet_reads_animated_parent_and_reordered_static_children",
            decoded, null);
        check("native_local_wavelet_rejects_bad_selected_clip_and_keeps_other_clip_available",
            rig is not null && !rig.TryReadClip("Unknown", out _) && RejectsClip(FirstAnimation + 80, 9) &&
            RejectsClip(LocalBuffer + 72, 1) && RejectsClip(FirstAnimation + 44, int.MaxValue) &&
            RejectsClip(LocalBuffer, 0x05200019) && RejectsClip(FirstBinding + 12, 2) &&
            HavokRootMotionReader.ReadLocalRigFromHkxBytes(Patch(144, 0x00000000)) is null &&
            HavokRootMotionReader.ReadLocalRigFromHkxBytes(Patch(LocalRest + 32, 0)) is null &&
            HavokRootMotionReader.ReadLocalRigFromHkxBytes(Patch(TrackMap, 0x00020002)) is { } duplicate &&
            !duplicate.TryReadClip("Zulu", out _), null);

        bool CheckMotion(HavokLocalClip clip)
        {
            if (clip.DurationSeconds != 2 || clip.FrameCount != 3 || clip.BoneCount != 3) return false;
            clip.Sample(-1, pose);
            bool first = Near(pose[0].PositionMeters, 0.8f * Vector3.UnitX);
            clip.Sample(0.5f, pose);
            bool mixed = Near(pose[0].PositionMeters, Vector3.UnitX) &&
                Near(Vector3.Transform(Vector3.UnitX, pose[0].Rotation), Vector3.UnitX);
            clip.Sample(3, pose);
            var socket = pose[0].PositionMeters + Vector3.Transform(pose[1].PositionMeters + pose[2].PositionMeters, pose[0].Rotation);
            return first && mixed && Near(socket, new(2, 0.5f, 0.5f)) && pose.All(bone => bone.Scale == Vector3.One);
        }

        static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;

        byte[] Patch(int offset, int value)
        {
            var copy = (byte[])bytes.Clone();
            BitConverter.TryWriteBytes(copy.AsSpan(Data + offset), value);
            return copy;
        }

        bool RejectsClip(int offset, int value) => HavokRootMotionReader.ReadLocalRigFromHkxBytes(Patch(offset, value)) is { } loaded &&
            !loaded.TryReadClip("Zulu", out _) && loaded.TryReadClip("Alpha", out _);
    }

    private static void CheckRagdoll(Action<string, bool, string?> check)
    {
        var package = Wave5HavokRootMotionTests.LoadSyntheticWrapper(Packfile(ragdoll: true));
        var rig = HavokRootMotionReader.ReadRagdollWrapper(package, 1);
        var tipRest = new Vector3(0, 0, 0.6f);
        check("native_ragdoll_decodes_body_scale_mass_contact_properties_and_parent_joint",
            rig is { Bodies.Count: 2, Joints.Count: 1, AnimationRig.Bones.Count: 2 } &&
            rig.Bodies[1] is { Name: "Tip", ParentIndex: 0, MassKg: 8f, Friction: 0.6f, Restitution: 0.1f,
                LinearDamping: 0.25f, AngularDamping: 0.75f } &&
            Vector3.Distance(rig.Bodies[1].RestFrame.PositionMeters, tipRest) < 1e-5f &&
            Vector3.Distance(rig.Bodies[1].BoneRestFrame.PositionMeters, tipRest) < 1e-5f &&
            Vector3.Distance(rig.Bodies[1].CapsuleEndMeters, new(0, 0.2f, 0)) < 1e-5f &&
            MathF.Abs(rig.Bodies[1].RadiusMeters - 0.1f) < 1e-5f &&
            rig.Joints[0] is { BodyA: 0, BodyB: 1 } &&
            Vector3.Distance(rig.Joints[0].FrameA.PositionMeters, tipRest) < 1e-5f, null);

        var duplicate = Wave5HavokRootMotionTests.LoadSyntheticWrapper(Packfile(ragdoll: true, duplicateRagdollBody: true));
        check("native_ragdoll_rejects_duplicate_body_fixup_in_valid_wrapper",
            RootMotionLibrary.ReadFromPackage(duplicate).TryGetSkeleton("UAPW_Fixture", out _) &&
            HavokRootMotionReader.ReadRagdollWrapper(duplicate, 1) is null, null);
    }

    private static byte[] Packfile(bool camera = false, bool eightFrames = false, bool local = false,
        bool ragdoll = false, bool duplicateRagdollBody = false)
    {
        const int classes = 160, entries = 32;
        const int skeleton = 112, parents = 144, bonePointers = 152;
        const int firstName = 296, secondName = 304;
        int boneNames = local ? 164 : 160, bindTransforms = local ? LocalRest : 192;
        int rootName = local ? 184 : 172, tipName = local ? 192 : 180, localStart = local ? 896 : 640;
        const int instance = 640, bodies = 680, constraints = 688, ragdollSkeleton = 704;
        const int forward = 736, reverse = 800, mappings = 864, rootBody = 992, tipBody = 1376;
        const int capsule = 1760, joint = 1808, jointData = 1840;
        List<(int Field, int Target)> pointers =
        [
            (16, entries), (entries, firstName), (entries + 8, FirstBinding),
            (entries + 12, secondName), (entries + 20, SecondBinding),
            (skeleton + 4, parents), (skeleton + 12, bonePointers), (skeleton + 20, bindTransforms),
            (bonePointers, boneNames), (bonePointers + 4, boneNames + 4), (boneNames, rootName), (boneNames + 4, tipName),
            (FirstBinding, FirstAnimation), (FirstBinding + 4, TrackMap), (FirstAnimation + 84, local ? LocalBuffer : FirstBuffer),
            (SecondBinding, SecondAnimation), (SecondBinding + 4, TrackMap), (SecondAnimation + 84, SecondBuffer)
        ];
        List<(int Object, int Class)> types = [(0, 5), (skeleton, 37), (FirstBinding, 69), (SecondBinding, 69),
            (SecondAnimation, 101), (FirstAnimation, 101)];
        if (local)
        {
            pointers.Add((bonePointers + 8, boneNames + 8));
            pointers.Add((boneNames + 8, 200));
        }
        if (ragdoll)
        {
            localStart = 2160;
            pointers.AddRange([
                (instance + 8, bodies), (instance + 20, constraints), (instance + 32, ragdollSkeleton),
                (bodies, rootBody), (bodies + 4, duplicateRagdollBody ? rootBody : tipBody), (constraints, joint),
                (ragdollSkeleton + 4, parents), (ragdollSkeleton + 12, bonePointers), (ragdollSkeleton + 20, bindTransforms),
                (forward + 8, skeleton), (forward + 12, ragdollSkeleton), (forward + 16, mappings),
                (reverse + 8, ragdollSkeleton), (reverse + 12, skeleton), (reverse + 16, mappings),
                (rootBody + 28, capsule), (tipBody + 28, capsule),
                (joint + 12, jointData), (joint + 20, rootBody), (joint + 24, tipBody)]);
            types.AddRange([
                (instance, 136), (ragdollSkeleton, 37), (forward, 168), (reverse, 168),
                (rootBody, 200), (tipBody, 200), (capsule, 232), (joint, 264), (jointData, 296)]);
        }
        int virtualStart = localStart + pointers.Count * 8, end = virtualStart + types.Count * 12;
        byte[] bytes = new byte[Data + end];
        using var buffer = new MemoryStream(bytes);
        using var w = new BinaryWriter(buffer);
        WriteInts(0, 0x57e0e057, 0x10c0c010, 0, 4, 0x01000104, 2, 1, 0, 0, 5);
        WriteText(40, "Havok-4.1.0-r1");
        WriteText(64, "__classnames__");
        WriteInts(84, classes, Data - classes, Data - classes, Data - classes, Data - classes, Data - classes, Data - classes);
        WriteText(112, "__data__");
        WriteInts(132, Data, localStart, virtualStart, virtualStart, end, end, end);
        WriteText(classes + 5, "ap4AnimationPackageRoot");
        WriteText(classes + 37, "hkSkeleton");
        WriteText(classes + 69, "hkAnimationBinding");
        WriteText(classes + 101, "hkWaveletSkeletalAnimation");
        if (ragdoll)
        {
            WriteText(classes + 136, "hkRagdollInstance");
            WriteText(classes + 168, "hkSkeletonMapper");
            WriteText(classes + 200, "hkRigidBody");
            WriteText(classes + 232, "hkCapsuleShape");
            WriteText(classes + 264, "hkConstraintInstance");
            WriteText(classes + 296, "hkRagdollConstraintData");
        }
        for (int i = 0; i < pointers.Count; i++)
            WriteInts(Data + localStart + i * 8, pointers[i].Field, pointers[i].Target);
        for (int i = 0; i < types.Count; i++)
            WriteInts(Data + virtualStart + i * 12, types[i].Object, 0, types[i].Class);
        WriteInts(Data + 20, 2);
        WriteInts(Data + skeleton + 8, 2, 0, 2, 0, 2);
        WriteInts(Data + parents, 0x0000ffff); // Root (-1) and child (0), two signed shorts.
        WriteText(Data + rootName, "Root");
        WriteText(Data + tipName, camera ? "CameraDummy" : "Tip");
        WriteFloats(Data + bindTransforms, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteFloats(Data + bindTransforms + 48, 0, 60, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteText(Data + firstName, "Zulu");
        WriteText(Data + secondName, "Alpha");
        WriteInts(Data + TrackMap, 1); // Track 0 -> Tip, track 1 -> Root.
        Pose(FirstBinding, FirstAnimation, FirstBuffer, 0x00250025, maskOffset: 60, staticOffset: 0, staticEnd: 56, size: 64);
        Pose(SecondBinding, SecondAnimation, SecondBuffer, 0x002a0025, maskOffset: 0, staticOffset: 4, staticEnd: 32, size: 32);
        float half = MathF.Sqrt(0.5f);
        WriteFloats(Data + FirstBuffer, 100, 0, 0, half, 0, 0, half, 30, 20, 100, 0, 0, half, half);
        WriteFloats(Data + SecondBuffer + 4, 0, 200, 0, 0, 0, 0, 1);
        if (camera)
        {
            // The child has a changing X under a parent rotated 90 degrees about native Z.
            WriteFloats(Data + FirstAnimation + 12, 2);
            WriteInts(Data + FirstAnimation + 32, 3, 2, 16, 1, 28, 32, 36, 0, 4, 40, 2, 48, 8);
            WriteInts(Data + FirstBuffer, 0x00260128);
            WriteFloats(Data + FirstBuffer + 4, 0, 0, 0, 0, half, half, 0, 65536);
            WriteInts(Data + FirstBuffer + 36, 16, 0, 5);
            // First block: average 100.5, detail 40.5. Second: average 200.5, implicit detail 0.5.
            buffer.Position = Data + FirstBuffer + 48;
            w.Write(new byte[] { 0, 100, 0, 40, 0, 2, 200, 0 });
            if (eightFrames)
            {
                WriteInts(Data + FirstAnimation + 32, 8, 8, 8);
                WriteInts(Data + FirstAnimation + 72, 1, 48, 9);
                WriteFloats(Data + FirstBuffer + 28, -0.5f, 256);
                WriteInts(Data + FirstBuffer + 36, 8);
                buffer.Position = Data + FirstBuffer + 48;
                w.Write(new byte[] { 0, 10, 4, 0, 0, 4, 0, 0, 0 });
            }

            WriteFloats(Data + SecondAnimation + 12, 1);
            WriteInts(Data + SecondAnimation + 32, 2, 2, 0, 0, 32, 32, 32, 0, 4, 32, 1, 36, 0, 0, 36);
            WriteFloats(Data + SecondBuffer + 4, 0, 200, 0, 0, -half, 0, half);
        }
        if (local)
        {
            WriteInts(Data + skeleton + 8, 3, 0, 3, 0, 3);
            WriteInts(Data + parents, 0x0000ffff, 1); // The socket is parented to Tip.
            WriteText(Data + 200, "Socket");
            WriteFloats(Data + LocalRest + 48 + 32, 1, 2, 3);
            WriteFloats(Data + LocalRest + 96, 0, 0, 30, 0, 0, 0, 0, 1, 1, 1, 1, 0);
            WriteInts(Data + TrackMap, 0x00000002, 1); // Socket, Root, Tip.
            WriteInts(Data + FirstBinding + 8, 3);
            WriteInts(Data + FirstAnimation + 16, 3);
            WriteFloats(Data + FirstAnimation + 12, 2);
            WriteInts(Data + FirstAnimation + 32, 3, 2, 8, 2, 52, 60, 68, 0, 8, 72, 2, 80, 12, 0, 92);
            WriteInts(Data + LocalBuffer, 0x05200029, 0x29); // Root has dynamic X translation and Z quaternion components.
            WriteFloats(Data + LocalBuffer + 8, 0, 0, 50, 0, 0, 0, 0, 1, 50, 0, 0);
            WriteFloats(Data + LocalBuffer + 52, -0.5f, -0.005f, 256, 2.56f);
            WriteInts(Data + LocalBuffer + 68, 0x0808, 0, 6);
            buffer.Position = Data + LocalBuffer + 80;
            w.Write(new byte[] { 0, 100, 40, 0, 0, 40, 0, 200, 0, 0, 100, 0 });

            WriteInts(Data + SecondBinding + 8, 3);
            WriteInts(Data + SecondAnimation + 16, 3);
            WriteFloats(Data + SecondAnimation + 12, 1);
            WriteInts(Data + SecondAnimation + 32, 2, 2, 0, 0, 8, 8, 8, 0, 8, 8, 1, 12, 0, 0, 12);
            WriteInts(Data + SecondBuffer, 0x002a002a, 0x002a, 0);
        }
        if (ragdoll)
        {
            WriteInts(Data + instance + 12, 2, 2);
            WriteInts(Data + instance + 24, 1, 1);
            WriteInts(Data + ragdollSkeleton + 8, 2, 0, 2, 0, 2);
            WriteInts(Data + forward + 20, 2, 2);
            WriteInts(Data + reverse + 20, 2, 2);
            WriteInts(Data + mappings + 64, 0x00010001);
            WriteFloats(Data + mappings + 16, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
            WriteFloats(Data + mappings + 80, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
            WriteFloats(Data + capsule + 12, 0.2f, 0, 0, -0.4f, 0.2f, 0, 0, 0.4f, 0.2f);
            WriteFloats(Data + tipBody + 96, 0.6f, 0.1f);
            WriteFloats(Data + tipBody + 348, 0.25f, 0.75f);
            WriteFloats(Data + rootBody + 380, 0.25f);
            WriteFloats(Data + tipBody + 380, 0.125f);
            Frame(rootBody + 176, 0);
            Frame(tipBody + 176, 1.2f);
            Frame(jointData + 32, 1.2f);
            Frame(jointData + 96, 0);
        }
        return bytes;

        void Frame(int offset, float y) =>
            WriteFloats(Data + offset, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, y, 0, 0);

        void Pose(int binding, int animation, int payload, int masks, int maskOffset, int staticOffset, int staticEnd, int size)
        {
            WriteInts(Data + binding + 8, 2);
            WriteInts(Data + animation + 16, 2);
            WriteInts(Data + animation + 60, maskOffset, staticOffset, staticEnd);
            WriteInts(Data + animation + 88, size);
            WriteInts(Data + payload + maskOffset, masks);
        }

        void WriteInts(int offset, params int[] values)
        {
            buffer.Position = offset;
            foreach (int value in values) w.Write(value);
        }
        void WriteFloats(int offset, params float[] values)
        {
            buffer.Position = offset;
            foreach (float value in values) w.Write(value);
        }
        void WriteText(int offset, string value)
        {
            buffer.Position = offset;
            w.Write(Encoding.ASCII.GetBytes(value + '\0'));
        }
    }
}
