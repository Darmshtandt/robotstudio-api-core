using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record ToolRequest(string StationId, Guid RobotId, Guid TaskId, string Name,
    double[] Translation, double[] Rotation, double[] BodySize, double Mass,
    double[] Cog, double[] AxesOfMoment, double[] Inertia)
{
    internal static ToolRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        static void Properties(JsonElement element, params string[] allowed)
        {
            if (element.ValueKind != JsonValueKind.Object) throw new FormatException();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
                if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException();
            if (seen.Count != allowed.Length) throw new FormatException();
        }
        static string Text(JsonElement element, string key, int max)
        {
            if (!element.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > max) throw new FormatException();
            return item.GetString()!;
        }
        static Guid Id(JsonElement element, string key) =>
            Guid.TryParse(Text(element, key, 38), out var id) ? id : throw new FormatException();
        static double Number(JsonElement item, double max, bool nonnegative = false)
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var value) ||
                !double.IsFinite(value) || Math.Abs(value) > max || (nonnegative && value < 0)) throw new FormatException();
            return value;
        }
        static double[] Vector(JsonElement element, string key, int count, double max, bool nonnegative = false)
        {
            if (!element.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != count)
                throw new FormatException();
            return item.EnumerateArray().Select(v => Number(v, max, nonnegative)).ToArray();
        }
        Properties(root, "stationId", "robotId", "taskId", "name", "tcp", "bodySize", "load");
        var tcp = root.GetProperty("tcp");
        Properties(tcp, "translation", "rotation");
        var load = root.GetProperty("load");
        Properties(load, "mass", "cog", "axesOfMoment", "inertia");
        var size = Vector(root, "bodySize", 3, 10, true);
        if (size.Any(v => v <= 0)) throw new FormatException();
        var mass = Number(load.GetProperty("mass"), 10000, true);
        if (mass <= 0) throw new FormatException();
        var aom = Vector(load, "axesOfMoment", 4, 1);
        if (Math.Abs(aom.Sum(v => v * v) - 1) > 0.000001) throw new FormatException();
        var inertia = Vector(load, "inertia", 3, 10000, true);
        if (inertia[0] > inertia[1] + inertia[2] || inertia[1] > inertia[0] + inertia[2] || inertia[2] > inertia[0] + inertia[1])
            throw new FormatException();
        return new(Text(root, "stationId", 128), Id(root, "robotId"), Id(root, "taskId"), Text(root, "name", 32),
            Vector(tcp, "translation", 3, 10), Vector(tcp, "rotation", 3, 10000), size, mass,
            Vector(load, "cog", 3, 10), aom, inertia);
    }
}
