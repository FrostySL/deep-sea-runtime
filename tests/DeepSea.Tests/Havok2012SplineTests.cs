using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class Havok2012SplineTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckWrapperWithTaggedPropertyAndPartialScale(check);
        CheckMultiBlock8BitAndQuatFormats(check);
        CheckAdditiveCubicUncompressedAndMalformed(check);
    }

    public static void RunGameData(TestGameData data, Action<string, bool, string?> check)
    {
        if (data.RemasteredRoot is null) return;

        foreach (string map in new[] { "0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm" })
        {
            string key = Path.GetFileNameWithoutExtension(map).Replace('-', '_').ToLowerInvariant();
            string remMapPath = Path.Combine(data.RemasteredRoot, "ContentBaked", "pc", "Maps", map);
            var remPkg = new UnrealPackage(remMapPath);
            var seenOuters = new HashSet<int>();
            int totalClips = 0, decodedClips = 0, failedClips = 0;
            string? firstFailure = null;
            foreach (var exp in remPkg.Exports)
            {
                if (remPkg.GetClassName(exp) != "SkeletalMesh" || !seenOuters.Add(exp.Outer)) continue;
                if (HavokRootMotionReader.ReadLocalRig(remPkg, exp.Index, resolveRagdollPair: true) is not { } rig) continue;
                foreach (var info in rig.Clips)
                {
                    totalClips++;
                    if (rig.TryReadClip(info.Name, out _)) decodedClips++;
                    else { failedClips++; firstFailure ??= $"{remPkg.GetFullName(exp.Outer)}:{info.Name}"; }
                }
            }
            check($"havok2012_all_clips_decode_{key}",
                totalClips > 0 && failedClips == 0,
                $"decoded={decodedClips}/{totalClips} failed={failedClips} first={firstFailure}");

            if (map == "0-Lighthouse.bsm")
            {
                var origPkg = new UnrealPackage(Path.Combine(data.OriginalRoot, "Content", "Maps", map));
                var oExp = origPkg.Exports.FirstOrDefault(e => origPkg.GetClassName(e) == "SkeletalMesh" &&
                    origPkg.GetFullName(e.Index).EndsWith("GiantSquid_Mesh", StringComparison.OrdinalIgnoreCase));
                var rExp = remPkg.Exports.FirstOrDefault(e => remPkg.GetClassName(e) == "SkeletalMesh" &&
                    remPkg.GetFullName(e.Index).EndsWith("GiantSquid_Mesh", StringComparison.OrdinalIgnoreCase));
                var oRig = oExp is not null ? HavokRootMotionReader.ReadLocalRig(origPkg, oExp.Index, true) : null;
                var rRig = rExp is not null ? HavokRootMotionReader.ReadLocalRig(remPkg, rExp.Index, true) : null;
                float maxPosErr = float.PositiveInfinity, maxRotDeg = float.PositiveInfinity;
                if (oRig is not null && rRig is not null && oRig.Bones.Count == rRig.Bones.Count &&
                    oRig.TryReadClip("GiantSquid_Path", out var oc) && rRig.TryReadClip("GiantSquid_Path", out var rc))
                {
                    maxPosErr = 0f; maxRotDeg = 0f;
                    var op = new HavokLocalPose[oRig.Bones.Count];
                    var rp = new HavokLocalPose[rRig.Bones.Count];
                    for (int f = 0; f < oc.FrameCount; f++)
                    {
                        float t = oc.DurationSeconds * f / Math.Max(1, oc.FrameCount - 1);
                        oc.Sample(t, op); rc.Sample(t, rp);
                        for (int b = 0; b < oRig.Bones.Count; b++)
                        {
                            maxPosErr = MathF.Max(maxPosErr, Vector3.Distance(op[b].PositionMeters, rp[b].PositionMeters));
                            float dot = Math.Clamp(MathF.Abs(Quaternion.Dot(op[b].Rotation, rp[b].Rotation)), 0f, 1f);
                            maxRotDeg = MathF.Max(maxRotDeg, 2f * MathF.Acos(dot) * (180f / MathF.PI));
                        }
                    }
                }
                check("havok2012_matches_havok41_giant_squid_path",
                    maxPosErr < 0.2f && maxRotDeg < 1.0f,
                    $"maxPosErr={maxPosErr:F4}m maxRotDeg={maxRotDeg:F3}deg");
            }
        }
    }

    private static void CheckWrapperWithTaggedPropertyAndPartialScale(Action<string, bool, string?> check)
    {
        // Build a 1-block hk_2012.2.0-r1 packfile with 2 bones, 1 animated track (16-bit pos, 40-bit rot, partial scaleMask=0x01 -> (2,1,1)).
        byte[] block = BuildBlock(posQuant: 1, rotQuant: 1, sclQuant: 1,
            posMask: 0x12, // spline X (100..200cm), static Y (50cm), omitted Z (0cm)
            rotMask: 0x10, // spline rotation
            sclMask: 0x01, // static X = 2.0, omitted Y/Z must default to 1.0!
            ctrlPosX: [0, 65535], minPosX: 100f, maxPosX: 200f, staticPosY: 50f,
            ctrlQuats: [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f)],
            staticScaleX: 2f, knots: [0, 0, 2, 2]);
        byte[] hkx = BuildHavok2012Packfile(numFrames: 3, maxFramesPerBlock: 4, blockPayloads: [block]);

        // Wrap inside a synthetic UnrealPackage with CheckpointTypePadding(Int) property before native header.
        var dir = Directory.CreateTempSubdirectory("deepsea-hk2012-");
        try
        {
            var names = new List<string> { "None" };
            var exports = new List<(string Name, int Class, int Super, int Outer, byte[] Payload)>();
            int pkgCls = Add("Package"), meshCls = Add("SkeletalMesh"), wrapCls = Add("AnimationPackageWrapper");
            int outer = Add("TestRig", pkgCls);
            int meshIdx = Add("TestMesh", meshCls, outer, SkeletalMeshSkinTests.BuildSkeletalPayload([0, 1, 2], 0, [0, 255, 0, 0, 0, 0, 0, 0], version: 142));
            byte[] wrapPayload = Encode(w =>
            {
                w.Write(4); w.Write(2);
                Name(w, "CheckpointTypePadding"); w.Write((byte)0x22); w.Write(12345);
                Name(w, "None");
                w.Write(4); w.Write(2);
                Compact(w, hkx.Length);
                w.Write(hkx);
            });
            Add("UAPW_TestRig", wrapCls, outer, wrapPayload);
            string path = Path.Combine(dir.FullName, "Fixture.bsm");
            RemasteredSceneryOverlayTests.WritePackage(path, 142, names, exports, []);

            var pkg = new UnrealPackage(path);
            var rig = HavokRootMotionReader.ReadLocalRig(pkg, meshIdx, resolveRagdollPair: true);
            var p0 = new HavokLocalPose[2];
            var pEnd = new HavokLocalPose[2];
            bool ok = rig is { Bones.Count: 2, Clips.Count: 1 } && rig.TryReadClip("TestSpline", out var clip) &&
                      clip.FrameCount == 3 && !clip.IsAdditive;
            if (ok && rig!.TryReadClip("TestSpline", out var c)) { c.Sample(0f, p0); c.Sample(c.DurationSeconds, pEnd); }
            // UE (100, 50, 0) cm -> Godot (1.0, 0.0, 0.5) m; end UE (200, 50, 0) -> Godot (2.0, 0.0, 0.5) m.
            // Partial scale (2, 1, 1) -> Godot (2, 1, 1). Unmapped bone 1 preserves reference pos (0, 0, 0.6).
            var expectedEndRot = Quaternion.Normalize(new Quaternion(0f, -MathF.Sin(MathF.PI * 0.25f), 0f, MathF.Cos(MathF.PI * 0.25f)));
            bool valuesOk = ok &&
                Vector3.Distance(p0[0].PositionMeters, new Vector3(1f, 0f, 0.5f)) < 1e-3f &&
                Vector3.Distance(pEnd[0].PositionMeters, new Vector3(2f, 0f, 0.5f)) < 1e-3f &&
                MathF.Abs(Quaternion.Dot(pEnd[0].Rotation, expectedEndRot)) > 0.999f &&
                Vector3.Distance(p0[0].Scale, new Vector3(2f, 1f, 1f)) < 1e-4f &&
                Vector3.Distance(p0[1].PositionMeters, new Vector3(0f, 0f, 0.6f)) < 1e-5f;
            check("havok2012_spline_wrapper_props_and_partial_scale_mask", valuesOk,
                ok ? $"p0={p0[0].PositionMeters} pEnd={pEnd[0].PositionMeters} scl={p0[0].Scale} b1={p0[1].PositionMeters}" : "decode failed");

            int Add(string n, int c = 0, int o = 0, byte[]? p = null) { NameIdx(n); exports.Add((n, c, 0, o, p ?? [])); return exports.Count; }
            int NameIdx(string n) { int i = names.IndexOf(n); if (i >= 0) return i; names.Add(n); return names.Count - 1; }
            void Name(BinaryWriter w, string n) { Compact(w, NameIdx(n)); w.Write(0); }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void CheckMultiBlock8BitAndQuatFormats(Action<string, bool, string?> check)
    {
        // Two blocks with maxFramesPerBlock=4, numFrames=6 -> blk0: frames 0..3 (4 frames), blk1: frames 3..5 (3 frames).
        // Tests 8-bit scalar quantization + 48-bit quat (blk0) and 40-bit quat (blk1), plus rejection of unsupported quant=0 (POLAR32).
        var midRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.25f);
        var endRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
        byte[] blk0 = BuildBlock(posQuant: 0, rotQuant: 2, sclQuant: 0,
            posMask: 0x10, rotMask: 0x10, sclMask: 0x00,
            ctrlPosX: [0, 255], minPosX: 0f, maxPosX: 300f, staticPosY: 0f,
            ctrlQuats: [Quaternion.Identity, midRot], staticScaleX: 1f, knots: [0, 0, 3, 3]);
        byte[] blk1 = BuildBlock(posQuant: 0, rotQuant: 1, sclQuant: 0,
            posMask: 0x10, rotMask: 0x10, sclMask: 0x00,
            ctrlPosX: [0, 255], minPosX: 300f, maxPosX: 500f, staticPosY: 0f,
            ctrlQuats: [midRot, -endRot], staticScaleX: 1f, knots: [0, 0, 2, 2]); // negated endRot verifies hemisphere alignment
        byte[] hkx = BuildHavok2012Packfile(numFrames: 6, maxFramesPerBlock: 4, blockPayloads: [blk0, blk1]);

        byte[] unsupportedPolar = BuildBlock(posQuant: 0, rotQuant: 0, sclQuant: 0,
            posMask: 0x10, rotMask: 0x01, sclMask: 0x00,
            ctrlPosX: [0, 255], minPosX: 0f, maxPosX: 100f, staticPosY: 0f,
            ctrlQuats: [Quaternion.Identity], staticScaleX: 1f, knots: [0, 0, 2, 2]);
        var polarRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(BuildHavok2012Packfile(3, 4, [unsupportedPolar]));
        bool polarRejected = polarRig is not null && !polarRig.TryReadClip("TestSpline", out _);

        var rig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(hkx);
        var pMid = new HavokLocalPose[2];
        var pEnd = new HavokLocalPose[2];
        bool ok = rig is not null && rig.TryReadClip("TestSpline", out var clip) && clip.FrameCount == 6;
        if (ok && rig!.TryReadClip("TestSpline", out var c))
        {
            c.Sample(c.DurationSeconds * 3f / 5f, pMid);
            c.Sample(c.DurationSeconds, pEnd);
        }
        var expEndRot = Quaternion.Normalize(new Quaternion(0f, -MathF.Sin(MathF.PI * 0.25f), 0f, MathF.Cos(MathF.PI * 0.25f)));
        check("havok2012_spline_multiblock_8bit_and_40_48bit_quats",
            ok && polarRejected && MathF.Abs(pMid[0].PositionMeters.X - 3f) < 0.02f &&
            MathF.Abs(pEnd[0].PositionMeters.X - 5f) < 0.02f &&
            MathF.Abs(Quaternion.Dot(pEnd[0].Rotation, expEndRot)) > 0.995f &&
            Vector3.Distance(pEnd[0].Scale, Vector3.One) < 1e-4f,
            ok ? $"midX={pMid[0].PositionMeters.X:F3} endX={pEnd[0].PositionMeters.X:F3} polarRejected={polarRejected}" : "decode failed");
    }

    private static void CheckAdditiveCubicUncompressedAndMalformed(Action<string, bool, string?> check)
    {
        // Degree-3 cubic position spline (4 ctrl points, 8 knots) + static 128-bit uncompressed quat + additive blendHint=1.
        var staticRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
        byte[] block = BuildBlock(posQuant: 1, rotQuant: 5, sclQuant: 1,
            posMask: 0x10, rotMask: 0x01, sclMask: 0x00,
            ctrlPosX: [0, 21845, 43690, 65535], minPosX: 0f, maxPosX: 300f, staticPosY: 0f,
            ctrlQuats: [staticRot], staticScaleX: 1f, knots: [0, 0, 0, 0, 3, 3, 3, 3], degree: 3);
        byte[] hkx = BuildHavok2012Packfile(numFrames: 4, maxFramesPerBlock: 4, blockPayloads: [block], blendHint: 1);

        var rig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(hkx);
        var pMid = new HavokLocalPose[2];
        var pEnd = new HavokLocalPose[2];
        bool ok = rig is not null && rig.TryReadClip("TestSpline", out var clip) && clip.IsAdditive && clip.FrameCount == 4;
        if (ok && rig!.TryReadClip("TestSpline", out var c))
        {
            c.Sample(c.DurationSeconds * 0.5f, pMid);
            c.Sample(c.DurationSeconds, pEnd);
        }
        var expRot = Quaternion.Normalize(new Quaternion(0f, -MathF.Sin(MathF.PI * 0.25f), 0f, MathF.Cos(MathF.PI * 0.25f)));
        bool truncatedSafe = HavokRootMotionReader.ReadLocalRigFromHkxBytes(hkx[..(hkx.Length / 2)]) is null &&
                             HavokRootMotionReader.ReadLocalRigFromHkxBytes([]) is null;
        // Malformed splines: nCtrl <= degree must reject safely without IndexOutOfRangeException, and non-monotonic knots must reject.
        byte[] badCtrlCount = BuildBlock(posQuant: 0, rotQuant: 1, sclQuant: 0,
            posMask: 0x10, rotMask: 0x00, sclMask: 0x00,
            ctrlPosX: [0], minPosX: 0f, maxPosX: 100f, staticPosY: 0f,
            ctrlQuats: [Quaternion.Identity], staticScaleX: 1f, knots: [0, 0, 0, 0, 3], degree: 3);
        byte[] badKnots = BuildBlock(posQuant: 0, rotQuant: 1, sclQuant: 0,
            posMask: 0x10, rotMask: 0x00, sclMask: 0x00,
            ctrlPosX: [0, 50, 100, 255], minPosX: 0f, maxPosX: 100f, staticPosY: 0f,
            ctrlQuats: [Quaternion.Identity], staticScaleX: 1f, knots: [0, 0, 5, 2, 10, 10], degree: 1);
        var badCtrlRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(BuildHavok2012Packfile(4, 4, [badCtrlCount]));
        var badKnotRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(BuildHavok2012Packfile(4, 4, [badKnots]));
        bool malformedSplinesSafe = (badCtrlRig is not null && !badCtrlRig.TryReadClip("TestSpline", out _)) &&
                                    (badKnotRig is not null && !badKnotRig.TryReadClip("TestSpline", out _));
        // Single-frame clip (numFrames=1, maxFramesPerBlock=1, static pose) must decode cleanly.
        byte[] singleFrame = Encode(w => { w.Write((byte)0x45); w.Write((byte)0x01); w.Write((byte)0x00); w.Write((byte)0x00); w.Write(150f); });
        var singleRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(BuildHavok2012Packfile(1, 1, [singleFrame]));
        bool singleFrameOk = singleRig is not null && singleRig.TryReadClip("TestSpline", out var sc) && sc.FrameCount == 1;
        check("havok2012_spline_additive_cubic_128bit_quat_and_malformed_safe",
            ok && truncatedSafe && malformedSplinesSafe && singleFrameOk &&
            MathF.Abs(pMid[0].PositionMeters.X - 1.5f) < 0.02f &&
            MathF.Abs(pEnd[0].PositionMeters.X - 3.0f) < 0.02f &&
            MathF.Abs(Quaternion.Dot(pEnd[0].Rotation, expRot)) > 0.999f &&
            Vector3.Distance(pEnd[1].PositionMeters, Vector3.Zero) < 1e-5f,
            ok ? $"midX={pMid[0].PositionMeters.X:F3} endX={pEnd[0].PositionMeters.X:F3} malSafe={malformedSplinesSafe} single={singleFrameOk}" : "decode failed");
    }

    private static byte[] BuildBlock(int posQuant, int rotQuant, int sclQuant, byte posMask, byte rotMask, byte sclMask,
        int[] ctrlPosX, float minPosX, float maxPosX, float staticPosY, Quaternion[] ctrlQuats, float staticScaleX,
        byte[] knots, byte degree = 1)
    {
        return Encode(w =>
        {
            w.Write((byte)(posQuant | (rotQuant << 2) | (sclQuant << 6)));
            w.Write(posMask); w.Write(rotMask); w.Write(sclMask);

            // Position spline (X dynamic, optional Y static)
            w.Write((ushort)(ctrlPosX.Length - 1));
            w.Write(degree);
            w.Write(knots);
            while (w.BaseStream.Position % 4 != 0) w.Write((byte)0);
            w.Write(minPosX); w.Write(maxPosX);
            if ((posMask & 0x02) != 0) w.Write(staticPosY);
            foreach (int code in ctrlPosX) { if (posQuant == 0) w.Write((byte)code); else w.Write((ushort)code); }
            while (w.BaseStream.Position % 4 != 0) w.Write((byte)0);

            // Rotation (spline or static)
            int qAlign = rotQuant switch { 0 or 5 => 4, 2 => 2, _ => 1 };
            if ((rotMask & 0xF0) != 0)
            {
                w.Write((ushort)(ctrlQuats.Length - 1));
                w.Write(degree);
                w.Write(knots);
                while (w.BaseStream.Position % qAlign != 0) w.Write((byte)0);
                foreach (var q in ctrlQuats) WritePackedQuat(w, q, rotQuant);
                while (w.BaseStream.Position % 4 != 0) w.Write((byte)0);
            }
            else if (rotMask != 0)
            {
                while (w.BaseStream.Position % qAlign != 0) w.Write((byte)0);
                WritePackedQuat(w, ctrlQuats[0], rotQuant);
                while (w.BaseStream.Position % 4 != 0) w.Write((byte)0);
            }

            // Scale static (optional X)
            if ((sclMask & 0x01) != 0) w.Write(staticScaleX);
        });
    }

    private static void WritePackedQuat(BinaryWriter w, Quaternion q, int quant)
    {
        if (quant == 5) { w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W); return; }
        const float f = 0.7071067811865475f;
        float[] comps = [q.X, q.Y, q.Z, q.W];
        int shift = 0;
        for (int i = 1; i < 4; i++) if (MathF.Abs(comps[i]) > MathF.Abs(comps[shift])) shift = i;
        bool neg = comps[shift] < 0f;
        float[] rem = new float[3];
        for (int i = 0, j = 0; i < 4; i++) if (i != shift) rem[j++] = comps[i];
        if (quant == 1)
        {
            ulong c0 = (ulong)Math.Clamp((int)MathF.Round(rem[0] / f * 2047f + 2047f), 0, 4095);
            ulong c1 = (ulong)Math.Clamp((int)MathF.Round(rem[1] / f * 2047f + 2047f), 0, 4095);
            ulong c2 = (ulong)Math.Clamp((int)MathF.Round(rem[2] / f * 2047f + 2047f), 0, 4095);
            ulong v = c0 | (c1 << 12) | (c2 << 24) | ((ulong)shift << 36) | (neg ? 1UL << 38 : 0UL);
            for (int b = 0; b < 5; b++) w.Write((byte)((v >> (b * 8)) & 0xFF));
        }
        else if (quant == 0)
        {
            w.Write(0u);
        }
        else if (quant == 2)
        {
            ushort ux = (ushort)(Math.Clamp((int)MathF.Round(rem[0] / f * 16383f + 16383f), 0, 32767) | ((shift & 1) << 15));
            ushort uy = (ushort)(Math.Clamp((int)MathF.Round(rem[1] / f * 16383f + 16383f), 0, 32767) | (((shift >> 1) & 1) << 15));
            ushort uz = (ushort)(Math.Clamp((int)MathF.Round(rem[2] / f * 16383f + 16383f), 0, 32767) | (neg ? 0x8000 : 0));
            w.Write(ux); w.Write(uy); w.Write(uz);
        }
    }

    private static byte[] BuildHavok2012Packfile(int numFrames, int maxFramesPerBlock, byte[][] blockPayloads, byte blendHint = 0)
    {
        const int classesStart = 160, dataStart = 512;
        const int entries = 32, skeleton = 64, parents = 128, bones = 144, bone0Name = 160, bone1Name = 176;
        const int bindPoses = 192, clipName = 288, binding = 304, trackMap = 368, anim = 384, blkOffs = 528, splineData = 560;

        using var dataMs = new MemoryStream();
        var offsets = new int[blockPayloads.Length];
        for (int b = 0; b < blockPayloads.Length; b++)
        {
            offsets[b] = (int)dataMs.Position;
            dataMs.Write(blockPayloads[b]);
        }
        byte[] allData = dataMs.ToArray();
        int localStart = (splineData + allData.Length + 15) & ~15;

        List<(int Field, int Target)> ptrs =
        [
            (0, skeleton), (16, entries), (entries, clipName), (entries + 8, binding),
            (skeleton + 12, parents), (skeleton + 24, bones), (skeleton + 36, bindPoses),
            (bones, bone0Name), (bones + 8, bone1Name),
            (binding + 12, anim), (binding + 16, trackMap),
            (anim + 68, blkOffs), (anim + 116, splineData)
        ];
        List<(int Obj, int Cls)> types = [(0, 5), (skeleton, 37), (binding, 69), (anim, 101)];
        int virtualStart = localStart + ptrs.Count * 8;
        int end = virtualStart + types.Count * 12;
        byte[] bytes = new byte[dataStart + end];
        using var ms = new MemoryStream(bytes);
        using var w = new BinaryWriter(ms);

        WriteInts(0, 0x57e0e057, 0x10c0c010, 0, 9, 0x01000104, 2, 1, 0, 0, 5);
        WriteText(40, "hk_2012.2.0-r1");
        WriteText(64, "__classnames__");
        WriteInts(84, classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart);
        WriteText(112, "__data__");
        WriteInts(132, dataStart, localStart, virtualStart, virtualStart, end, end, end);
        WriteText(classesStart + 5, "AnimationPackageRoot");
        WriteText(classesStart + 37, "hkaSkeleton");
        WriteText(classesStart + 69, "hkaAnimationBinding");
        WriteText(classesStart + 101, "hkaSplineCompressedAnimation");

        for (int i = 0; i < ptrs.Count; i++) WriteInts(dataStart + localStart + i * 8, ptrs[i].Field, ptrs[i].Target);
        for (int i = 0; i < types.Count; i++) WriteInts(dataStart + virtualStart + i * 12, types[i].Obj, 0, types[i].Cls);

        WriteInts(dataStart + 20, 1);
        WriteInts(dataStart + skeleton + 16, 2, unchecked((int)0x80000002), 0, 2, unchecked((int)0x80000002), 0, 2, unchecked((int)0x80000002));
        WriteInts(dataStart + parents, 0x0000ffff);
        WriteText(dataStart + bone0Name, "Root");
        WriteText(dataStart + bone1Name, "Tip");
        WriteFloats(dataStart + bindPoses, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteFloats(dataStart + bindPoses + 48, 0, 60, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteText(dataStart + clipName, "TestSpline");
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(dataStart + trackMap), 0);
        WriteInts(dataStart + binding + 20, 1);
        bytes[dataStart + binding + 52] = blendHint;

        WriteInts(dataStart + anim + 8, 3);
        WriteFloats(dataStart + anim + 12, 1f);
        WriteInts(dataStart + anim + 16, 1, 0);
        WriteInts(dataStart + anim + 40, numFrames, blockPayloads.Length, maxFramesPerBlock, 4);
        WriteInts(dataStart + anim + 72, blockPayloads.Length);
        WriteInts(dataStart + anim + 120, allData.Length);
        for (int b = 0; b < offsets.Length; b++) WriteInts(dataStart + blkOffs + b * 4, offsets[b]);
        Array.Copy(allData, 0, bytes, dataStart + splineData, allData.Length);
        return bytes;

        void WriteInts(int off, params int[] vals) { ms.Position = off; foreach (int v in vals) w.Write(v); }
        void WriteFloats(int off, params float[] vals) { ms.Position = off; foreach (float v in vals) w.Write(v); }
        void WriteText(int off, string t) { ms.Position = off; w.Write(Encoding.ASCII.GetBytes(t + '\0')); }
    }

    private static byte[] Encode(Action<BinaryWriter> fn) { using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms); fn(bw); return ms.ToArray(); }
    private static void Compact(BinaryWriter w, int v)
    {
        int sign = v < 0 ? 128 : 0; v = Math.Abs(v);
        w.Write((byte)(sign | (v & 63) | (v > 63 ? 64 : 0)));
        for (v >>= 6; v > 0; v >>= 7) w.Write((byte)((v & 127) | (v > 127 ? 128 : 0)));
    }
}
