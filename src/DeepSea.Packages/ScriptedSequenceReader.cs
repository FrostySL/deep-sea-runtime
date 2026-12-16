using System.Numerics;

namespace DeepSea.Packages;

public sealed record ScriptedSequenceStep(
    string? AnimationName, float Rate, bool Loop, float WaitSeconds, string? TriggerEvent, bool HoldFinalPose);

public sealed record LevelActorMarker(
    int ActorExportRef, string ActorName, string ClassName, string Label, Vector3 Position, float YawRadians,
    string? AttachTag, string? Tag);

public static class ScriptedSequenceReader
{
    public static string? ReadStartingAnimation(UnrealPackage ownerPackage, PropertyBag properties)
    {
        if (properties.GetBool("bPlayOnStartup") ||
            !properties.TryGet("StartingPose", out var pose) ||
            pose is not { Kind: PropertyKind.Struct, StructName: "PoseData" })
            return null;

        try
        {
            var reader = new UnrealReader(pose.RawBytes);
            var fields = PropertyReader.ReadTaggedProperties(ownerPackage, ref reader);
            return reader.Remaining == 0 && ReadCleanName(fields, "PoseName") is null &&
                fields.GetInt("PoseRagdollState") == 0
                ? ReadCleanName(fields, "AnimationName")
                : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    public static IReadOnlyList<ScriptedSequenceStep> ReadSteps(UnrealPackage ownerPackage, PropertyBag properties)
    {
        if (properties.TryGet("ScriptedSequence", out var sequence) && sequence.Kind == PropertyKind.Array)
        {
            try
            {
                var steps = new List<ScriptedSequenceStep>();
                foreach (var group in ReadTaggedArray(ownerPackage, sequence))
                {
                    bool repeats = Repeats(ownerPackage, group);
                    if (group.TryGet("ScriptedAnimations", out var animations))
                    {
                        foreach (var animation in ReadTaggedArray(ownerPackage, animations))
                            AddStep(steps, animation, group, repeats);
                    }
                    else
                    {
                        AddStep(steps, group, group, repeats);
                    }
                }

                if (steps.Count > 0) return steps.AsReadOnly();
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentOutOfRangeException)
            {
                // A malformed sequence does not prevent loading the actor or its default clip.
            }
        }

        string? fallback = ReadCleanName(properties, "AnimSequence") ?? ReadCleanName(properties, "DefaultAnim");
        return fallback is null ? [] : Array.AsReadOnly(new[] { new ScriptedSequenceStep(fallback, 1f, false, 0f, null, false) });
    }

    public static bool HasStartupLoopGroup(UnrealPackage ownerPackage, PropertyBag properties)
    {
        if (!properties.GetBool("bPlayOnStartup") ||
            !properties.TryGet("ScriptedSequence", out var sequence) ||
            sequence.Kind != PropertyKind.Array)
            return false;

        try
        {
            var groups = ReadTaggedArray(ownerPackage, sequence);
            if (groups.Count == 0)
                return false;

            var first = groups[0];
            if (!GroupHasAnimation(ownerPackage, first))
                return false;

            if (first.GetBool("bLoop") || first.GetBool("Loop"))
                return true;

            if (first.TryGet("LoopCount", out var count) && count.Kind == PropertyKind.Struct &&
                string.Equals(count.StructName, "Range", StringComparison.OrdinalIgnoreCase))
            {
                var reader = WithEndGuard(count.RawBytes);
                var range = PropertyReader.ReadTaggedProperties(ownerPackage, ref reader);
                if (reader.Remaining == 1)
                {
                    float min = range.GetFloat("Min");
                    float max = range.GetFloat("Max", min);
                    // BioShock ScriptedSequenceGroup uses LoopCount (0, 0) for infinite looping.
                    if (min <= 0f && max <= 0f)
                        return true;
                }
            }

            return first.Contains("RunNext") && first.GetInt("RunNext", -1) == 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    public static string? ReadCleanName(PropertyBag props, string field)
    {
        string? name = props.GetString(field)?.Trim();
        return string.IsNullOrEmpty(name) || name.Equals("None", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    private static bool GroupHasAnimation(UnrealPackage owner, PropertyBag group)
    {
        if (group.TryGet("ScriptedAnimations", out var animations))
        {
            foreach (var animation in ReadTaggedArray(owner, animations))
            {
                if (ReadCleanName(animation, "Animation") is not null ||
                    ReadCleanName(animation, "AnimationName") is not null ||
                    ReadCleanName(animation, "AnimSequence") is not null)
                    return true;
            }
            return false;
        }

        return ReadCleanName(group, "Animation") is not null ||
               ReadCleanName(group, "AnimationName") is not null ||
               ReadCleanName(group, "AnimSequence") is not null;
    }

    private static void AddStep(List<ScriptedSequenceStep> steps, PropertyBag animation, PropertyBag group, bool repeats)
    {
        string? clip = ReadCleanName(animation, "Animation") ?? ReadCleanName(animation, "AnimationName") ??
            ReadCleanName(animation, "AnimSequence");
        float rate = animation.GetFloat("AnimationRate", animation.GetFloat("Rate",
            group.GetFloat("AnimationRate", group.GetFloat("Rate", 1f))));
        float wait = animation.GetFloat("WaitSeconds", group.GetFloat("WaitSeconds"));
        string? trigger = ReadCleanName(animation, "TriggerEvent") ?? ReadCleanName(group, "TriggerEvent");
        if (!float.IsFinite(rate)) rate = 1f;
        if (!float.IsFinite(wait) || wait < 0f) wait = 0f;
        if (clip is null && wait == 0f && trigger is null) return;

        bool loop = animation.GetBool("bLoop", animation.GetBool("Loop",
            group.GetBool("bLoop", group.GetBool("Loop", repeats))));
        bool hold = animation.GetBool("bHoldFinalPose", animation.GetBool("HoldFinalPose",
            group.GetBool("bHoldFinalPose", group.GetBool("HoldFinalPose"))));
        steps.Add(new(clip, rate, loop, wait, trigger, hold));
    }

    private static bool Repeats(UnrealPackage owner, PropertyBag group)
    {
        if (!group.TryGet("LoopCount", out var count) || count.Kind != PropertyKind.Struct ||
            !string.Equals(count.StructName, "Range", StringComparison.OrdinalIgnoreCase))
            return false;

        var reader = WithEndGuard(count.RawBytes);
        var range = PropertyReader.ReadTaggedProperties(owner, ref reader);
        if (reader.Remaining != 1)
            throw new InvalidDataException("Invalid scripted sequence loop range.");

        // The step exposes whether the authored range can request more than one play.
        return range.GetFloat("Max", range.GetFloat("Min")) > 1f;
    }

    private static IReadOnlyList<PropertyBag> ReadTaggedArray(UnrealPackage owner, PropertyValue array)
    {
        if (array.Kind != PropertyKind.Array)
            throw new InvalidDataException("Expected a scripted sequence array.");
        if (array.Value is IReadOnlyList<PropertyBag> decoded)
            return decoded;
        if (array.RawBytes.Length == 0)
            return [];

        // BioShock serializes both the sequence groups and their animation entries as
        // compact counts followed by None-terminated tagged property structs.
        var reader = WithEndGuard(array.RawBytes);
        int count = reader.ReadCompactIndex();
        if (count < 0 || count > (reader.Remaining - 1) / 5)
            throw new InvalidDataException("Invalid scripted sequence array count.");

        var entries = new List<PropertyBag>(count);
        for (int i = 0; i < count; i++)
            entries.Add(PropertyReader.ReadTaggedProperties(owner, ref reader));
        if (reader.Remaining != 1)
            throw new InvalidDataException("Invalid scripted sequence array length.");
        return entries;
    }

    private static UnrealReader WithEndGuard(byte[] bytes)
    {
        // The generic reader also stops at EOF. An incomplete compact index makes a missing
        // None tag fail even when the preceding property ends exactly at the declared boundary.
        var guarded = new byte[bytes.Length + 1];
        bytes.CopyTo(guarded, 0);
        guarded[^1] = 0x40;
        return new(guarded);
    }
}
