using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record GripperRequest(string StationId, Guid RobotId, Guid TaskId, Guid ToolId, string Name, Guid? ProductId)
{
    internal static GripperRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (p.Name is not ("stationId" or "robotId" or "taskId" or "toolId" or "name" or "productId") || !seen.Add(p.Name))
                throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > maximum) throw new FormatException();
            return item.GetString()!;
        }
        Guid Id(string name) => Guid.TryParse(Text(name, 38), out var id) ? id : throw new FormatException();
        var name = Text("name", 64);
        if (!(char.IsAsciiLetter(name[0]) || name[0] == '_') || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new FormatException();
        return new(Text("stationId", 128), Id("robotId"), Id("taskId"), Id("toolId"), name,
            root.TryGetProperty("productId", out _) ? Id("productId") : null);
    }
}
