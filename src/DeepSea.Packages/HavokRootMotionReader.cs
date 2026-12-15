using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;

namespace DeepSea.Packages;

public sealed record RootMotionSample(float TimeSeconds, Vector3 PositionMeters, float YawRadians);

public sealed record SkeletonBonePose(
    string Name,
    int ParentIndex,
    Vector3 ModelPositionMeters,
    Quaternion ModelRotation);

public sealed record HavokSkeleton(
    string PackageKey,
    string WrapperName,
    IReadOnlyList<SkeletonBonePose> Bones)
{
    public bool TryGetBone(string boneName, [NotNullWhen(true)] out SkeletonBonePose? bone)
    {
        bone = null;
        if (string.IsNullOrWhiteSpace(boneName))
            return false;

        string trimmed = boneName.Trim();
        string stripped = trimmed.StartsWith("SOCKET_", StringComparison.OrdinalIgnoreCase)
            ? trimmed["SOCKET_".Length..]
            : trimmed;

        foreach (SkeletonBonePose candidate in Bones)
        {
            if (candidate.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                candidate.Name.Equals(stripped, StringComparison.OrdinalIgnoreCase))
            {
                bone = candidate;
                return true;
            }
        }

        foreach (SkeletonBonePose candidate in Bones)
        {
            if (candidate.Name.Contains(stripped, StringComparison.OrdinalIgnoreCase))
            {
                bone = candidate;
                return true;
            }
        }

        return false;
    }
}

public sealed record RootMotionClip(
    string ClipName,
    string SourcePackage,
    float DurationSeconds,
    Vector3 UpAxis,
    Vector3 ForwardAxis,
    IReadOnlyList<RootMotionSample> Samples)
{
    public Vector3 NetDisplacementMeters =>
        Samples.Count == 0 ? Vector3.Zero : Samples[^1].PositionMeters - Samples[0].PositionMeters;

    /// <summary>Largest absolute Y displacement from the first sample, in Godot meters.</summary>
    public float MaxVerticalDisplacementMeters
    {
        get
        {
            if (Samples.Count == 0)
                return 0f;

            float origin = Samples[0].PositionMeters.Y;
            float maximum = 0f;
            foreach (RootMotionSample sample in Samples)
                maximum = MathF.Max(maximum, MathF.Abs(sample.PositionMeters.Y - origin));
            return maximum;
        }
    }

    public float NetYawRadians => Samples.Count == 0 ? 0f : Samples[^1].YawRadians - Samples[0].YawRadians;
}

public sealed partial class RootMotionLibrary
{
    private readonly Dictionary<string, RootMotionClip> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HavokSkeleton> _skeletons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float?> _animationDurations = new(StringComparer.OrdinalIgnoreCase);

    internal RootMotionLibrary() { }

    public IReadOnlyCollection<RootMotionClip> Clips => _clips.Values;

    public IReadOnlyCollection<HavokSkeleton> Skeletons => _skeletons.Values;

    public bool TryGetClip(string clipName, [NotNullWhen(true)] out RootMotionClip? clip) =>
        _clips.TryGetValue(clipName, out clip);

    public float? GetAnimationDuration(string clipName) => _animationDurations.GetValueOrDefault(clipName);

    internal void AddAnimationDuration(string clipName, float duration)
    {
        if (float.IsFinite(duration) && duration > 0 &&
            !_animationDurations.TryAdd(clipName, duration) && _animationDurations[clipName] != duration)
            _animationDurations[clipName] = null;
    }

    public bool TryGetSkeleton(string? meshOrPackageHint, [NotNullWhen(true)] out HavokSkeleton? skeleton)
    {
        skeleton = null;
        if (string.IsNullOrWhiteSpace(meshOrPackageHint))
            return false;

        string trimmed = meshOrPackageHint.Trim();
        if (_skeletons.TryGetValue(trimmed, out skeleton))
            return true;

        int dot = trimmed.IndexOf('.');
        if (dot > 0 && _skeletons.TryGetValue(trimmed[..dot], out skeleton))
            return true;

        int lastDot = trimmed.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < trimmed.Length && _skeletons.TryGetValue(trimmed[(lastDot + 1)..], out skeleton))
            return true;

