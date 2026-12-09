using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using RobotStudio.API.Internal;
using System.IO;

namespace RobotStudioApiCore;

// Pack and Go: writes the saved station (with controller backups) into one .rspag file.
public static partial class Bridge
{
    // POST /api/station/packandgo: stationId, file (absolute .rspag), overwrite?, abbLibraries? (doNotPack|copy), includeExternalMedia?
    private static object PackAndGo(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "file", "overwrite", "abbLibraries", "includeExternalMedia");
        RequireEditableStation(station, r.Text("stationId"));
        if (station.IsDirty)
            throw new SceneConflictException("Station has unsaved changes; save it first");
        var raw = r.Text("file", 400);
        if (!Path.IsPathFullyQualified(raw)) throw new BadRequestException("file must be an absolute path ending in .rspag");
        var file = Path.GetFullPath(raw);
        if ( !string.Equals(Path.GetExtension(file), ".rspag", StringComparison.OrdinalIgnoreCase))
            throw new BadRequestException("file must be an absolute path ending in .rspag");
        var dir = Path.GetDirectoryName(file);
        if (dir == null || !Directory.Exists(dir)) throw new BadRequestException("Target folder does not exist");
        if (File.Exists(file))
        {
            if (r.OptBool("overwrite") != true) throw new SceneConflictException("File exists; pass overwrite:true");
            File.Delete(file);
        }
        var abb = (r.Has("abbLibraries") ? r.Enum("abbLibraries", "doNotPack", "copy") : "doNotPack") == "copy"
            ? PackAndGoLibraryCopyOptions.Copy : PackAndGoLibraryCopyOptions.DoNotPack;
        var service = ApiServices.PackAndGo ?? throw new SceneConflictException("Pack and Go service is not available");
        var log = new List<object>();
        var media = r.OptBool("includeExternalMedia") ?? false;
        // The service records an undo delta internally, so it must run inside an open undo step.
        var result = InUndoStep("Pack and Go", () => service.PackAndGo(station, file, "", PackAndGoLibraryCopyOptions.Copy, abb, true,
            media, (text, severity) => { if (log.Count < 200) log.Add(new { severity = severity.ToString(), text }); }));
        var info = new FileInfo(file);
        return new
        {
            stationId = station.UniqueId, success = result.Success, reason = result.Reason.ToString(),
            file, exists = info.Exists, bytes = info.Exists ? info.Length : 0, log
        };
    }
}
