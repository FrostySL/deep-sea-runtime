using System.Numerics;

namespace DeepSea.Packages;

public enum PropertyKind : byte
{
    Byte = 1,
    Int = 2,
    Bool = 3,
    Float = 4,
    Object = 5,
    Name = 6,
    Array = 9,
    Struct = 10,
    Vector = 11,
    Rotator = 12,
    Str = 13,
    Map = 14,
    FixedArray = 15,
}

public sealed record MaskMaterialValue(int MaterialRef, int Channel);

public sealed record PropertyValue(
    string Name,
    int ArrayIndex,
    PropertyKind Kind,
    string? StructName,
    object? Value,
    byte[] RawBytes);

public sealed class PropertyBag
{
    private readonly Dictionary<(string Name, int Index), PropertyValue> _items = new(new KeyComparer());

    private sealed class KeyComparer : IEqualityComparer<(string Name, int Index)>
    {
        public bool Equals((string Name, int Index) x, (string Name, int Index) y) =>
            x.Index == y.Index && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Name, int Index) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name), obj.Index);
    }

    public IReadOnlyCollection<PropertyValue> All => _items.Values;
    public int Count => _items.Count;

    public void Add(PropertyValue prop) => _items[(prop.Name, prop.ArrayIndex)] = prop;

    public bool TryGet(string name, out PropertyValue value, int index = 0) =>
        _items.TryGetValue((name, index), out value!);

    public bool Contains(string name, int index = 0) => _items.ContainsKey((name, index));

    public int GetInt(string name, int fallback = 0) =>
        TryGet(name, out var p) && p.Value is int i ? i :
        TryGet(name, out p) && p.Value is byte b ? b : fallback;

    public float GetFloat(string name, float fallback = 0f) =>
        TryGet(name, out var p) && p.Value is float f ? f : fallback;

    public bool GetBool(string name, bool fallback = false) =>
        TryGet(name, out var p) && p.Value is bool b ? b : fallback;

    public string? GetString(string name) =>
        TryGet(name, out var p) ? p.Value as string : null;

    public int GetObjectRef(string name, int fallback = 0) =>
        TryGet(name, out var p) && p.Value is int i ? i : fallback;

    public Vector3? GetVector3(string name) =>
        TryGet(name, out var p) && p.Value is Vector3 v ? v : null;

    public UnrealRotator? GetRotator(string name) =>
        TryGet(name, out var p) && p.Value is UnrealRotator r ? r : null;

    public UnrealColor? GetColor(string name) =>
        TryGet(name, out var p) && p.Value is UnrealColor c ? c : null;

    public MaskMaterialValue? GetMaskMaterial(string name) =>
        TryGet(name, out var p) && p.Value is MaskMaterialValue m ? m : null;

    public IReadOnlyList<int>? GetObjectRefArray(string name) =>
        TryGet(name, out var p) ? p.Value as IReadOnlyList<int> : null;

    public IReadOnlyList<PropertyBag>? GetStructArray(string name) =>
        TryGet(name, out var p) ? p.Value as IReadOnlyList<PropertyBag> : null;
}

/// <summary>Generic UE 141/56 tagged property &amp; Vengeance object prefix reader.</summary>
public static class PropertyReader
{
    private static readonly HashSet<string> TaggedStructArrays = new(StringComparer.OrdinalIgnoreCase)
    {
        "Materials", "AnimatedMeshAttachments", "DamagedReactions", "Attachments", "SequenceItems"
    };

    private static readonly HashSet<string> ObjectRefArrays = new(StringComparer.OrdinalIgnoreCase)
    {
        "Actions", "trueActions", "elseActions", "testsOr", "testsAnd", "Materials", "MaterialModifiers"
    };

    /// <summary>
    /// Reads BioShock UE 141/56 actor property block start.
    /// Returns true if the proven (4,3,4,1) Vengeance actor header matches; falls back cleanly otherwise.
    /// </summary>
    public static bool TryFindActorPropertyStart(UnrealPackage pkg, ExportEntry export, ReadOnlySpan<byte> payload, out int propStart)
    {
        propStart = 0;
        if (payload.Length < 50) return false;
        var r = new UnrealReader(payload.ToArray());
        int a = r.ReadInt32(), b = r.ReadInt32(), c = r.ReadInt32(), d = r.ReadInt32();
        if (a == 4 && b == 3 && c == 4 && d == 1)
        {
            r.Skip(25);
            int c1 = r.ReadCompactIndex();
            int c2 = r.ReadCompactIndex();
            int self = r.ReadCompactIndex();
            if (c1 == export.ClassIndex && c2 == export.ClassIndex && self == export.Index && r.Remaining >= 10)
            {
                r.Skip(10);
                propStart = r.Position;
                return true;
            }
        }
        return false;
    }

