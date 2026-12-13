using System.Text.Json;

namespace RobotStudioApiCore;

// Station-building routes added for the welding-cell workflow. Pure request
// validation lives here so the offline test executable can exercise it.
internal static class ExtensionRoutes
{
    internal const int DefaultBodyLimit = 16 * 1024;
    internal const int RapidBodyLimit = 256 * 1024;

    // Route -> allowed HTTP methods.
    internal static readonly IReadOnlyDictionary<string, string[]> Methods = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["/api/screenshot"] = ["GET"],
        ["/api/view"] = ["POST"],
        ["/api/parts/compound"] = ["POST"],
        ["/api/geometry/import"] = ["POST"],
        ["/api/library/components"] = ["POST"],
        ["/api/mechanisms"] = ["POST"],
        ["/api/mechanisms/pose"] = ["POST"],
        ["/api/tools/from-component"] = ["POST"],
        ["/api/tools/delete"] = ["POST"],
        ["/api/controllers/panel"] = ["POST"],
        ["/api/controllers/restart"] = ["POST"],
        ["/api/controllers/taskframe"] = ["POST"],
        ["/api/objects/delete"] = ["POST"],
        ["/api/objects/attach"] = ["POST"],
        ["/api/objects/detach"] = ["POST"],
        ["/api/objects/update"] = ["POST"],
        ["/api/smartcomponents"] = ["GET", "POST"],
        ["/api/smartcomponents/properties"] = ["POST"],
        ["/api/smartcomponents/signals"] = ["POST"],
        ["/api/connections"] = ["POST"],
        ["/api/connections/delete"] = ["POST"],
        ["/api/bindings/delete"] = ["POST"],
        ["/api/bindings"] = ["POST"],
        ["/api/signals/set"] = ["POST"],
        ["/api/robots/reach"] = ["POST"],
        ["/api/controllers/config"] = ["POST"],
        ["/api/controllers/signals"] = ["GET"],
        ["/api/controllers/rapid"] = ["GET"],
        ["/api/controllers/rapid/load"] = ["POST"],
        ["/api/controllers/eventlog"] = ["GET"],
        ["/api/simulation/setup"] = ["GET", "POST"],
        ["/api/station/packandgo"] = ["POST"],
    };

    internal static bool IsExtension(string route) => Methods.ContainsKey(route);

    internal static int Check(string method, string route) =>
        Methods.TryGetValue(route, out var allowed) ? (allowed.Contains(method) ? 200 : 405) : 404;

    internal static int BodyLimit(string route) => route.StartsWith("/api/rapid/", StringComparison.Ordinal) ? RapidBodyLimit : DefaultBodyLimit;
}

// Strict JSON object reader: unknown or duplicate fields are rejected, required
// fields must be present, numbers must be finite and bounded.
internal sealed class StrictJson
{
    private readonly JsonElement root;
    private readonly HashSet<string> allowed;

    internal StrictJson(JsonElement root, params string[] fields)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Expected a JSON object");
        this.root = root;
        allowed = fields.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException($"Unknown or duplicate field '{p.Name}'");
    }

    internal static StrictJson Parse(string json, params string[] fields)
    {
        using var doc = JsonDocument.Parse(json);
        return new StrictJson(doc.RootElement.Clone(), fields);
    }

    internal bool Has(string name) => root.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    private JsonElement Get(string name)
    {
        if (!allowed.Contains(name)) throw new InvalidOperationException($"Field '{name}' not declared");
        if (!root.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null) throw new FormatException($"Missing {name}");
        return item;
    }

    internal string Text(string name, int max = 128)
    {
        var item = Get(name);
        if (item.ValueKind != JsonValueKind.String) throw new FormatException($"Invalid {name}");
        var value = item.GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw new FormatException($"Invalid {name}");
        return value;
    }

    internal string? OptText(string name, int max = 128) => Has(name) ? Text(name, max) : null;

    internal Guid Id(string name) => Guid.TryParse(Text(name, 64), out var id) ? id : throw new FormatException($"Invalid {name}");
    internal Guid? OptId(string name) => Has(name) ? Id(name) : null;

    internal static double Number(JsonElement item, string name, double max = 10000, bool positive = false)
    {
        if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var n) || !double.IsFinite(n) ||
            Math.Abs(n) > max || (positive && n <= 0)) throw new FormatException($"Invalid {name}");
        return n;
    }

    internal double Number(string name, double max = 10000, bool positive = false) => Number(Get(name), name, max, positive);
    internal double? OptNumber(string name, double max = 10000, bool positive = false) => Has(name) ? Number(name, max, positive) : null;

    internal bool Bool(string name)
    {
        var item = Get(name);
        return item.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new FormatException($"Invalid {name}") };
    }

    internal bool? OptBool(string name) => Has(name) ? Bool(name) : null;

    internal static double[] Vector(JsonElement item, string name, int length = 3, double max = 10000, bool positive = false)
    {
        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != length) throw new FormatException($"Invalid {name}");
        return item.EnumerateArray().Select(v => Number(v, name, max, positive)).ToArray();
    }

    internal double[] Vector(string name, int length = 3, double max = 10000, bool positive = false) => Vector(Get(name), name, length, max, positive);
    internal double[]? OptVector(string name, int length = 3, double max = 10000, bool positive = false) => Has(name) ? Vector(name, length, max, positive) : null;

    internal double[] Numbers(string name, int maxLength = 64, double max = 10000)
    {
        var item = Get(name);
        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() > maxLength) throw new FormatException($"Invalid {name}");
        return item.EnumerateArray().Select(v => Number(v, name, max)).ToArray();
    }

    internal int[]? OptColor(string name)
    {
        if (!Has(name)) return null;
        var c = Vector(name, 3, 255);
        if (c.Any(v => v < 0 || v != Math.Floor(v))) throw new FormatException($"Invalid {name}");
        return c.Select(v => (int)v).ToArray();
    }

    internal StrictJson[] Objects(string name, int maxCount, params string[] fields)
    {
        var item = Get(name);
        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() == 0 || item.GetArrayLength() > maxCount) throw new FormatException($"Invalid {name}");
        return item.EnumerateArray().Select(e => new StrictJson(e, fields)).ToArray();
    }

    internal StrictJson[] OptObjects(string name, int maxCount, params string[] fields) =>
        Has(name) ? Objects(name, maxCount, fields) : [];

    // A JSON object used as a name -> value map (e.g. pose name -> joint values).
    internal IEnumerable<(string Key, JsonElement Value)> Map(string name, int maxCount)
    {
        var item = Get(name);
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException($"Invalid {name}");
        var entries = item.EnumerateObject().Select(p => (p.Name, p.Value)).ToArray();
        if (entries.Length > maxCount || entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new FormatException($"Invalid {name}");
        return entries;
    }

    internal Guid[] Ids(string name, int maxCount)
    {
        var item = Get(name);
        if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() == 0 || item.GetArrayLength() > maxCount) throw new FormatException($"Invalid {name}");
        return item.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g) ? g : throw new FormatException($"Invalid {name}")).ToArray();
    }

    internal string Enum(string name, params string[] values)
    {
        var value = Text(name, 32);
        return values.Contains(value, StringComparer.Ordinal) ? value : throw new FormatException($"Invalid {name}");
    }
}
