using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using DeepSea.Core;
using DeepSea.Packages;

namespace DeepSea.Tests;

internal static class NativeAnimationDecoderTests
{
    public static void RunUnit(Action<string, bool, string?> check)
    {
        CheckWaveletScaleTrailingPartial12BitAdditive(check);
        CheckInterleavedPartialTrack(check);
        CheckRigAndClipCaching(check);
        CheckNativeAnimationResolver(check);
    }

    public static void RunGameData(string originalRoot, Action<string, bool, string?> check)
    {
        // Rule of 3 Maps: verify 100% native clip decode across 0-Lighthouse, 1-Welcome, and 1-Medical.
        string[] maps = ["0-Lighthouse.bsm", "1-Welcome.bsm", "1-Medical.bsm"];
        foreach (string mapFile in maps)
        {
            string mapPath = Path.Combine(originalRoot, "Content", "Maps", mapFile);
            var pkg = new UnrealPackage(mapPath);
            var seenOuters = new HashSet<int>();
            int totalClips = 0, decodedClips = 0, failedClips = 0;
            string? firstFailure = null;
            foreach (var export in pkg.Exports)
            {
                if (pkg.GetClassName(export) != "SkeletalMesh" || !seenOuters.Add(export.Outer))
                    continue;
                if (HavokRootMotionReader.ReadLocalRig(pkg, export.Index, resolveRagdollPair: true) is not { } rig)
                    continue;
                foreach (var info in rig.Clips)
                {
                    totalClips++;
                    if (rig.TryReadClip(info.Name, out _))
                        decodedClips++;
                    else
                    {
                        failedClips++;
                        firstFailure ??= $"{pkg.GetFullName(export.Outer)}:{info.Name}";
                    }
                }
            }
            check($"native_anim_all_clips_decode_{Path.GetFileNameWithoutExtension(mapFile).ToLowerInvariant()}",
                totalClips > 0 && failedClips == 0,
                $"decoded={decodedClips}/{totalClips} failed={failedClips} first={firstFailure}");
        }

        // Verify key zero-cache bindings on 1-Welcome.bsm.
        var welcome = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", "1-Welcome.bsm"), decodeTextures: false);
        var babyJane = welcome.EnemySpawns.FirstOrDefault(e => e.Label.Equals("WelcomeBabyJaneCrawler0", StringComparison.OrdinalIgnoreCase));
        var babyJaneRig = babyJane?.MeshReference is { } bjSrc
            ? HavokRootMotionReader.ReadLocalRig(bjSrc.Package, bjSrc.Index, resolveRagdollPair: true)
            : null;
        var babyJaneRigAgain = babyJane?.MeshReference is { } bjSrc2
            ? HavokRootMotionReader.ReadLocalRig(bjSrc2.Package, bjSrc2.Index, resolveRagdollPair: true)
            : null;
        check("native_anim_welcome_bathysphere_splicer_and_rig_cache",
            babyJane is { MeshReference: { } bjMeshRef } &&
            babyJaneRig is not null &&
            ReferenceEquals(babyJaneRig, babyJaneRigAgain) &&
            babyJaneRig.TryReadClip("CS_CharlieDeathKiller", out var killerClip) &&
            babyJaneRig.TryReadClip("CS_CharlieDeathKiller", out var killerClipAgain) &&
            ReferenceEquals(killerClip, killerClipAgain) &&
            babyJaneRig.TryReadClip("ShockedLOOP", out _) &&
            babyJaneRig.TryReadClip("PI_Fire", out var piFire) && piFire.IsAdditive &&
            SecurityBotSocket.Read(bjMeshRef.Package, bjMeshRef.Index).Count > 0, null);

        var charlie = welcome.PlacedSkeletalInstances.FirstOrDefault(s =>
            (s.Label ?? s.ActorName).Equals("WelcomeToastyCharlie0", StringComparison.OrdinalIgnoreCase));
        var charlieRig = charlie?.MeshReference is { } chSrc
            ? HavokRootMotionReader.ReadLocalRig(chSrc.Package, chSrc.Index, resolveRagdollPair: true)
            : null;
        check("native_anim_welcome_charlie_victim_and_gatherer_and_tunnel_collapse",
            charlieRig is not null && charlieRig.TryReadClip("CS_CharlieDeathVictim", out _) &&
            welcome.PlacedSkeletalInstances.Any(s =>
                (s.Label ?? s.ActorName).Equals("RailingGatherer", StringComparison.OrdinalIgnoreCase) &&
                s.MeshReference is { } gSrc &&
                HavokRootMotionReader.ReadLocalRig(gSrc.Package, gSrc.Index, resolveRagdollPair: true) is { } gRig &&
                gRig.TryReadClip("GA_RailingSequence", out _)) &&
            welcome.PlacedSkeletalInstances.Any(s =>
                s.ClassName.Equals("Wel_TunnelCollapse", StringComparison.OrdinalIgnoreCase) &&
                s.MeshReference is { } tcSrc &&
                HavokRootMotionReader.ReadLocalRig(tcSrc.Package, tcSrc.Index, resolveRagdollPair: true) is { } tcRig &&
                tcRig.TryReadClip("TunnelCollapse_Col", out _)), null);

        check("native_anim_welcome_spawned_ai_visuals_and_doors_and_hands",
            welcome.SpawnedAiVisuals.ContainsKey("ShockAIClasses.SpawnedMeleeThug") &&
            welcome.SpawnedAiVisuals.ContainsKey("ShockAIClasses.SpawnedCeilingCrawler") &&
            welcome.SpawnedAiVisuals.ContainsKey("ShockAIClasses.SpawnedBouncer") &&
            welcome.Doors.Count(d => d.MeshReference is { } dSrc &&
                HavokRootMotionReader.ReadLocalRig(dSrc.Package, dSrc.Index, resolveRagdollPair: true) is { } dRig &&
                NativeAnimationResolver.ResolveDoorClips(dRig.Clips, d.OpenAnimationName, d.CloseAnimationName).OpenClip is not null) >= 10 &&
            welcome.NativePlayerHands is { } hands &&
            NativeAnimationResolver.ResolveWeaponClip(hands.Rig.Clips, ActiveWeaponKind.Wrench, WeaponAnimIntent.Attack) is { Name: "Swing_A_Wrench" } &&
            hands.Rig.TryReadClip("Swing_A_Wrench", out _) &&
            hands.Rig.TryReadClip("FidgetPistol", out _) &&
            hands.Sockets.ContainsKey("Wrench") && hands.Sockets.ContainsKey("Pistol"), null);

        // Verify 1-Medical.bsm also loads native player hands without needing scripted hand cutscenes.
        var medical = BsmLevelLoader.LoadMap(Path.Combine(originalRoot, "Content", "Maps", "1-Medical.bsm"), decodeTextures: false);
        check("native_anim_medical_player_hands_and_doors",
            medical.NativePlayerHands is { } medHands &&
            medHands.Rig.TryReadClip("FidgetWrench", out _) &&
            medical.Doors.Any(d => d.MeshReference is { } dSrc &&
                HavokRootMotionReader.ReadLocalRig(dSrc.Package, dSrc.Index, resolveRagdollPair: true) is { } dRig &&
                NativeAnimationResolver.ResolveDoorClips(dRig.Clips, d.OpenAnimationName, d.CloseAnimationName).OpenClip is not null), null);
    }