    public static PropertyBag ReadObjectProperties(UnrealPackage pkg, ExportEntry export, out int endOffset, bool isActor = false)
    {
        var payload = pkg.GetPayload(export);
        if (isActor && TryFindActorPropertyStart(pkg, export, payload, out int actorStart))
        {
            var ar = new UnrealReader(payload, actorStart);
            var bag = ReadTaggedProperties(pkg, ref ar);
            endOffset = ar.Position;
            return bag;
        }

        var r = new UnrealReader(payload);
        if (r.Remaining >= 8)
        {
            int va = r.ReadInt32();
            int vb = r.ReadInt32();
            if (va != 4)
            {
                // Non-standard header: rewind to 0 and try reading or return empty
                endOffset = 0;
                return new PropertyBag();
            }
            _ = vb;
        }
        var result = ReadTaggedProperties(pkg, ref r);
        endOffset = r.Position;
        return result;
    }

    public static PropertyBag ReadTaggedProperties(UnrealPackage pkg, ref UnrealReader r, int depth = 0, bool isMaterialObject = false)
    {
        if (depth > 16)
            throw new InvalidDataException("Nested property depth exceeded.");

        var bag = new PropertyBag();
        for (int guard = 0; guard < 4096 && r.Remaining > 0; guard++)
        {
            string name = r.ReadFName(pkg.Names, out string baseName, out int number);
            if (string.Equals(baseName, "None", StringComparison.Ordinal))
            {
                // Terminate on NAME_None (even if numbered in rare dirty streams)
                return bag;
            }

            byte info = r.ReadByte();
            var kind = (PropertyKind)(info & 0x0F);
            int sizeCode = (info >> 4) & 0x07;
            bool arrayFlag = (info & 0x80) != 0;

            string? structName = kind == PropertyKind.Struct ? r.ReadFName(pkg.Names) : null;

            int declaredSize = sizeCode switch
            {
                0 => 1,
                1 => 2,
                2 => 4,
                3 => 12,
                4 => 16,
                5 => r.ReadByte(),
                6 => r.ReadUInt16(),
                7 => r.ReadInt32(),
                _ => throw new InvalidDataException($"Invalid property size code {sizeCode}")
            };

            int arrayIndex = 0;
            if (arrayFlag && kind != PropertyKind.Bool)
            {
                byte b0 = r.ReadByte();
                if (b0 < 128)
                    arrayIndex = b0;
                else if (b0 < 192)
                    arrayIndex = ((b0 & 0x7F) << 8) | r.ReadByte();
                else
                {
                    var rest = r.ReadSpan(3);
                    arrayIndex = ((b0 & 0x3F) << 24) | (rest[0] << 16) | (rest[1] << 8) | rest[2];
                }
            }

            int bodyStart = r.Position;
            object? parsed = null;
            byte[] rawBytes;

            if (kind == PropertyKind.Bool)
            {
                parsed = arrayFlag;
                rawBytes = Array.Empty<byte>();
            }
            else if (kind == PropertyKind.Struct && string.Equals(structName, "MaskMaterial", StringComparison.OrdinalIgnoreCase))
            {
                // UE141 MaskMaterial can exceed declaredSize by 0..1 bytes due to 3-byte compact ref
                var sub = ReadTaggedProperties(pkg, ref r, depth + 1, isMaterialObject);
                int matRef = sub.GetObjectRef("Material", 0);
                int ch = sub.GetInt("Channel", 0);
                parsed = new MaskMaterialValue(matRef, ch);
                rawBytes = Array.Empty<byte>();
            }
            else if (kind == PropertyKind.Array && TaggedStructArrays.Contains(name) && !(isMaterialObject && name.Equals("Materials", StringComparison.OrdinalIgnoreCase)))
            {
                // Tagged struct arrays can exceed declaredSize by up to 1..16 bytes per element
                int count = r.ReadCompactIndex();
                if (count < 0 || count > 2048)
                    throw new InvalidDataException($"Struct array {name} count out of range: {count}");
                var list = new List<PropertyBag>(count);
                for (int i = 0; i < count; i++)
                    list.Add(ReadTaggedProperties(pkg, ref r, depth + 1, isMaterialObject));
                parsed = list;
                rawBytes = Array.Empty<byte>();
            }
            else
            {
                rawBytes = r.ReadBytes(declaredSize);
                parsed = ParseSimpleBody(pkg, kind, structName, name, rawBytes, isMaterialObject);
            }

            bag.Add(new PropertyValue(name, arrayIndex, kind, structName, parsed, rawBytes));
        }

        return bag;
    }

