namespace DeepSea.Packages;

public sealed record ExtractedScript(
    int ExportRef,
    string Name,
    string Label,
    bool Enabled,
    string? MessageClass,
    string? TriggeredByLabel,
    int? MessageFilterRef,
    IReadOnlyList<int> RootActionRefs);

public sealed record ExtractedActionNode(
    int ExportRef,
    string ClassName,
    IReadOnlyDictionary<string, object?> Properties,
    IReadOnlyDictionary<string, IReadOnlyList<int>> ChildRefArrays);

public sealed record ScriptGraphData(
    IReadOnlyList<ExtractedScript> Scripts,
    IReadOnlyList<ExtractedActionNode> Nodes);

/// <summary>
/// Extracts BioShock VengeanceScript graphs (Script actors + Action*/MessageFilter/BooleanStatement sub-objects)
/// generically from any BioShock 1 .bsm map.
/// </summary>
public static class ScriptGraphReader
{
    private static readonly string[] ChildArrayKeys =
    {
        "Actions", "trueActions", "elseActions", "testsOr", "testsAnd",
        "loopActions", "subActions", "onSuccess", "onFailure", "entries"
    };

    public static ScriptGraphData Extract(UnrealPackage pkg)
    {
        var scripts = new List<ExtractedScript>(256);
        var nodes = new List<ExtractedActionNode>(2048);

        foreach (var exp in pkg.Exports)
        {
            string cls = pkg.GetClassName(exp);
            if (cls.Equals("Script", StringComparison.OrdinalIgnoreCase) ||
                cls.Equals("TrainingScript", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var bag = PropertyReader.ReadObjectProperties(pkg, exp, out _, isActor: true);
                    string label = bag.GetString("Label") ?? exp.Name;
                    bool enabled = bag.GetBool("enabled", true);

                    string? msgClass = null;
                    int msgRef = bag.GetObjectRef("scriptMessageClass", 0);
                    if (msgRef != 0)
                    {
                        string full = pkg.GetFullName(msgRef);
                        int dot = full.LastIndexOf('.');
                        msgClass = dot >= 0 ? full[(dot + 1)..] : full;
                    }

                    string? triggeredBy = bag.GetString("TriggeredBy");
                    int filterRef = bag.GetObjectRef("messageFilter", 0);
                    var actionRefs = bag.GetObjectRefArray("Actions") ?? Array.Empty<int>();

                    scripts.Add(new ExtractedScript(
                        exp.Index, exp.Name, label, enabled, msgClass, triggeredBy,
                        filterRef > 0 ? filterRef : null, actionRefs));
                }
                catch { }
            }
            else if (IsScriptNodeClass(cls))
            {
                try
                {
                    var bag = PropertyReader.ReadObjectProperties(pkg, exp, out _, isActor: false);
                    var props = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    var childArrays = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);

                    foreach (var pv in bag.All)
                    {
                        if (pv.Kind == PropertyKind.Array && pv.Value is IReadOnlyList<int> intList)
                        {
                            childArrays[pv.Name] = intList;
                        }
                        else if (pv.Kind == PropertyKind.Object && pv.Value is int objRef && objRef != 0)
                        {
                            props[pv.Name] = objRef;
                            props[pv.Name + "_Name"] = pkg.GetFullName(objRef);
                        }
                        else if (pv.Value is not null)
                        {
                            props[pv.Name] = pv.Value;
                        }
                    }

                    nodes.Add(new ExtractedActionNode(exp.Index, cls, props, childArrays));
                }
                catch { }
            }
        }

        return new ScriptGraphData(scripts, nodes);
    }

    private static bool IsScriptNodeClass(string cls) =>
        cls.StartsWith("Action", StringComparison.OrdinalIgnoreCase) ||
        cls.StartsWith("MessageFilter", StringComparison.OrdinalIgnoreCase) ||
        cls.EndsWith("Statement", StringComparison.OrdinalIgnoreCase);
}