    private static void CheckWaveletScaleTrailingPartial12BitAdditive(Action<string, bool, string?> check)
    {
        // 1) Dynamic non-uniform scale (bits 15=X, 14=Y, 13=Z -> Godot X, Z, Y) + 2-byte final-block trailing padding.
        byte[] scalePack = BuildWaveletPackfile(
            boneCount: 2, trackCount: 2, blendHint: 0, width: 8, maxWidth: 8,
            // Track 0 -> bone 0: identity T/R, dynamic S_X (bit 15) and S_Z (bit 13), constant S_Y (mode=0)
            // mode bits: T=2 (0b10), R=2 (0b1000), S=0 (0b000000) -> 0x000A | (1<<15) | (1<<13) = 0xA00A
            track0Mask: 0xA00A,
            staticFloats: [3.0f], // S_Y constant = 3.0 -> Godot Z = 3.0
            channels: [(Offset: -0.5f, Scale: 256f, Codes: [2, 0]), (Offset: -0.5f, Scale: 256f, Codes: [5, 0])],
            trailingFinalBytes: 2, trailingIntermediateBytes: 0);
        var scaleRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(scalePack);
        var poses = new HavokLocalPose[2];
        HavokLocalClip? scaleClip = null;
        bool scaleOk = scaleRig is not null && scaleRig.TryReadClip("TestClip", out scaleClip) && !scaleClip.IsAdditive;
        if (scaleOk && scaleClip is not null) scaleClip.Sample(0f, poses);
        // Channel 0 = S_X = 2.0 (Godot X), Channel 1 = S_Z = 5.0 (Godot Y), Static = S_Y = 3.0 (Godot Z).
        check("native_wavelet_dynamic_scale_bit_order_and_final_block_padding",
            scaleOk && Vector3.Distance(poses[0].Scale, new Vector3(2f, 5f, 3f)) < 1e-3f &&
            scaleRig!.Clips.Count == 1 && scaleRig.Clips[0].Group == "TestGroup",
            scaleOk ? $"scale={poses[0].Scale}" : "decode failed");

        // 2) Reject >3 trailing bytes on final block and reject 1 trailing byte on an intermediate block.
        byte[] badFinalPad = BuildWaveletPackfile(
            boneCount: 2, trackCount: 2, blendHint: 0, width: 8, maxWidth: 8,
            track0Mask: 0xA00A, staticFloats: [3.0f],
            channels: [(Offset: -0.5f, Scale: 256f, Codes: [2, 0]), (Offset: -0.5f, Scale: 256f, Codes: [5, 0])],
            trailingFinalBytes: 4, trailingIntermediateBytes: 0);
        byte[] badMidPad = BuildWaveletPackfile(
            boneCount: 2, trackCount: 2, blendHint: 0, width: 8, maxWidth: 8,
            track0Mask: 0xA00A, staticFloats: [3.0f],
            channels: [(Offset: -0.5f, Scale: 256f, Codes: [2, 0]), (Offset: -0.5f, Scale: 256f, Codes: [5, 0])],
            trailingFinalBytes: 0, trailingIntermediateBytes: 1, twoBlocks: true);
        check("native_wavelet_rejects_excess_or_intermediate_trailing_padding",
            HavokRootMotionReader.ReadLocalRigFromHkxBytes(badFinalPad) is { } r1 && !r1.TryReadClip("TestClip", out _) &&
            HavokRootMotionReader.ReadLocalRigFromHkxBytes(badMidPad) is { } r2 && !r2.TryReadClip("TestClip", out _), null);

        // 3) Partial track (trackCount=1 < boneCount=2): unmapped bone 1 keeps rig reference pose (0, 0, 0.6m)!
        byte[] partialPack = BuildWaveletPackfile(
            boneCount: 2, trackCount: 1, blendHint: 0, width: 8, maxWidth: 8,
            track0Mask: 0x0128, // dynamic T_X (bit 8), constant T_Y/T_Z, identity R/S
            staticFloats: [0f, 0f],
            channels: [(Offset: -0.5f, Scale: 256f, Codes: [100, 0])],
            trailingFinalBytes: 0, trailingIntermediateBytes: 0);
        var partialRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(partialPack);
        HavokLocalClip? partialClip = null;
        bool partialOk = partialRig is not null && partialRig.TryReadClip("TestClip", out partialClip);
        if (partialOk && partialClip is not null) partialClip.Sample(0f, poses);
        check("native_wavelet_partial_track_preserves_unmapped_reference_pose",
            partialOk && Vector3.Distance(poses[0].PositionMeters, new Vector3(1f, 0f, 0f)) < 1e-3f &&
            Vector3.Distance(poses[1].PositionMeters, new Vector3(0f, 0f, 0.6f)) < 1e-5f,
            partialOk ? $"b0={poses[0].PositionMeters} b1={poses[1].PositionMeters}" : "decode failed");

        // 4) 12-bit quantized wavelet coefficients (LSB-first 2-codes-in-3-bytes packing).
        byte[] pack12 = BuildWaveletPackfile(
            boneCount: 2, trackCount: 1, blendHint: 0, width: 12, maxWidth: 12,
            track0Mask: 0x0128,
            staticFloats: [0f, 0f],
            channels: [(Offset: -0.5f, Scale: 4096f, Codes: [1200, 200])], // avg=1200, detail=200 -> frame0=1100, frame1=1300
            trailingFinalBytes: 1, trailingIntermediateBytes: 0);
        var rig12 = HavokRootMotionReader.ReadLocalRigFromHkxBytes(pack12);
        HavokLocalClip? clip12 = null;
        bool ok12 = rig12 is not null && rig12.TryReadClip("TestClip", out clip12);
        var p0 = new HavokLocalPose[2];
        var p1 = new HavokLocalPose[2];
        if (ok12 && clip12 is not null) { clip12.Sample(0f, p0); clip12.Sample(clip12.DurationSeconds, p1); }
        // Inverse 5/3 lifting for 2 samples (even=avg - detail*0.5, odd=even + detail):
        // avg=1200, detail=200 -> even = 1200 - (200+200)*0.25 = 1100; odd = 200 + (1100+1100)*0.5 = 1300 (in UE cm -> 11m, 13m).
        check("native_wavelet_12bit_lsb_packing_decodes_exact_samples",
            ok12 && MathF.Abs(p0[0].PositionMeters.X - 11f) < 1e-2f &&
            MathF.Abs(p1[0].PositionMeters.X - 13f) < 1e-2f,
            ok12 ? $"f0={p0[0].PositionMeters.X:F3} f1={p1[0].PositionMeters.X:F3}" : "decode failed");

        // 5) Additive clip (BlendHint == 1): unmapped bone 1 gets identity delta and SampleAdditive composes onto base!
        byte[] additivePack = BuildWaveletPackfile(
            boneCount: 2, trackCount: 1, blendHint: 1, width: 8, maxWidth: 8,
            track0Mask: 0x0128,
            staticFloats: [0f, 0f],
            channels: [(Offset: -0.5f, Scale: 256f, Codes: [50, 0])], // +0.5m delta on bone 0 X
            trailingFinalBytes: 0, trailingIntermediateBytes: 0);
        var addRig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(additivePack);
        HavokLocalClip? addClip = null;
        bool addOk = addRig is not null && addRig.TryReadClip("TestClip", out addClip) && addClip.IsAdditive;
        var basePoses = new[]
        {
            new HavokLocalPose(new Vector3(1f, 2f, 3f), Quaternion.Identity, Vector3.One),
            new HavokLocalPose(new Vector3(0f, 0f, 0.6f), Quaternion.Identity, Vector3.One)
        };
        var composed = new HavokLocalPose[2];
        if (addOk && addClip is not null) addClip.SampleAdditive(0f, basePoses, composed);
        check("native_wavelet_additive_clip_composes_over_base_pose",
            addOk && Vector3.Distance(composed[0].PositionMeters, new Vector3(1.5f, 2f, 3f)) < 1e-3f &&
            Vector3.Distance(composed[1].PositionMeters, new Vector3(0f, 0f, 0.6f)) < 1e-5f,
            addOk ? $"c0={composed[0].PositionMeters} c1={composed[1].PositionMeters}" : "decode failed");
    }