    private static object? ParseSimpleBody(UnrealPackage pkg, PropertyKind kind, string? structName, string propName, byte[] body, bool isMaterialObject)
    {
        var br = new UnrealReader(body);
        switch (kind)
        {
            case PropertyKind.Byte when body.Length == 1:
                return body[0];
            case PropertyKind.Int when body.Length == 4:
                return br.ReadInt32();
            case PropertyKind.Float when body.Length == 4:
                return br.ReadSingle();
            case PropertyKind.Object when body.Length >= 1:
                return br.ReadCompactIndex();
            case PropertyKind.Name when body.Length >= 5:
                return br.ReadFName(pkg.Names);
            case PropertyKind.Str when body.Length >= 1:
                return br.ReadFString();
            case PropertyKind.Array when isMaterialObject && propName.Equals("Materials", StringComparison.OrdinalIgnoreCase)
                                       || ObjectRefArrays.Contains(propName):
                {
                    if (body.Length == 0) return Array.Empty<int>();
                    try
                    {
                        int count = br.ReadCompactIndex();
                        if (count >= 0 && count <= 4096)
                        {
                            var refs = new int[count];
                            for (int i = 0; i < count; i++)
                                refs[i] = br.ReadCompactIndex();
                            if (br.Remaining == 0)
                                return refs;
                        }
                    }
                    catch { /* keep raw bytes if array layout differs */ }
                    return null;
                }
            case PropertyKind.Struct when string.Equals(structName, "Vector", StringComparison.OrdinalIgnoreCase) && body.Length == 12:
                return br.ReadVector3();
            case PropertyKind.Struct when string.Equals(structName, "Rotator", StringComparison.OrdinalIgnoreCase) && body.Length == 12:
                return br.ReadRotator();
            case PropertyKind.Struct when string.Equals(structName, "Color", StringComparison.OrdinalIgnoreCase) && body.Length == 4:
                // FColor stores its channels in BGRA order.
                return new UnrealColor(R: body[2], G: body[1], B: body[0], A: body[3]);
            case PropertyKind.Struct when string.Equals(structName, "LinearColor", StringComparison.OrdinalIgnoreCase) && body.Length == 16:
                {
                    float r = Math.Clamp(br.ReadSingle(), 0f, 1f);
                    float g = Math.Clamp(br.ReadSingle(), 0f, 1f);
                    float b = Math.Clamp(br.ReadSingle(), 0f, 1f);
                    float a = Math.Clamp(br.ReadSingle(), 0f, 1f);
                    return new UnrealColor((byte)(r * 255), (byte)(g * 255), (byte)(b * 255), (byte)(a * 255));
                }
            case PropertyKind.Struct when body.Length > 0 && IsLightPropertyStruct(structName):
                return TryParseLightPropertyStruct(pkg, ref br, structName!, isMaterialObject);
            default:
                return null;
        }
    }

    private static bool IsLightPropertyStruct(string? structName) =>
        string.Equals(structName, "LightTypeProperty", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(structName, "LightBrightnessProperty", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(structName, "LightColorProperty", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(structName, "LightPeriodProperty", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(structName, "LightPhaseProperty", StringComparison.OrdinalIgnoreCase);

    private static object? TryParseLightPropertyStruct(UnrealPackage pkg, ref UnrealReader br, string structName, bool isMaterialObject)
    {
        try
        {
            var sub = ReadTaggedProperties(pkg, ref br, depth: 1, isMaterialObject);
            if (!sub.GetBool("ChangeProperty"))
                return null;

            if (structName.Equals("LightTypeProperty", StringComparison.OrdinalIgnoreCase))
                return (byte)Math.Clamp(sub.GetInt("LightType", 0), 0, 255);
            if (structName.Equals("LightBrightnessProperty", StringComparison.OrdinalIgnoreCase))
            {
                float b = sub.GetFloat("LightBrightness", 0f);
                return float.IsFinite(b) ? b : 0f;
            }
            if (structName.Equals("LightColorProperty", StringComparison.OrdinalIgnoreCase))
                return sub.GetColor("LightColor") ?? new UnrealColor(0, 0, 0, 0);
            if (structName.Equals("LightPeriodProperty", StringComparison.OrdinalIgnoreCase))
                return (byte)Math.Clamp(sub.GetInt("LightPeriod", 0), 0, 255);
            if (structName.Equals("LightPhaseProperty", StringComparison.OrdinalIgnoreCase))
                return (byte)Math.Clamp(sub.GetInt("LightPhase", 0), 0, 255);
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
