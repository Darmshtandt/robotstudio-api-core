using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record PrimitiveRequest(string StationId, string Name, string Shape, double[] Translation,
    double[] Rotation, double[]? Size, double? Radius, double? Height)
{
    internal static PrimitiveRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > maximum) throw new FormatException();
            return item.GetString()!;
        }
        var shape = Text("shape", 16);
        string[] dimensions = shape switch
        {
            "box" => ["size"], "cylinder" => ["radius", "height"], "sphere" => ["radius"],
            _ => throw new FormatException()
        };
        var allowed = new[] { "stationId", "name", "shape", "translation", "rotation" }.Concat(dimensions).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException();
        if (!seen.SetEquals(allowed)) throw new FormatException();
        static double Number(JsonElement item, double max, bool positive)
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var n) || !double.IsFinite(n) ||
                Math.Abs(n) > max || (positive && n <= 0)) throw new FormatException();
            return n;
        }
        double[] Vector(string name, bool positive)
        {
            var item = root.GetProperty(name);
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 3) throw new FormatException();
            return item.EnumerateArray().Select(v => Number(v, positive ? 100 : 10000, positive)).ToArray();
        }
        return new(Text("stationId", 128), Text("name", 128), shape, Vector("translation", false), Vector("rotation", false),
            shape == "box" ? Vector("size", true) : null,
            shape != "box" ? Number(root.GetProperty("radius"), 100, true) : null,
            shape == "cylinder" ? Number(root.GetProperty("height"), 100, true) : null);
    }
}
