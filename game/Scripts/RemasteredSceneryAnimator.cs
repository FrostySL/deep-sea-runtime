using DeepSea.Packages;
using Godot;

namespace DeepSea.Game;

/// <summary>Advances purely visual Remastered skeletal scenery placements with deterministic phase offsets.</summary>
public sealed class RemasteredSceneryAnimator
{
    private sealed class Entry(Skeleton3D skeleton, HavokLocalClip clip, HavokLocalPose[] referencePose, float timeSeconds)
    {
        public Skeleton3D Skeleton { get; } = skeleton;
        public HavokLocalClip Clip { get; } = clip;
        public HavokLocalPose[] ReferencePose { get; } = referencePose;
        public HavokLocalPose[] Sampled { get; } = new HavokLocalPose[clip.BoneCount];
        public float TimeSeconds { get; set; } = timeSeconds;
    }

    private readonly List<Entry> _entries = [];

    public int AnimatedCount => _entries.Count;

    internal void Register(Skeleton3D skeleton, HavokLocalRig rig, HavokLocalClip clip, float initialPhaseSeconds)
    {
        var reference = new HavokLocalPose[rig.Bones.Count];
        for (int i = 0; i < reference.Length; i++)
            reference[i] = rig.Bones[i].ReferencePose;

        float phase = WrapTime(initialPhaseSeconds, clip.DurationSeconds);
        var entry = new Entry(skeleton, clip, reference, phase);
        ApplyPose(entry);
        _entries.Add(entry);
    }

    public void Advance(float delta)
    {
        if (!float.IsFinite(delta) || delta <= 0f || _entries.Count == 0)
            return;

        foreach (var entry in _entries)
        {
            if (!GodotObject.IsInstanceValid(entry.Skeleton))
                continue;
            float duration = entry.Clip.DurationSeconds;
            if (duration <= 1e-5f)
                continue;

            entry.TimeSeconds = WrapTime(entry.TimeSeconds + delta, duration);
            ApplyPose(entry);
        }
    }

    internal static float ComputeDeterministicPhaseSeconds(
        System.Numerics.Vector3 position, string actorName, float durationSeconds)
    {
        if (!float.IsFinite(durationSeconds) || durationSeconds <= 1e-5f)
            return 0f;

        uint hash = 2166136261u;
        hash = Mix(hash, (uint)MathF.Round(position.X * 10f));
        hash = Mix(hash, (uint)MathF.Round(position.Y * 10f));
        hash = Mix(hash, (uint)MathF.Round(position.Z * 10f));
        foreach (char ch in actorName)
            hash = Mix(hash, char.ToUpperInvariant(ch));
        return ((hash & 0xFFFFu) / 65536f) * durationSeconds;

        static uint Mix(uint h, uint value) => (h ^ value) * 16777619u;
    }

    internal static Aabb ComputeClipLocalAabb(
        HavokLocalClip clip, IReadOnlyList<HavokLocalBone> bones, Aabb baseMeshAabb)
    {
        int boneCount = bones.Count;
        if (clip.IsAdditive || boneCount == 0 || clip.FrameCount <= 0)
            return default;

        var restPos = new System.Numerics.Vector3[boneCount];
        var restRot = new System.Numerics.Quaternion[boneCount];
        var restScale = new System.Numerics.Vector3[boneCount];
        ComposeModelPoses(bones, null, restPos, restRot, restScale);

        int sampleCount = Math.Min(clip.FrameCount, 64);
        var sampled = new HavokLocalPose[boneCount];
        var modelPos = new System.Numerics.Vector3[boneCount];
        var modelRot = new System.Numerics.Quaternion[boneCount];
        var modelScale = new System.Numerics.Vector3[boneCount];
        var minPos = new System.Numerics.Vector3(float.PositiveInfinity);
        var maxPos = new System.Numerics.Vector3(float.NegativeInfinity);
        float maxTravelSq = 0f;

        for (int s = 0; s < sampleCount; s++)
        {
            float t = sampleCount > 1 ? clip.DurationSeconds * s / (sampleCount - 1) : 0f;
            clip.Sample(t, sampled);
            ComposeModelPoses(bones, sampled, modelPos, modelRot, modelScale);
            for (int b = 0; b < boneCount; b++)
            {
                minPos = System.Numerics.Vector3.Min(minPos, modelPos[b]);
                maxPos = System.Numerics.Vector3.Max(maxPos, modelPos[b]);
                float dSq = System.Numerics.Vector3.DistanceSquared(modelPos[b], restPos[b]);
                if (dSq > maxTravelSq) maxTravelSq = dSq;
            }
        }

        if (maxTravelSq <= 0.0625f || !float.IsFinite(minPos.X) || !float.IsFinite(maxPos.X))
            return default;

        float pad = baseMeshAabb.Size.Length() * 0.5f + 0.5f;
        var padVec = new Vector3(pad, pad, pad);
        var travelAabb = new Aabb(ToGodot(minPos) - padVec, ToGodot(maxPos - minPos) + padVec * 2f);
        return baseMeshAabb.HasVolume() ? baseMeshAabb.Merge(travelAabb) : travelAabb;
    }

    private static void ComposeModelPoses(
        IReadOnlyList<HavokLocalBone> bones,
        HavokLocalPose[]? overridePoses,
        System.Numerics.Vector3[] modelPos,
        System.Numerics.Quaternion[] modelRot,
        System.Numerics.Vector3[] modelScale)
    {
        for (int b = 0; b < bones.Count; b++)
        {
            var pose = overridePoses is not null ? overridePoses[b] : bones[b].ReferencePose;
            int parent = bones[b].ParentIndex;
            if (parent >= 0 && parent < b)
            {
                modelPos[b] = modelPos[parent] + System.Numerics.Vector3.Transform(pose.PositionMeters * modelScale[parent], modelRot[parent]);
                modelRot[b] = System.Numerics.Quaternion.Normalize(modelRot[parent] * pose.Rotation);
                modelScale[b] = modelScale[parent] * pose.Scale;
            }
            else
            {
                modelPos[b] = pose.PositionMeters;
                modelRot[b] = pose.Rotation;
                modelScale[b] = pose.Scale;
            }
        }
    }

    private static void ApplyPose(Entry entry)
    {
        if (entry.Clip.IsAdditive)
            entry.Clip.SampleAdditive(entry.TimeSeconds, entry.ReferencePose, entry.Sampled);
        else
            entry.Clip.Sample(entry.TimeSeconds, entry.Sampled);

        var skeleton = entry.Skeleton;
        for (int i = 0; i < entry.Sampled.Length; i++)
        {
            var p = entry.Sampled[i];
            skeleton.SetBonePosePosition(i, ToGodot(p.PositionMeters));
            skeleton.SetBonePoseRotation(i, new Quaternion(p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Rotation.W));
            skeleton.SetBonePoseScale(i, ToGodot(p.Scale));
        }
    }

    private static float WrapTime(float seconds, float duration)
    {
        if (!float.IsFinite(seconds) || duration <= 1e-5f) return 0f;
        float wrapped = seconds % duration;
        return wrapped < 0f ? wrapped + duration : wrapped;
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
