using System.IO;

namespace RobotStudioApiCore;

internal sealed record RobotWarePackage(string Package, string PackageVersion);

internal static class RobotWareCatalog
{
    private const string Prefix = "ABB.RobotWare-";

    internal static RobotWarePackage[] Find(string root)
    {
        if (!Directory.Exists(root)) return [];

        var result = new List<RobotWarePackage>();
        foreach (var directory in Directory.EnumerateDirectories(root, Prefix + "*"))
        {
            var name = Path.GetFileName(directory);
            if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var version = name[Prefix.Length..];
            if (version.Any(c => c != '.' && !char.IsAsciiDigit(c)) ||
                !Version.TryParse(version, out var parsed) || parsed.Build < 0 ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                !File.Exists(Path.Combine(directory, "manifest.xml")) ||
                !Directory.Exists(Path.Combine(directory, "RobotPackages")))
                continue;

            result.Add(new(name, version));
            if (result.Count > 2000) throw new InvalidOperationException("RobotWare catalog exceeds limit");
        }
        return result.OrderByDescending(x => Version.Parse(x.PackageVersion))
            .ThenBy(x => x.Package, StringComparer.Ordinal).ToArray();
    }
}
