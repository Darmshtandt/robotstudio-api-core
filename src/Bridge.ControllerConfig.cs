using ABB.Robotics.Controllers;
using ABB.Robotics.Controllers.ConfigurationDomain;
using ABB.Robotics.Controllers.IOSystemDomain;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using VirtualController = ABB.Robotics.RobotStudio.Stations.VirtualController;

namespace RobotStudioApiCore;

// Controller configuration (what the GUI's Configuration -> Load Parameters does) and I/O signal listing.
public static partial class Bridge
{
    // POST /api/controllers/config: copy a local .cfg file to the controller HOME directory and load it
    // into the configuration database. The change takes effect after a warm restart (controllers/restart).
    private static async Task<object> LoadControllerConfig(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "file", "mode");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var file = Path.GetFullPath(r.Text("file", 400));
        if (!string.Equals(Path.GetExtension(file), ".cfg", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            throw new BadRequestException("file must be an existing .cfg file");
        var mode = (r.Has("mode") ? r.Enum("mode", "add", "replace", "resetAndAdd") : "add") switch
        {
            "replace" => LoadMode.Replace, "resetAndAdd" => LoadMode.ResetAndAdd, _ => LoadMode.Add
        };
        if (!Guid.TryParse(controller.SystemId, out var systemId)) throw new SceneConflictException("Controller has no system");
        var remoteName = "api_" + Path.GetFileName(file);

        string remotePath = "";
        await Task.Run(() =>
        {
            using var connection = Controller.Connect(systemId, ConnectionType.RobotStudio);
            if (!connection.Connected || !connection.IsVirtual || connection.SystemId != systemId)
                throw new SceneConflictException("Virtual controller is not available");
            if (connection.Rapid.ExecutionStatus.ToString() != "Stopped")
                throw new SceneConflictException("Stop RAPID before loading configuration");
            connection.Logon(UserInfo.DefaultUser);
            try
            {
                // The file system API works on a local temp copy; ASCII name avoids path issues on the controller side.
                var local = Path.Combine(Path.GetTempPath(), remoteName);
                File.Copy(file, local, true);
                try
                {
                    var home = connection.GetEnvironmentVariable("HOME");
                    connection.FileSystem.RemoteDirectory = home;
                    connection.FileSystem.PutFile(local, remoteName, true);
                    // "HOME:/x" is not resolved by a virtual controller's Load; the full HOME path is.
                    remotePath = home.TrimEnd('/') + "/" + remoteName;
                }
                finally { File.Delete(local); }
                using (Mastership.Request(connection))
                    connection.Configuration.Load(remotePath, mode);
            }
            finally { connection.Logoff(); }
        }).WaitAsync(TimeSpan.FromSeconds(60));

        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name,
            loaded = Path.GetFileName(file), remoteFile = "HOME/" + remoteName, mode = mode.ToString(), restartNeeded = true };
    }

    // GET /api/controllers/signals?controllerId=...: I/O signals of a station controller (name, type, value).
    private static object ReadControllerSignals(Station station, string? json)
    {
        if (json == null) throw new BadRequestException("Give controllerId");
        var r = StrictJson.Parse(json, "controllerId");
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        if (!Guid.TryParse(controller.SystemId, out var systemId)) throw new SceneConflictException("Controller has no system");
        using var connection = Controller.Connect(systemId, ConnectionType.RobotStudio);
        if (!connection.Connected || !connection.IsVirtual || connection.SystemId != systemId)
            throw new SceneConflictException("Virtual controller is not available");
        var signals = new List<object>();
        foreach (Signal s in connection.IOSystem.GetSignals(IOFilterTypes.All))
        {
            using (s) signals.Add(new { name = s.Name, type = s.Type.ToString(), value = s.Value, unit = s.Unit });
            if (signals.Count >= 1000) break;
        }
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name, count = signals.Count, signals };
    }
}