        return false;
    }

    public static RootMotionLibrary ReadFromPackage(UnrealPackage package) =>
        HavokRootMotionReader.ReadFromPackage(package);

    public static RootMotionLibrary ReadFromHkxBytes(ReadOnlySpan<byte> hkxBytes, string sourceName) =>
        HavokRootMotionReader.ReadFromHkxBytes(hkxBytes, sourceName);

    // A package can repeat a named clip across wrappers. Keep the first successfully read clip.
    internal void Add(RootMotionClip clip) => _clips.TryAdd(clip.ClipName, clip);

    internal void AddSkeleton(HavokSkeleton skeleton)
    {
        if (!string.IsNullOrWhiteSpace(skeleton.PackageKey))
            _skeletons.TryAdd(skeleton.PackageKey, skeleton);
        if (!string.IsNullOrWhiteSpace(skeleton.WrapperName))
        {
            _skeletons.TryAdd(skeleton.WrapperName, skeleton);
            if (skeleton.WrapperName.StartsWith("UAPW_", StringComparison.OrdinalIgnoreCase))
                _skeletons.TryAdd(skeleton.WrapperName["UAPW_".Length..], skeleton);
        }
    }
}

/// <summary>Reads extracted motion from 32-bit little-endian Havok 4.1 packfiles.</summary>
public static partial class HavokRootMotionReader
{
    private const int WrapperPrefixSize = 8;
    private const int WrapperNativeHeaderSize = 8;
    private const int HeaderSize = 64;
    private const int SectionHeaderSize = 48;
    private const int PointerSize = 4;
    private const int VectorSize = 16;
    private const int AnimationEntrySize = 12;
    private const int ReferenceTransformSize = 48;

    public static RootMotionLibrary ReadFromPackage(UnrealPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var library = new RootMotionLibrary();
        foreach (ExportEntry export in package.Exports)
        {
            if (package.GetClassName(export) != "AnimationPackageWrapper")
                continue;

            try
            {
                if (TryReadAnimationWrapper(package, export, out var bytes))
                {
                    string outerKey = export.Outer != 0 ? package.GetFullName(export.Outer) : export.Name;
                    ReadPackfile(bytes.Span, package.PackageName, outerKey, export.Name, library);
                }
            }
            catch (InvalidDataException)
            {
                continue;
            }
        }

        return library;
    }

