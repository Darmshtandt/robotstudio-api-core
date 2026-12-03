using System.IO;

namespace RobotStudioApiCore;

internal sealed record RobotModel(string Model, string Package, string LibraryFile);

internal static class RobotCatalog
{
    // This first implementation enumerates ABB IRB model packages installed per-user.
    internal static RobotModel[] Find(string root)
    {
        if (!Directory.Exists(root)) return [];
        var result = new List<RobotModel>();
        foreach (var package in Directory.EnumerateDirectories(root, "ABB.RobotStudio.Models.IRB*"))
        {
            if ((File.GetAttributes(package) & FileAttributes.ReparsePoint) != 0) continue;
            var studio = Path.Combine(package, "RobotStudio");
            var library = Path.Combine(studio, "LibraryComponents");
            if (!Directory.Exists(library) || (File.GetAttributes(studio) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(library) & FileAttributes.ReparsePoint) != 0) continue;
            var packageName = Path.GetFileName(package);
            foreach (var file in Directory.EnumerateFiles(library, "*.rslib"))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                var name = Path.GetFileName(file);
                if (!name.StartsWith("IRB", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new RobotModel(packageName + "/" + name, packageName, file));
                if (result.Count > 2000) throw new InvalidOperationException("Robot catalog exceeds limit");
            }
        }
        return result.OrderBy(x => x.Model, StringComparer.Ordinal).ToArray();
    }
}
