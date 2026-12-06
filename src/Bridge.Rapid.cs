using ABB.Robotics.Controllers;
using ABB.Robotics.Controllers.RapidDomain;
using Task = System.Threading.Tasks.Task;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using VirtualController = ABB.Robotics.RobotStudio.Stations.VirtualController;

namespace RobotStudioApiCore;

// RAPID in station controllers: list tasks/modules and load a module file into a task.
public static partial class Bridge
{
    private static Controller ConnectVirtual(VirtualController controller)
    {
        if (!Guid.TryParse(controller.SystemId, out var systemId)) throw new SceneConflictException("Controller has no system");
        var connection = Controller.Connect(systemId, ConnectionType.RobotStudio);
        if (!connection.Connected || !connection.IsVirtual || connection.SystemId != systemId)
        {
            connection.Dispose();
            throw new SceneConflictException("Virtual controller is not available");
        }
        return connection;
    }

    private static object RapidSnapshot(Controller connection) => connection.Rapid.GetTasks().Select(t =>
    {
        using (t)
        {
            var modules = t.GetModules();
            try
            {
                var pp = SafeGet(() => t.ProgramPointer);
                return (object)new
                {
                    name = t.Name, executionStatus = t.ExecutionStatus.ToString(),
                    modules = modules.Select(m => new { name = m.Name, attributes = SafeGet(() => m.Attributes.ToString()) }).ToArray(),
                    programPointer = pp == null || pp.Module == null ? null : new { module = pp.Module, routine = pp.Routine }
                };
            }
            finally { foreach (var m in modules) m.Dispose(); }
        }
    }).ToArray();

    private static T? SafeGet<T>(Func<T> get) where T : class
    {
        try { return get(); } catch (ABB.Robotics.GeneralException) { return null; }
    }

    // GET /api/controllers/rapid?controllerId=...
    private static object ReadControllerRapid(Station station, string? json)
    {
        if (json == null) throw new BadRequestException("Give controllerId");
        var r = StrictJson.Parse(json, "controllerId");
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        using var connection = ConnectVirtual(controller);
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name,
            rapidExecutionStatus = connection.Rapid.ExecutionStatus.ToString(), tasks = RapidSnapshot(connection) };
    }

    // POST /api/controllers/rapid/load: copy a module file to the controller HOME, delete the named modules,
    // load (replace) the module into the task, reset the program pointer to main and check the program.
    private static async System.Threading.Tasks.Task<object> LoadRapidModule(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "file", "taskName", "deleteModules");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var file = Path.GetFullPath(r.Text("file", 400));
        if (Path.GetExtension(file).ToLowerInvariant() is not (".mod" or ".modx" or ".sys" or ".sysx") || !File.Exists(file))
            throw new BadRequestException("file must be an existing .mod/.modx/.sys/.sysx file");
        var taskName = r.OptText("taskName", 32) ?? "T_ROB1";
        var delete = new List<string>();
        if (r.Has("deleteModules"))
            foreach (var e in System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("deleteModules").EnumerateArray())
                delete.Add(e.ValueKind == System.Text.Json.JsonValueKind.String && e.GetString() is { Length: > 0 and <= 32 } s ? s : throw new BadRequestException("Invalid deleteModules"));
        var remoteName = "api_" + Path.GetFileName(file);

        object? result = null;
        await Task.Run(() =>
        {
            using var connection = ConnectVirtual(controller);
            if (connection.Rapid.ExecutionStatus.ToString() != "Stopped")
                throw new SceneConflictException("Stop RAPID before loading a module");
            connection.Logon(UserInfo.DefaultUser);
            try
            {
                var home = connection.GetEnvironmentVariable("HOME");
                var local = Path.Combine(Path.GetTempPath(), remoteName);
                File.Copy(file, local, true);
                try
                {
                    connection.FileSystem.RemoteDirectory = home;
                    connection.FileSystem.PutFile(local, remoteName, true);
                }
                finally { File.Delete(local); }
                using var task = connection.Rapid.GetTask(taskName) ?? throw new SceneConflictException($"Task {taskName} not found");
                var deleted = new List<string>();
                string[] errors;
                using (Mastership.Request(connection))
                {
                    foreach (var name in delete)
                    {
                        using var existing = task.GetModule(name);
                        if (existing == null) continue;
                        task.DeleteModule(name);
                        deleted.Add(name);
                    }
                    if (!task.LoadModuleFromFile(home.TrimEnd('/') + "/" + remoteName, RapidLoadMode.Replace))
                        throw new SceneConflictException("Module was not loaded");
                    var check = task.CheckProgram();
                    errors = check.Errors.Select(e => $"{e.ModuleName}:{e.Line}:{e.Column} {e}").ToArray();
                    if (errors.Length == 0) task.ResetProgramPointer();
                }
                result = new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name, task = taskName,
                    loaded = Path.GetFileName(file), deletedModules = deleted, programErrors = errors, tasks = RapidSnapshot(connection) };
            }
            finally { connection.Logoff(); }
        }).WaitAsync(TimeSpan.FromSeconds(60));
        return result!;
    }
}