    private static void CheckInterleavedPartialTrack(Action<string, bool, string?> check)
    {
        byte[] bytes = BuildInterleavedPackfile(boneCount: 2, trackCount: 1, mappedBone: 0, txCm: 150f);
        var rig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(bytes);
        var poses = new HavokLocalPose[2];
        HavokLocalClip? clip = null;
        bool ok = rig is not null && rig.TryReadClip("InterClip", out clip) && clip.FrameCount == 2;
        if (ok && clip is not null) clip.Sample(0f, poses);
        check("native_interleaved_partial_track_preserves_unmapped_reference_pose",
            ok && Vector3.Distance(poses[0].PositionMeters, new Vector3(1.5f, 0f, 0f)) < 1e-4f &&
            Vector3.Distance(poses[1].PositionMeters, new Vector3(0f, 0f, 0.6f)) < 1e-5f, null);
    }

    private static void CheckRigAndClipCaching(Action<string, bool, string?> check)
    {
        byte[] pack = BuildInterleavedPackfile(boneCount: 2, trackCount: 1, mappedBone: 0, txCm: 100f);
        var rig = HavokRootMotionReader.ReadLocalRigFromHkxBytes(pack);
        bool sameClip = rig is not null &&
            rig.TryReadClip("InterClip", out var c1) &&
            rig.TryReadClip("interclip", out var c2) &&
            ReferenceEquals(c1, c2);
        check("native_rig_caches_decoded_clips_case_insensitively", sameClip, null);
    }

