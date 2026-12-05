using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record PathStep(Guid TargetId, string Motion, string Speed, string Zone);
internal sealed record PathRequest(string StationId, Guid RobotId, Guid TaskId, string Name, PathStep[] Steps, Guid? ToolId = null)
{
    internal static PathRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        static void Properties(JsonElement element, params string[] allowed)
        {
            if (element.ValueKind != JsonValueKind.Object) throw new FormatException();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
                if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException();
        }
        static string Text(JsonElement element, string key, int max)
        {
            if (!element.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > max) throw new FormatException();
            return item.GetString()!;
        }
        static Guid Id(JsonElement element, string key) =>
            Guid.TryParse(Text(element, key, 38), out var id) ? id : throw new FormatException();
        Properties(root, "stationId", "robotId", "taskId", "name", "steps", "toolId");
        if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array ||
            steps.GetArrayLength() is < 1 or > 32) throw new FormatException();
        var result = new List<PathStep>();
        foreach (var step in steps.EnumerateArray())
        {
            Properties(step, "targetId", "motion", "speed", "zone");
            var motion = Text(step, "motion", 5);
            var speed = Text(step, "speed", 4);
            var zone = Text(step, "zone", 4);
            if (motion is not ("MoveJ" or "MoveL") || speed is not ("v10" or "v50" or "v100") ||
                zone is not ("fine" or "z1" or "z5" or "z10")) throw new FormatException();
            result.Add(new(Id(step, "targetId"), motion, speed, zone));
        }
        return new(Text(root, "stationId", 128), Id(root, "robotId"), Id(root, "taskId"), Text(root, "name", 32), result.ToArray(), root.TryGetProperty("toolId", out _) ? Id(root, "toolId") : null);
    }
}
