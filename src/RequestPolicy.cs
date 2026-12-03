using System.Security.Cryptography;
using System.Text;

namespace RobotStudioApiCore;

// Pure request validation is shared with the offline test executable.
internal static class RequestPolicy
{
    internal static int Check(string method, string route, string? host, string? origin, string? supplied, string expected)
    {
        if (host != "127.0.0.1:8766" || origin != null) return 403;
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(supplied ?? ""), Encoding.UTF8.GetBytes(expected))) return 401;
        if (method == "GET" && route is "/api/status" or "/api/objects") return 200;
        if (method == "POST" && route == "/api/station/create-test") return 200;
        if (method == "POST" && route is "/api/parts/box" or "/api/parts/move" or "/api/parts/delete") return 200;
        if (route is "/api/status" or "/api/objects" or "/api/station/create-test" or "/api/parts/box" or "/api/parts/move" or "/api/parts/delete") return 405;
        return 404;
    }
}
