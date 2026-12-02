using RobotStudioApiCore;

const string token = "test-secret";
var cases = new (string Method, string Route, string Host, string? Origin, string? Supplied, int Expected)[]
{
    ("GET", "/api/status", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/objects", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/station/create-test", "127.0.0.1:8766", null, token, 200),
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
