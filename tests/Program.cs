using RobotStudioApiCore;

const string token = "test-secret";
var cases = new (string Method, string Route, string Host, string? Origin, string? Supplied, int Expected)[]
{
    ("GET", "/api/status", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/objects", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/station/create-test", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/box", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/move", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/delete", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/parts/delete", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/parts/box", "127.0.0.1:8766", null, "wrong", 401),
    ("POST", "/api/station/create-test", "127.0.0.1:8766", null, "wrong", 401),
    ("GET", "/api/status", "127.0.0.1:8766", null, null, 401),
    ("GET", "/api/status", "localhost:8766", null, token, 403),
    ("GET", "/api/status", "127.0.0.1:8766", "https://example.com", token, 403),
    ("POST", "/api/status", "127.0.0.1:8766", null, token, 405),
    ("GET", "/api/station/create-test", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/unknown", "127.0.0.1:8766", null, token, 404)
};
foreach (var c in cases)
{
    int actual = RequestPolicy.Check(c.Method, c.Route, c.Host, c.Origin, c.Supplied, token);
    if (actual != c.Expected) throw new Exception($"Expected {c.Expected}, got {actual}");
}
Console.WriteLine($"Passed {cases.Length} offline request-policy cases.");

var validBox = "{\"stationId\":\"s\",\"name\":\"box\",\"size\":[1,2,3],\"translation\":[0,0,0],\"rotation\":[0,0,0]}";
var box = SceneRequestParser.Parse("/api/parts/box", validBox);
if (box.Size![1] != 2 || box.StationId != "s") throw new Exception("Box request parsing failed");
SceneRequestParser.Parse("/api/parts/move", "{\"stationId\":\"s\",\"objectId\":\"o\",\"translation\":[1,2,3],\"rotation\":[0,0,0]}");
SceneRequestParser.Parse("/api/parts/delete", "{\"stationId\":\"s\",\"objectId\":\"o\"}");
foreach (var invalid in new[] {
    validBox.Replace("[1,2,3]", "[1,0,3]"),
    validBox.Replace("[1,2,3]", "[1,2]"),
    validBox.Replace("[1,2,3]", "[1,2,1e999]"),
    validBox.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"stationId\":\"other\""),
    validBox.Replace("\"name\":\"box\"", "\"name\":\"box\",\"unexpected\":true"),
    validBox.Replace("\"name\":\"box\",", "") })
{
    try { SceneRequestParser.Parse("/api/parts/box", invalid); throw new Exception("Invalid scene request accepted"); }
    catch (FormatException) { }
}
Console.WriteLine("Passed scene request validation cases.");