    private static void CheckNativeAnimationResolver(Action<string, bool, string?> check)
    {
        HavokClipInfo[] splicerClips =
        [
            new("ME_Fidget_A_idle", "Melee", 3.33f, false),
            new("ME_runFWD_A_agg", "Melee", 0.67f, false),
            new("CR_fidget_A_agg", "Ceiling", 2.50f, false),
            new("CR_runFWD_agg", "Ceiling", 0.53f, false),
            new("PI_Fidget_A_idle", "Pistol", 3.33f, false),
            new("ShockedLOOP", "Default", 2.00f, false),
            new("Death_StumbleBWD", "Default", 1.30f, false),
            new("PI_Fire", "Pistol", 0.25f, true)
        ];
        check("native_resolver_selects_splicer_group_by_pawn_class",
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Idle, "SpawnedCeilingCrawler")?.Name == "CR_fidget_A_agg" &&
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Chase, "SpawnedCeilingCrawler")?.Name == "CR_runFWD_agg" &&
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Idle, "SpawnedMeleeThug")?.Name == "ME_Fidget_A_idle" &&
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Idle, "SpawnedRangedAggressorPistol")?.Name == "PI_Fidget_A_idle" &&
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Shocked)?.Name == "ShockedLOOP" &&
            NativeAnimationResolver.ResolveEnemyClip(splicerClips, EnemyArchetype.Splicer, EnemyAnimIntent.Death)?.Name == "Death_StumbleBWD", null);

        HavokClipInfo[] handClips =
        [
            new("FidgetWrench", "Wrench", 3.67f, false),
            new("Swing_A_Wrench", "Wrench", 0.67f, false),
            new("EquipWrench", "Wrench", 0.23f, false),
            new("UnEquipWrench", "Wrench", 0.53f, false),
            new("FidgetPistol", "Pistol", 3.67f, false),
            new("FireSinglePistol", "Pistol", 0.23f, false),
            new("FastReloadPistol", "Pistol", 1.80f, false),
            new("ElectrokineticBolt_Fidget", "Default", 3.00f, false),
            new("ElectrokineticBolt_Fire", "Default", 0.27f, false),
            new("Generic_UnEquip", "Default", 0.50f, false)
        ];
        check("native_resolver_selects_weapon_and_plasmid_hand_clips",
            NativeAnimationResolver.ResolveWeaponClip(handClips, ActiveWeaponKind.Wrench, WeaponAnimIntent.Attack)?.Name == "Swing_A_Wrench" &&
            NativeAnimationResolver.ResolveWeaponClip(handClips, ActiveWeaponKind.Pistol, WeaponAnimIntent.Reload)?.Name == "FastReloadPistol" &&
            NativeAnimationResolver.ResolvePlasmidClip(handClips, "Electro Bolt", PlasmidAnimIntent.Idle)?.Name == "ElectrokineticBolt_Fidget" &&
            NativeAnimationResolver.ResolvePlasmidClip(handClips, "Electro Bolt", PlasmidAnimIntent.Cast)?.Name == "ElectrokineticBolt_Fire" &&
            NativeAnimationResolver.ResolvePlasmidClip(handClips, "Electro Bolt", PlasmidAnimIntent.Holster)?.Name == "Generic_UnEquip", null);

        HavokClipInfo[] doorClips =
        [
            new("Med_DoorCLOSE", "Default", 1.02f, false),
            new("Med_DoorOPEN", "Default", 1.02f, false),
            new("Med_DoorSTUCK", "Default", 0.53f, false)
        ];
        var (open, close) = NativeAnimationResolver.ResolveDoorClips(doorClips, "Med_DoorOPEN", "Med_DoorCLOSE");
        check("native_resolver_selects_door_open_and_close_clips",
            open?.Name == "Med_DoorOPEN" && close?.Name == "Med_DoorCLOSE", null);
    }

    private static byte[] BuildWaveletPackfile(
        int boneCount, int trackCount, byte blendHint, int width, int maxWidth,
        ushort track0Mask, float[] staticFloats,
        (float Offset, float Scale, int[] Codes)[] channels,
        int trailingFinalBytes, int trailingIntermediateBytes, bool twoBlocks = false)
    {
        const int dataStart = 512;
        const int classesStart = 160;
        const int entries = 32, binding = 64, skeleton = 96, parents = 128, bonePtrs = 144, boneNodes = 160;
        const int bone0Name = 176, bone1Name = 192, bindPoses = 208, clipName = 320, groupName = 336, trackMap = 352;
        const int anim = 368, buf = 480;

        int blocks = twoBlocks ? 2 : 1;
        int frames = twoBlocks ? 4 : 2;
        const int blockSize = 2;
        int chCount = channels.Length;

        using var payloadMs = new MemoryStream();
        using var pw = new BinaryWriter(payloadMs);
        // Layout inside wavelet buffer: masks, staticFloats, offsets, scales, widths, starts, compressed payload.
        int masksOff = 0;
        pw.Write(track0Mask);
        if (trackCount > 1) pw.Write((ushort)0x002A); // Identity T/R/S
        while (payloadMs.Position % 4 != 0) pw.Write((byte)0);

        int staticOff = (int)payloadMs.Position;
        foreach (float f in staticFloats) pw.Write(f);

        int offsetsOff = (int)payloadMs.Position;
        foreach (var ch in channels) pw.Write(ch.Offset);

        int scalesOff = (int)payloadMs.Position;
        foreach (var ch in channels) pw.Write(ch.Scale);

        int widthsOff = (int)payloadMs.Position;
        for (int i = 0; i < chCount; i++) pw.Write((byte)width);
        while (payloadMs.Position % 4 != 0) pw.Write((byte)0);

        int startsOff = (int)payloadMs.Position;
        for (int b = 0; b < blocks; b++) pw.Write(0);

        int compStart = (int)payloadMs.Position;
        int[] blockStarts = new int[blocks];
        for (int b = 0; b < blocks; b++)
        {
            blockStarts[b] = (int)payloadMs.Position - compStart;
            foreach (var ch in channels)
            {
                pw.Write((byte)0); // zeroMask = 0 (all 2 coeffs present)
                if (width == 8)
                {
                    pw.Write((byte)ch.Codes[0]);
                    pw.Write((byte)ch.Codes[1]);
                }
                else if (width == 12)
                {
                    int c0 = ch.Codes[0] & 0xFFF;
                    int c1 = ch.Codes[1] & 0xFFF;
                    pw.Write((byte)(c0 & 0xFF));
                    pw.Write((byte)(((c0 >> 8) & 0x0F) | ((c1 & 0x0F) << 4)));
                    pw.Write((byte)((c1 >> 4) & 0xFF));
                }
                else
                {
                    pw.Write((ushort)ch.Codes[0]);
                    pw.Write((ushort)ch.Codes[1]);
                }
            }
            int pad = b + 1 == blocks ? trailingFinalBytes : trailingIntermediateBytes;
            for (int p = 0; p < pad; p++) pw.Write((byte)0);
        }
        int compLength = (int)payloadMs.Position - compStart;
        byte[] waveletBuf = payloadMs.ToArray();
        for (int b = 0; b < blocks; b++)
            BinaryPrimitives.WriteInt32LittleEndian(waveletBuf.AsSpan(startsOff + b * 4), blockStarts[b]);

        int localStart = (buf + waveletBuf.Length + 15) & ~15;
        List<(int Field, int Target)> ptrs =
        [
            (16, entries), (entries, clipName), (entries + 4, groupName), (entries + 8, binding),
            (skeleton + 4, parents), (skeleton + 12, bonePtrs), (skeleton + 20, bindPoses),
            (bonePtrs, boneNodes), (bonePtrs + 4, boneNodes + 4),
            (boneNodes, bone0Name), (boneNodes + 4, bone1Name),
            (binding, anim), (binding + 4, trackMap), (anim + 84, buf)
        ];
        List<(int Obj, int Cls)> types = [(0, 5), (skeleton, 37), (binding, 69), (anim, 101)];
        int virtualStart = localStart + ptrs.Count * 8;
        int end = virtualStart + types.Count * 12;
        byte[] bytes = new byte[dataStart + end];
        using var ms = new MemoryStream(bytes);
        using var w = new BinaryWriter(ms);

        WriteInts(0, 0x57e0e057, 0x10c0c010, 0, 4, 0x01000104, 2, 1, 0, 0, 5);
        WriteText(40, "Havok-4.1.0-r1");
        WriteText(64, "__classnames__");
        WriteInts(84, classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart);
        WriteText(112, "__data__");
        WriteInts(132, dataStart, localStart, virtualStart, virtualStart, end, end, end);
        WriteText(classesStart + 5, "ap4AnimationPackageRoot");
        WriteText(classesStart + 37, "hkSkeleton");
        WriteText(classesStart + 69, "hkAnimationBinding");
        WriteText(classesStart + 101, "hkWaveletSkeletalAnimation");

        for (int i = 0; i < ptrs.Count; i++) WriteInts(dataStart + localStart + i * 8, ptrs[i].Field, ptrs[i].Target);
        for (int i = 0; i < types.Count; i++) WriteInts(dataStart + virtualStart + i * 12, types[i].Obj, 0, types[i].Cls);

        WriteInts(dataStart + 20, 1);
        WriteInts(dataStart + skeleton + 8, boneCount, 0, boneCount, 0, boneCount);
        WriteInts(dataStart + parents, 0x0000ffff);
        WriteText(dataStart + bone0Name, "Root");
        WriteText(dataStart + bone1Name, "Tip");
        WriteFloats(dataStart + bindPoses, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteFloats(dataStart + bindPoses + 48, 0, 60, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteText(dataStart + clipName, "TestClip");
        WriteText(dataStart + groupName, "TestGroup");
        WriteInts(dataStart + trackMap, 0x00010000); // track 0 -> bone 0, track 1 -> bone 1
        WriteInts(dataStart + binding + 8, trackCount);
        bytes[dataStart + binding + 12] = blendHint;

        WriteFloats(dataStart + anim + 12, 1f);
        WriteInts(dataStart + anim + 16, trackCount);
        WriteInts(dataStart + anim + 32, frames, blockSize, maxWidth, chCount,
            offsetsOff, scalesOff, widthsOff, masksOff, staticOff, startsOff, blocks, compStart, compLength, 0, waveletBuf.Length);
        Array.Copy(waveletBuf, 0, bytes, dataStart + buf, waveletBuf.Length);
        return bytes;

        void WriteInts(int offset, params int[] values)
        {
            ms.Position = offset;
            foreach (int v in values) w.Write(v);
        }
        void WriteFloats(int offset, params float[] values)
        {
            ms.Position = offset;
            foreach (float v in values) w.Write(v);
        }
        void WriteText(int offset, string text)
        {
            ms.Position = offset;
            w.Write(Encoding.ASCII.GetBytes(text + '\0'));
        }
    }

    private static byte[] BuildInterleavedPackfile(int boneCount, int trackCount, short mappedBone, float txCm)
    {
        const int dataStart = 512, classesStart = 160;
        const int entries = 32, binding = 64, skeleton = 96, parents = 128, bonePtrs = 144, boneNodes = 160;
        const int bone0Name = 176, bone1Name = 192, bindPoses = 208, clipName = 320, trackMap = 352;
        const int anim = 368, transforms = 416;
        const int frames = 2;
        int samples = frames * trackCount;
        int localStart = (transforms + samples * 48 + 15) & ~15;

        List<(int Field, int Target)> ptrs =
        [
            (16, entries), (entries, clipName), (entries + 8, binding),
            (skeleton + 4, parents), (skeleton + 12, bonePtrs), (skeleton + 20, bindPoses),
            (bonePtrs, boneNodes), (bonePtrs + 4, boneNodes + 4),
            (boneNodes, bone0Name), (boneNodes + 4, bone1Name),
            (binding, anim), (binding + 4, trackMap), (anim + 32, transforms)
        ];
        List<(int Obj, int Cls)> types = [(0, 5), (skeleton, 37), (binding, 69), (anim, 101)];
        int virtualStart = localStart + ptrs.Count * 8;
        int end = virtualStart + types.Count * 12;
        byte[] bytes = new byte[dataStart + end];
        using var ms = new MemoryStream(bytes);
        using var w = new BinaryWriter(ms);

        WriteInts(0, 0x57e0e057, 0x10c0c010, 0, 4, 0x01000104, 2, 1, 0, 0, 5);
        WriteText(40, "Havok-4.1.0-r1");
        WriteText(64, "__classnames__");
        WriteInts(84, classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart, dataStart - classesStart);
        WriteText(112, "__data__");
        WriteInts(132, dataStart, localStart, virtualStart, virtualStart, end, end, end);
        WriteText(classesStart + 5, "ap4AnimationPackageRoot");
        WriteText(classesStart + 37, "hkSkeleton");
        WriteText(classesStart + 69, "hkAnimationBinding");
        WriteText(classesStart + 101, "hkInterleavedSkeletalAnimation");

        for (int i = 0; i < ptrs.Count; i++) WriteInts(dataStart + localStart + i * 8, ptrs[i].Field, ptrs[i].Target);
        for (int i = 0; i < types.Count; i++) WriteInts(dataStart + virtualStart + i * 12, types[i].Obj, 0, types[i].Cls);

        WriteInts(dataStart + 20, 1);
        WriteInts(dataStart + skeleton + 8, boneCount, 0, boneCount, 0, boneCount);
        WriteInts(dataStart + parents, 0x0000ffff);
        WriteText(dataStart + bone0Name, "Root");
        WriteText(dataStart + bone1Name, "Tip");
        WriteFloats(dataStart + bindPoses, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteFloats(dataStart + bindPoses + 48, 0, 60, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        WriteText(dataStart + clipName, "InterClip");
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(dataStart + trackMap), mappedBone);
        WriteInts(dataStart + binding + 8, trackCount);

        WriteFloats(dataStart + anim + 12, 1f);
        WriteInts(dataStart + anim + 16, trackCount, 0);
        WriteInts(dataStart + anim + 36, samples);
        for (int f = 0; f < frames; f++)
            WriteFloats(dataStart + transforms + f * 48, txCm, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0);
        return bytes;

        void WriteInts(int offset, params int[] values)
        {
            ms.Position = offset;
            foreach (int v in values) w.Write(v);
        }
        void WriteFloats(int offset, params float[] values)
        {
            ms.Position = offset;
            foreach (float v in values) w.Write(v);
        }
        void WriteText(int offset, string text)
        {
            ms.Position = offset;
            w.Write(Encoding.ASCII.GetBytes(text + '\0'));
        }
    }
}