    private static bool TryReadAnimationWrapper(UnrealPackage package, ExportEntry export, out ReadOnlyMemory<byte> bytes)
    {
        bytes = default;
        if (export.SerialSize < HeaderSize || export.SerialOffset < 0 ||
            export.SerialSize > int.MaxValue - export.SerialOffset) return false;

        byte[] payload = package.GetPayload(export);
        var reader = new UnrealReader(payload, WrapperPrefixSize);
        if (payload.Length >= WrapperPrefixSize && ReadInt(payload, 0) == 4)
        {
            _ = PropertyReader.ReadObjectProperties(package, export, out int nativeOffset, isActor: false);
            if (nativeOffset <= WrapperPrefixSize) return false;
            reader.Position = nativeOffset;
        }
        else if (!reader.ReadFName(package.Names).Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A compact-size TArray<byte> follows the native header and can have trailing data.
        reader.Skip(WrapperNativeHeaderSize);
        int length = reader.ReadCompactIndex();
        if (length < HeaderSize || length > reader.Remaining) return false;
        bytes = payload.AsMemory(reader.Position, length);
        return true;
    }

    /// <summary>Reads a named BioShock animation packfile previously unwrapped from its Unreal export.</summary>
    public static RootMotionLibrary ReadFromHkxBytes(ReadOnlySpan<byte> hkxBytes, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        var library = new RootMotionLibrary();
        ReadPackfile(hkxBytes, sourceName, sourceName, sourceName, library);
        return library;
    }

    private static int ReadInt(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);

    private static float ReadFloat(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);

    private static Vector3 ReadVector(ReadOnlySpan<byte> bytes, int offset) =>
        new(ReadFloat(bytes, offset), ReadFloat(bytes, offset + 4), ReadFloat(bytes, offset + 8));

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private readonly record struct Address(int Section, int Offset)
    {
        public Address At(int fieldOffset) => new(Section, Offset + fieldOffset);
    }

    private readonly record struct Section(
        string Name, int Start, int Local, int Global, int Virtual, int Exports, int End)
    {
        public bool Contains(int offset, int size) => offset >= 0 && size <= Local && offset <= Local - size;
    }

    private sealed class PackfileIndex
    {
        public Section[] Sections { get; }
        public Address Root { get; }
        public bool IsHavok2012 { get; }
        public Dictionary<Address, Address> Pointers { get; } = new();
        public Dictionary<Address, string> Classes { get; } = new();

        public PackfileIndex(Section[] sections, Address root, bool isHavok2012 = false)
        {
            Sections = sections;
            Root = root;
            IsHavok2012 = isHavok2012;
        }

        public bool Contains(Address address, int size) =>
            (uint)address.Section < (uint)Sections.Length &&
            Sections[address.Section].Contains(address.Offset, size);

        public bool TryGetPointer(Address source, out Address target) =>
            Pointers.TryGetValue(source, out target);
    }

    private static PackfileIndex? ReadIndex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x57E0E057 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) != 0x10C0C010 ||
            ReadInt(bytes, 16) != 0x01000104)
            return null;

        int fileVersion = ReadInt(bytes, 12);
        bool isHavok2012 = fileVersion == 9 && bytes[40..].StartsWith("hk_2012."u8);
        bool isHavok41 = fileVersion == 4 && bytes[40..].StartsWith("Havok-4.1."u8);
        if (!isHavok41 && !isHavok2012)
            return null;

        int count = ReadInt(bytes, 20);
        if (count <= 0 || count > (bytes.Length - HeaderSize) / SectionHeaderSize)
            return null;

        int headerEnd = HeaderSize + count * SectionHeaderSize;
        var sections = new Section[count];
        for (int i = 0; i < sections.Length; i++)
        {
            ReadOnlySpan<byte> header = bytes.Slice(HeaderSize + i * SectionHeaderSize, SectionHeaderSize);
            int nameLength = header[..19].IndexOf((byte)0);
            string name = Encoding.ASCII.GetString(header[..(nameLength < 0 ? 19 : nameLength)]);
            int start = ReadInt(header, 20);
            int local = ReadInt(header, 24);
            int global = ReadInt(header, 28);
            int virtualFixups = ReadInt(header, 32);
            int exports = ReadInt(header, 36);
            int imports = ReadInt(header, 40);
            int end = ReadInt(header, 44);
            if (start < headerEnd || start > bytes.Length || local < 0 || global < local ||
                virtualFixups < global || exports < virtualFixups || imports < exports ||
                end < imports || end > bytes.Length - start)
                return null;
            sections[i] = new Section(name, start, local, global, virtualFixups, exports, end);
        }

        int previousEnd = headerEnd;
        foreach (Section section in sections.OrderBy(section => section.Start).ThenBy(section => section.End))
        {
            if (section.Start < previousEnd)
                return null;
            previousEnd = section.Start + section.End;
        }

        var root = new Address(ReadInt(bytes, 24), ReadInt(bytes, 28));
        var index = new PackfileIndex(sections, root, isHavok2012);
        var rootClass = new Address(ReadInt(bytes, 32), ReadInt(bytes, 36));
        string expectedRootClass = isHavok2012 ? "AnimationPackageRoot" : "ap4AnimationPackageRoot";
        if (!index.Contains(root, PointerSize) ||
            !index.Contains(rootClass, 1) ||
            sections[rootClass.Section].Name != "__classnames__" ||
            !TryReadString(bytes, index, rootClass, out string? rootClassName) ||
            rootClassName != expectedRootClass)
            return null;

        for (int i = 0; i < sections.Length; i++)
        {
            Section section = sections[i];
            ReadOnlySpan<byte> data = bytes.Slice(section.Start, section.End);
            if (!ReadFixups(bytes, index, i, data[section.Local..section.Global], FixupKind.Local) ||
                !ReadFixups(bytes, index, i, data[section.Global..section.Virtual], FixupKind.Global) ||
                !ReadFixups(bytes, index, i, data[section.Virtual..section.Exports], FixupKind.Virtual))
                return null;
        }

        return index;
    }

    private enum FixupKind { Local, Global, Virtual }

    private static bool ReadFixups(
        ReadOnlySpan<byte> bytes, PackfileIndex index, int section, ReadOnlySpan<byte> fixups, FixupKind kind)
    {
        int size = kind == FixupKind.Local ? 8 : 12;
        while (fixups.Length >= size)
        {
            int offset = ReadInt(fixups, 0);
            var source = new Address(section, offset);
            var target = kind == FixupKind.Local
                ? new Address(section, ReadInt(fixups, 4))
                : new Address(ReadInt(fixups, 4), ReadInt(fixups, 8));
            fixups = fixups[size..];
            if (offset == -1)
                continue; // Alignment padding.
            if (!index.Contains(source, PointerSize) || !index.Contains(target, 1))
                return false;

            if (kind == FixupKind.Virtual)
            {
                if (index.Sections[target.Section].Name != "__classnames__" ||
                    !TryReadString(bytes, index, target, out string? name) ||
                    !index.Classes.TryAdd(source, name))
                    return false;
            }
            else if (!index.Pointers.TryAdd(source, target))
            {
                return false;
            }
        }

        // The tables are individually aligned with 0xff padding, which can end mid-record.
        return fixups.IndexOfAnyExcept((byte)0xff) < 0;
    }

    private static bool TryReadString(
        ReadOnlySpan<byte> bytes, PackfileIndex index, Address address, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (!index.Contains(address, 1))
            return false;

        Section section = index.Sections[address.Section];
        ReadOnlySpan<byte> remaining = bytes.Slice(section.Start + address.Offset, section.Local - address.Offset);
        int length = remaining.IndexOf((byte)0);
        if (length <= 0)
            return false;

        value = Encoding.UTF8.GetString(remaining[..length]);
        return true;
    }

    private static ReadOnlySpan<byte> Slice(
        ReadOnlySpan<byte> bytes, PackfileIndex index, Address address, int length) =>
        bytes.Slice(index.Sections[address.Section].Start + address.Offset, length);


    private static void ReadPackfile(
        ReadOnlySpan<byte> bytes,
        string sourceName,
        string packageKey,
        string wrapperName,
        RootMotionLibrary library)
    {
        PackfileIndex? index = ReadIndex(bytes);
        if (index is null || index.IsHavok2012)
            return;

        HavokSkeleton? poseRig = null;
        foreach (var (skelAddress, className) in index.Classes)
        {
            if (className != "hkSkeleton")
                continue;
            if (ReadSkeleton(bytes, index, skelAddress, packageKey, wrapperName) is { } skeleton)
            {
                library.AddSkeleton(skeleton);
                if (index.Classes.Values.Count(name => name == "hkSkeleton") == 1)
                    poseRig = skeleton;
                break;
            }
        }

        var poseClips = library.RegisterPoseClips(packageKey, wrapperName);
        if (!TryReadAnimationTable(bytes, index, out var entries, out int count)) return;

        var frames = new Dictionary<Address, RootMotionClip?>();
        for (int i = 0; i < count; i++)
        {
            Address entry = entries.At(i * AnimationEntrySize);
            if (!index.TryGetPointer(entry, out Address nameAddress) ||
                !TryReadString(bytes, index, nameAddress, out string? name))
                continue;

            if (!index.TryGetPointer(entry.At(8), out Address binding) ||
                index.Classes.GetValueOrDefault(binding) != "hkAnimationBinding" ||
                !index.TryGetPointer(binding, out Address animation))
            {
                poseClips.Add(i, name, null);
                continue;
            }

            string? type = index.Classes.GetValueOrDefault(animation);
            bool skeletal = type is "hkInterleavedSkeletalAnimation" or "hkWaveletSkeletalAnimation"
                or "hkDeltaCompressedSkeletalAnimation";
            if (skeletal && index.Contains(animation, 24))
                library.AddAnimationDuration(name, ReadFloat(Slice(bytes, index, animation, 24), 12));

            HavokSkeleton? constantPose = null;
            if (poseRig is not null && type == "hkWaveletSkeletalAnimation")
            {
                constantPose = ReadConstantPose(bytes, index, binding, animation, poseRig);
                if (ReadCameraClip(bytes, index, binding, animation, poseRig) is { } camera)
                    library.AddCameraClip(name, camera);
            }
            poseClips.Add(i, name, constantPose);

            if (library.TryGetClip(name, out _) || !skeletal || !index.Contains(animation, 24) ||
                !index.TryGetPointer(animation.At(20), out Address frame) ||
                index.Classes.GetValueOrDefault(frame) != "hkDefaultAnimatedReferenceFrame")
                continue;

            if (!frames.TryGetValue(frame, out RootMotionClip? clip))
            {
                clip = ReadReferenceFrame(bytes, index, frame, name, sourceName);
                frames.Add(frame, clip);
            }

            if (clip is not null)
                library.Add(clip.ClipName == name ? clip : clip with { ClipName = name });
        }
    }

    private static bool TryReadAnimationTable(ReadOnlySpan<byte> bytes, PackfileIndex index,
        out Address entries, out int count)
    {
        const int tableField = 16;
        const int countField = 20;
        entries = default;
        count = 0;
        if (!index.Contains(index.Root, countField + sizeof(int)) ||
            !index.TryGetPointer(index.Root.At(tableField), out entries)) return false;

        // Inline ap4AnimationPackageAnimation records contain the name, group name and binding pointer.
        count = ReadInt(Slice(bytes, index, index.Root, countField + sizeof(int)), countField);
        return count > 0 && count <= (index.Sections[entries.Section].Local - entries.Offset) / AnimationEntrySize;
    }

    private static RootMotionClip? ReadReferenceFrame(
        ReadOnlySpan<byte> bytes, PackfileIndex index, Address frame, string name, string sourceName)
    {
        const int upField = 16;
        const int forwardField = 32;
        const int durationField = 48;
        const int sampleArrayField = 52;
        const int sampleCountField = 56;
        const int fieldsSize = sampleCountField + sizeof(int);

        if (!index.Contains(frame, fieldsSize) ||
            !index.TryGetPointer(frame.At(sampleArrayField), out Address sampleData))
            return null;

        ReadOnlySpan<byte> fields = Slice(bytes, index, frame, fieldsSize);
        Vector3 up = ReadVector(fields, upField);
        Vector3 forward = ReadVector(fields, forwardField);
        float duration = ReadFloat(fields, durationField);
        int count = ReadInt(fields, sampleCountField);
        if (!IsFinite(up) || !IsFinite(forward) || !float.IsFinite(duration) || duration < 0f ||
            count <= 0 || count > (index.Sections[sampleData.Section].Local - sampleData.Offset) / VectorSize)
            return null;

        // Reference frames use centimeters, +Z up and +X forward. Swapping Y and Z
        // changes handedness, so negate the rotation in radians about the converted up axis.
        ReadOnlySpan<byte> vectors = Slice(bytes, index, sampleData, count * VectorSize);
        var samples = new RootMotionSample[count];
        for (int i = 0; i < count; i++)
        {
            int offset = i * VectorSize;
            Vector3 position = ReadVector(vectors, offset);
            float yaw = ReadFloat(vectors, offset + 12);
            if (!IsFinite(position) || !float.IsFinite(yaw))
                return null;

            float time = count == 1 ? 0f : duration * ((float)i / (count - 1));
            samples[i] = new RootMotionSample(time, UnrealCoords.ToGodotPoint(position), -yaw);
        }

        return new RootMotionClip(name, sourceName, duration,
            UnrealCoords.ToGodotDirection(up), UnrealCoords.ToGodotDirection(forward),
            Array.AsReadOnly(samples));
    }

    private static HavokSkeleton? ReadSkeleton(
        ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeletonAddress, string packageKey, string wrapperName)
    {
        if (!TryReadSkeletonTables(bytes, index, skeletonAddress, out var parentBytes, out var bonesAddr,
                out var poseBytes, out int boneCount)) return null;

        var names = new string[boneCount];
        var parents = new int[boneCount];
        var localPos = new Vector3[boneCount];
        var localRot = new Quaternion[boneCount];
        var localScale = new Vector3[boneCount];

        for (int i = 0; i < boneCount; i++)
        {
            parents[i] = BinaryPrimitives.ReadInt16LittleEndian(parentBytes[(i * sizeof(short))..]);
            names[i] = TryReadBoneName(bytes, index, bonesAddr.At(i * PointerSize), out var name) ? name : $"Bone{i}";

            int po = i * ReferenceTransformSize;
            Vector3 t = ReadVector(poseBytes, po);
            var q = new Quaternion(
                ReadFloat(poseBytes, po + 16),
                ReadFloat(poseBytes, po + 20),
                ReadFloat(poseBytes, po + 24),
                ReadFloat(poseBytes, po + 28));
            Vector3 s = ReadVector(poseBytes, po + 32);

            localPos[i] = IsFinite(t) ? t : Vector3.Zero;
            float qLenSq = q.LengthSquared();
            localRot[i] = float.IsFinite(qLenSq) && qLenSq > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
            localScale[i] = IsFinite(s) && s.LengthSquared() > 1e-8f ? s : Vector3.One;
        }

        // Compose bone rest poses from root to child in Havok UE-cm space, then convert to Godot meters.
        var modelPosUe = new Vector3[boneCount];
        var modelRotUe = new Quaternion[boneCount];
        var modelScaleUe = new Vector3[boneCount];
        var resolved = new bool[boneCount];

        void ResolveBone(int idx, int depth)
        {
            if (resolved[idx]) return;
            int parent = parents[idx];
            if (parent >= 0 && parent < boneCount && parent != idx && depth < boneCount)
            {
                ResolveBone(parent, depth + 1);
                modelPosUe[idx] = modelPosUe[parent] + Vector3.Transform(localPos[idx] * modelScaleUe[parent], modelRotUe[parent]);
                modelRotUe[idx] = Quaternion.Normalize(modelRotUe[parent] * localRot[idx]);
                modelScaleUe[idx] = modelScaleUe[parent] * localScale[idx];
            }
            else
            {
                modelPosUe[idx] = localPos[idx];
                modelRotUe[idx] = localRot[idx];
                modelScaleUe[idx] = localScale[idx];
            }
            resolved[idx] = true;
        }

        var bones = new SkeletonBonePose[boneCount];
        for (int i = 0; i < boneCount; i++)
        {
            ResolveBone(i, 0);
            Vector3 godotPos = UnrealCoords.ToGodotPoint(modelPosUe[i]);
            Quaternion r = modelRotUe[i];
            // Converting UE (X, Y, Z) -> Godot (X, Z, Y) swaps Y/Z (reflection det = -1): R_godot = S * R_ue * S.
            Quaternion godotRot = Quaternion.Normalize(new Quaternion(-r.X, -r.Z, -r.Y, r.W));
            bones[i] = new SkeletonBonePose(names[i], parents[i], godotPos, godotRot);
        }

        return new HavokSkeleton(packageKey, wrapperName, Array.AsReadOnly(bones));
    }

    private static bool TryReadSkeletonTables(ReadOnlySpan<byte> bytes, PackfileIndex index, Address skeleton,
        out ReadOnlySpan<byte> parents, out Address names, out ReadOnlySpan<byte> reference, out int count)
    {
        const int skeletonSize = 28;
        parents = reference = default;
        names = default;
        count = 0;
        if (!index.Contains(skeleton, skeletonSize)) return false;
        var fields = Slice(bytes, index, skeleton, skeletonSize);
        count = ReadInt(fields, 16);
        if (count is <= 0 or > 512 || ReadInt(fields, 8) < count || ReadInt(fields, 24) < count ||
            !index.TryGetPointer(skeleton.At(4), out var parentData) || !index.Contains(parentData, count * sizeof(short)) ||
            !index.TryGetPointer(skeleton.At(12), out names) || !index.Contains(names, count * PointerSize) ||
            !index.TryGetPointer(skeleton.At(20), out var poseData) || !index.Contains(poseData, count * ReferenceTransformSize))
            return false;
        parents = Slice(bytes, index, parentData, count * sizeof(short));
        reference = Slice(bytes, index, poseData, count * ReferenceTransformSize);
        return true;
    }

    private static bool TryReadBoneName(ReadOnlySpan<byte> bytes, PackfileIndex index, Address bonePointer,
        [NotNullWhen(true)] out string? name)
    {
        name = null;
        return index.TryGetPointer(bonePointer, out var bone) && index.TryGetPointer(bone, out var text) &&
            TryReadString(bytes, index, text, out name);
    }
}
