using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record RobotImportRequest(string RequestId, string StationId, string Model, double[] Translation, double[] Rotation)
{
    internal static RobotImportRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (p.Name is not ("requestId" or "stationId" or "model" or "translation" or "rotation") || !names.Add(p.Name)) throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) throw new FormatException();
            var value = item.GetString();
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximum) throw new FormatException();
            return value;
        }
        double[] Vector(string name)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 3) throw new FormatException();
            var values = new double[3];
            int i = 0;
            foreach (var number in item.EnumerateArray())
            {
                if (number.ValueKind != JsonValueKind.Number || !number.TryGetDouble(out double n) || !double.IsFinite(n) || Math.Abs(n) > 10000) throw new FormatException();
                values[i++] = n;
            }
            return values;
        }
        var requestId = Text("requestId", 32);
        if (!Guid.TryParseExact(requestId, "N", out _) || requestId != requestId.ToLowerInvariant()) throw new FormatException();
        return new(requestId, Text("stationId", 128), Text("model", 260), Vector("translation"), Vector("rotation"));
    }
}
