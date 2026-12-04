using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace RobotStudioApiCore;

internal sealed record SimulationRequest(string RequestId, string StationId)
{
    internal static SimulationRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in root.EnumerateObject())
            if (item.Name is not ("requestId" or "stationId") || !names.Add(item.Name)) throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) throw new FormatException();
            var value = item.GetString();
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximum) throw new FormatException();
            return value;
        }
        var id = Text("requestId", 32);
        if (!Guid.TryParseExact(id, "N", out _) || id != id.ToLowerInvariant()) throw new FormatException();
        return new(id, Text("stationId", 128));
    }
    internal static bool IsAllowed(string route, string state) => route switch
    {
        "/api/simulation/start" => state is "Ready" or "Stopped",
        "/api/simulation/stop" => state is "Running" or "Paused",
        _ => false
    };
    internal static string Fingerprint(string route, string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(route + "\n" + json)));
}
