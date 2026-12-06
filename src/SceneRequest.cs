using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record SceneRequest(string StationId, string? ObjectId, string? Name, double[]? Size, double[]? Translation, double[]? Rotation, string? WorkObject = null, PathRequest? Path = null, ToolRequest? Tool = null, StationSaveRequest? Save = null, GripperRequest? Gripper = null, PrimitiveRequest? Primitive = null, string? ExtensionJson = null);

internal static class SceneRequestParser
{
    internal static SceneRequest Parse(string route, string json)
    {
        if (route == "/api/paths") return new SceneRequest("", null, null, null, null, null, Path: PathRequest.Parse(json));
        if (route == "/api/tools") return new SceneRequest("", null, null, null, null, null, Tool: ToolRequest.Parse(json));
        if (route == "/api/station/save") return new SceneRequest("", null, null, null, null, null, Save: StationSaveRequest.Parse(json));
        if (route == "/api/grippers") return new SceneRequest("", null, null, null, null, null, Gripper: GripperRequest.Parse(json));
        if (route == "/api/parts/primitive") return new SceneRequest("", null, null, null, null, null, Primitive: PrimitiveRequest.Parse(json));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Expected a JSON object");
        var allowed = route switch
        {
            "/api/parts/box" => new[] { "stationId", "name", "size", "translation", "rotation" },
            "/api/parts/move" => new[] { "stationId", "objectId", "translation", "rotation" },
            "/api/parts/delete" => new[] { "stationId", "objectId" },
            "/api/targets" => new[] { "stationId", "robotId", "name", "translation", "rotation", "workobject" },
            _ => throw new FormatException("Unknown operation")
        };
        var seen = new HashSet<string>();
        foreach (var prop in root.EnumerateObject())
            if (!allowed.Contains(prop.Name) || !seen.Add(prop.Name)) throw new FormatException("Unknown or duplicate property");
        string Text(string name, int max)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) throw new FormatException($"Missing {name}");
            var value = item.GetString();
            if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw new FormatException($"Invalid {name}");
            return value;
        }
        double[] Vector(string name, bool positive)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 3) throw new FormatException($"Invalid {name}");
            var result = new double[3];
            int i = 0;
            foreach (var element in item.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value) || !double.IsFinite(value) || Math.Abs(value) > 10000 || (positive && value <= 0)) throw new FormatException($"Invalid {name}");
                result[i++] = value;
            }
            return result;
        }
        var station = Text("stationId", 128);
        if (route == "/api/targets")
        {
            var robot = Text("robotId", 38);
            if (!Guid.TryParse(robot, out _)) throw new FormatException("Invalid robotId");
            return new SceneRequest(station, robot, Text("name", 32), null,
                Vector("translation", false), Vector("rotation", false),
                root.TryGetProperty("workobject", out _) ? Text("workobject", 32) : "wobj0");
        }
        var id = route == "/api/parts/box" ? null : Text("objectId", 128);
        var name = route == "/api/parts/box" ? Text("name", 128) : null;
        var size = route == "/api/parts/box" ? Vector("size", true) : null;
        var translation = route == "/api/parts/delete" ? null : Vector("translation", false);
        var rotation = route == "/api/parts/delete" ? null : Vector("rotation", false);
        return new SceneRequest(station, id, name, size, translation, rotation);
    }
}
