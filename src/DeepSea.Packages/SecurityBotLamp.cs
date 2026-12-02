using System.Numerics;

namespace DeepSea.Packages;

public sealed record SecurityBotLamp(string SocketName, Vector3 Offset, Vector2 Size, UnrealColor Color, int MaterialRef);

public static partial class EffectsCatalogReader
{
    internal static IReadOnlyList<SecurityBotLamp> ReadSecurityBotLamps(UnrealPackage package, ClassDefaultsReader defaults,
        PackageObjectReference pawn, Func<UnrealPackage, int, int> loadMaterial)
    {
        var specs = package.Exports.Where(e => package.GetClassName(e) == VisualSpecClass)
            .ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var lamps = new List<SecurityBotLamp>();
        foreach (var response in package.Exports.Where(e => package.GetClassName(e) == VisualResponseClass))
        {
            try
            {
                var props = PropertyReader.ReadObjectProperties(package, response, out _);
                if (!string.Equals(props.GetString("Event"), "LightsOn", StringComparison.OrdinalIgnoreCase)) continue;
                string? source = CleanName(props.GetString("SourceClassName")) ?? GetObjectName(package, props.GetObjectRef("SourceClass"));
                if (source is null || !defaults.IsDerivedFrom(pawn.Package, pawn.Index, source)) continue;
                foreach (string name in ReadSpecificationNames(package, props, VisualSpecClass))
                {
                    if (specs[name].FirstOrDefault() is not { } entry) continue;
                    var spec = ReadVisualSpecification(package, entry);
                    if (!spec.AttachToSource || spec.AttachmentBone is not { } socket || spec.RotationOffset != default) continue;
                    foreach (var effect in spec.EffectClasses)
                    {
                        if (defaults.ResolveExport(new(package, effect.Reference), package) is { } type &&
                            ReadLamp(type, socket, spec.LocationOffsetMeters, loadMaterial) is { } lamp)
                            lamps.Add(lamp);
                    }
                }
            }
            catch (Exception ex) when (IsMalformedPayload(ex))
            {
                // Skip an unreadable effect without dropping the bot's body or its other lights.
            }
        }
        return lamps;
    }

    private static SecurityBotLamp? ReadLamp(PackageObjectReference type, string socket, Vector3 offset,
        Func<UnrealPackage, int, int> loadMaterial)
    {
        var package = type.Package;
        if (package.GetExport(type.Index) is not { ClassIndex: 0 } cls ||
            ClassDefaultsReader.ReadDefaults(package, cls) is not { } effect ||
            !effect.TryGet("Emitters", out var array) || array.Kind != PropertyKind.Array) return null;
        var reader = new UnrealReader(array.RawBytes);
        if (reader.ReadCompactIndex() != 1 || package.GetExport(reader.ReadCompactIndex()) is not { } emitter ||
            reader.Remaining != 0 || package.GetClassName(emitter) != "SpriteEmitter") return null;
        var sprite = PropertyReader.ReadObjectProperties(package, emitter, out _);
        if (sprite.GetInt("MaxParticles") != 1 || sprite.GetInt("CoordinateSystem") != 1 ||
            sprite.GetInt("UseDirectionAs") != 1 || !sprite.GetBool("UseColorScale")) return null;
        var colors = ReadTaggedArray(package, sprite, "ColorScale");
        if (colors.FirstOrDefault()?.GetColor("Color") is not { } color ||
            colors.Any(key => key.GetColor("Color") != color)) return null;
        var sizes = ReadStruct(package, sprite, "StartSizeRange");
        float width = ConstantSize("X"), height = ConstantSize("Y");
        int material = sprite.GetObjectRef("Material");
        if (width <= 0 || height <= 0 || material == 0) return null;
        var position = offset + UnrealCoords.ToGodotPoint(sprite.GetVector3("StartLocationOffset") ?? Vector3.Zero);
        int materialRef = loadMaterial(package, material);
        return materialRef == 0 ? null : new(socket, position, new(width, height), color, materialRef);

        float ConstantSize(string axis)
        {
            var range = ReadStruct(package, sizes, axis);
            return range is not null && range.GetFloat("Min") == range.GetFloat("Max")
                ? Number(range, "Min") * UnrealCoords.UnitToMeters : 0f;
        }
    }
}
