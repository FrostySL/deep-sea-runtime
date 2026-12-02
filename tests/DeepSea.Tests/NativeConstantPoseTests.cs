using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class NativeConstantPoseTests
{
    private const int Data = 320, FirstAnimation = 320, SecondAnimation = 416;
    private const int FirstBinding = 64, SecondBinding = 88;
    private const int FirstBuffer = 528, SecondBuffer = 592, TrackMap = 512;

    public static void Run(Action<string, bool, string?> check)
    {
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

    private static byte[] Packfile()
    {
        const int classes = 160, entries = 32;
        const int skeleton = 112, parents = 144, bonePointers = 152, boneNames = 160, bindTransforms = 192;
        const int firstName = 296, secondName = 304, rootName = 172, tipName = 180, localStart = 640;
        (int Field, int Target)[] pointers =
        [
            (16, entries), (entries, firstName), (entries + 8, FirstBinding),
            (entries + 12, secondName), (entries + 20, SecondBinding),
            (skeleton + 4, parents), (skeleton + 12, bonePointers), (skeleton + 20, bindTransforms),
            (bonePointers, boneNames), (bonePointers + 4, boneNames + 4), (boneNames, rootName), (boneNames + 4, tipName),
            (FirstBinding, FirstAnimation), (FirstBinding + 4, TrackMap), (FirstAnimation + 84, FirstBuffer),
            (SecondBinding, SecondAnimation), (SecondBinding + 4, TrackMap), (SecondAnimation + 84, SecondBuffer)
        ];
        (int Object, int Class)[] types = [(0, 5), (skeleton, 37), (FirstBinding, 69), (SecondBinding, 69),
            (SecondAnimation, 101), (FirstAnimation, 101)];
        int virtualStart = localStart + pointers.Length * 8, end = virtualStart + types.Length * 12;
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
        for (int i = 0; i < pointers.Length; i++)
            WriteInts(Data + localStart + i * 8, pointers[i].Field, pointers[i].Target);
        for (int i = 0; i < types.Length; i++)
            WriteInts(Data + virtualStart + i * 12, types[i].Object, 0, types[i].Class);
        WriteInts(Data + 20, 2);
        WriteInts(Data + skeleton + 8, 2, 0, 2, 0, 2);
        WriteInts(Data + parents, 0x0000ffff); // Root (-1) and child (0), two signed shorts.
        WriteText(Data + rootName, "Root");
        WriteText(Data + tipName, "Tip");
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
        return bytes;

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
