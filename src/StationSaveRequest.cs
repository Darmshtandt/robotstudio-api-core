using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record StationSaveRequest(string StationId, string ExpectedStationFile)
{
    internal static StationSaveRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (p.Name is not ("stationId" or "expectedStationFile") || !seen.Add(p.Name)) throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > maximum) throw new FormatException();
            return item.GetString()!;
        }
        return new(Text("stationId", 128), Text("expectedStationFile", 1024));
    }
}
