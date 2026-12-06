using ABB.Robotics.Controllers;
using ABB.Robotics.RobotStudio.Stations;
using VirtualController = ABB.Robotics.RobotStudio.Stations.VirtualController;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private sealed record ControllerObservation(bool Available, string? State, string? Mode,
        string? Rapid, bool? MotorsOn, object[] Tasks);

    private static ControllerObservation ObserveController(VirtualController controller)
    {
        // Connect only to a controller already belonging to this station. No scan,
        // default-user logon, mastership, writes, start or motor commands.
        try
        {
            if (!Guid.TryParse(controller.SystemId, out var systemId))
                return new(false, null, null, null, null, []);
            using var connection = Controller.Connect(systemId, ConnectionType.RobotStudio);
            if (!connection.Connected || !connection.IsVirtual || connection.SystemId != systemId)
                return new(false, null, null, null, null, []);
            var state = connection.State;
            var rapid = connection.Rapid.ExecutionStatus.ToString();
            var mode = connection.OperatingMode.ToString();
            var tasks = new List<object>();
            foreach (var task in connection.Rapid.GetTasks())
            {
                using (task)
                    tasks.Add(new { name = task.Name, executionStatus = task.ExecutionStatus.ToString() });
            }
            bool? motorsOn = state == ControllerState.MotorsOn ? true : state == ControllerState.MotorsOff ? false : null;
            return new(true, state.ToString(), mode, rapid, motorsOn, tasks.ToArray());
        }
        catch (Exception ex) when (ex is ABB.Robotics.GeneralException or InvalidOperationException or ArgumentException or
            System.IO.IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Unavailable is unknown, never an inferred stopped/off state.
            // Connection/authentication exceptions may contain machine/user details.
            return new(false, null, null, null, null, []);
        }
    }

    private static object ReadControllerStates(Station station) => new
    {
        stationId = station.UniqueId.ToString(),
        controllers = station.VirtualControllers.Select(controller =>
        {
            var observed = ObserveController(controller);
            return new
            {
                controllerId = controller.UniqueId.ToString(), systemId = controller.SystemId,
                connectionStatus = observed.Available ? "Available" : "Unavailable",
                state = observed.State, operatingMode = observed.Mode,
                rapidExecutionStatus = observed.Rapid, motorsOn = observed.MotorsOn,
                tasks = observed.Tasks,
                error = observed.Available ? null : "Virtual controller state unavailable",
                timestampUtc = DateTimeOffset.UtcNow
            };
        }).ToArray()
    };

    // POST /api/controllers/panel: the virtual Control Panel of a station controller
    // (operating mode key and motors). Virtual controllers only; RAPID is not started.
    private static async Task<object> SetControllerPanel(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "mode", "motors");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var mode = r.Has("mode") ? r.Enum("mode", "auto", "manual") : null;
        var motors = r.Has("motors") ? r.Enum("motors", "on", "off") : null;
        if (mode == null && motors == null) throw new BadRequestException("Give mode and/or motors");
        if (mode == "manual" && motors == "on") throw new BadRequestException("Motors on in manual needs the enabling device; use auto");
        if (!Guid.TryParse(controller.SystemId, out var systemId)) throw new SceneConflictException("Controller has no system");

        await Task.Run(() =>
        {
            using var connection = Controller.Connect(systemId, ConnectionType.RobotStudio);
            if (!connection.Connected || !connection.IsVirtual || connection.SystemId != systemId)
                throw new SceneConflictException("Virtual controller is not available");
            if (connection.Rapid.ExecutionStatus.ToString() != "Stopped")
                throw new SceneConflictException("Stop RAPID before using the control panel");
            if (mode != null)
            {
                var wanted = mode == "auto" ? ControllerOperatingMode.Auto : ControllerOperatingMode.ManualReducedSpeed;
                if (connection.OperatingMode != wanted)
                {
                    // VirtualPanel.ChangeMode switches the key but never returns in RobotStudio 2026
                    // (ABB TimeoutException); start the change and watch OperatingMode instead.
                    using var panel = VirtualPanel.Attach(connection);
                    panel.BeginChangeOperatingMode(wanted, null, null);
                    var until = DateTime.UtcNow.AddSeconds(15);
                    while (connection.OperatingMode != wanted && DateTime.UtcNow < until) Thread.Sleep(200);
                    if (connection.OperatingMode != wanted) throw new SceneConflictException("Operating mode did not change");
                }
            }
            if (motors != null)
            {
                var wanted = motors == "on" ? ControllerState.MotorsOn : ControllerState.MotorsOff;
                if (connection.State != wanted)
                {
                    if (motors == "on" && connection.OperatingMode != ControllerOperatingMode.Auto)
                        throw new SceneConflictException("Motors on requires auto mode");
                    connection.Logon(UserInfo.DefaultUser);
                    try
                    {
                        // Right after a mode change the controller briefly rejects state requests.
                        for (int attempt = 1; ; attempt++)
                        {
                            try { connection.State = wanted; break; }
                            catch (ABB.Robotics.GeneralException) when (attempt < 10) { Thread.Sleep(500); }
                        }
                    }
                    finally { connection.Logoff(); }
                }
            }
        }).WaitAsync(TimeSpan.FromSeconds(40));

        // State changes settle asynchronously; report what is observed now.
        ControllerObservation observed = ObserveController(controller);
        for (int i = 0; i < 20 && observed.Available &&
             ((motors == "off" && observed.MotorsOn != false) || (motors == "on" && observed.MotorsOn != true) ||
              (mode == "auto" && observed.Mode != "Auto") || (mode == "manual" && observed.Mode == "Auto")); i++)
        {
            await Task.Delay(250);
            observed = ObserveController(controller);
        }
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name,
            operatingMode = observed.Mode, state = observed.State, motorsOn = observed.MotorsOn, rapidExecutionStatus = observed.Rapid };
    }

    // POST /api/controllers/restart: start/restart a station virtual controller, optionally
    // mapping it to existing station robots (what From Layout does). Without mapIds a controller
    // started from the GUI loads its own robot model at the origin instead of the placed robot.
    private static async Task<object> RestartController(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "mode", "mapMechanismIds", "checkBaseFrame");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var mode = (r.Has("mode") ? r.Enum("mode", "warm", "istart", "pstart") : "warm") switch
        {
            "istart" => VirtualControllerRestartMode.IStart, "pstart" => VirtualControllerRestartMode.PStart,
            _ => VirtualControllerRestartMode.WarmStart
        };
        var map = r.Has("mapMechanismIds")
            ? r.Ids("mapMechanismIds", 8).Select(id => FindObject<Mechanism>(station, id, "Mechanism")).ToArray()
            : null;
        var observed = ObserveController(controller);
        if (observed.Available && observed.Rapid != "Stopped") throw new SceneConflictException("Stop RAPID before restarting the controller");
        if (map != null) await controller.StartAsync(mode, map, r.OptBool("checkBaseFrame") ?? true);
        else await controller.StartAsync(mode);
        if (!ReferenceEquals(Station.ActiveStation, station)) throw new SceneConflictException("Active station changed during restart");
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name,
            systemState = controller.SystemState.ToString(), mappingState = controller.MappingState.ToString(),
            mechanicalUnits = controller.MechanicalUnits.Select(u => new { name = u.Name, objectId = u.Mechanism?.UniqueId }).ToArray() };
    }

    // POST /api/controllers/taskframe: move a mapped robot by moving its task frame (what the GUI's
    // Set Position does for a robot with a controller). A warm restart applies it in the controller.
    private static object SetTaskFrame(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "taskName", "translation", "rotation", "updateBaseFrames");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var name = r.OptText("taskName");
        var tasks = controller.Tasks.Where(t => t.IsMotionTask && (name == null || string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (tasks.Length != 1) throw new SceneConflictException("Choose one motion task (taskName)");
        var observed = ObserveController(controller);
        if (observed.Available && observed.Rapid != "Stopped") throw new SceneConflictException("Stop RAPID before moving the task frame");
        var changed = InUndoStep("set task frame", () =>
            controller.SetTaskFrameTransform(tasks[0], Pose(r.OptVector("translation"), r.OptVector("rotation")), r.OptBool("updateBaseFrames") ?? true));
        var robot = tasks[0].Mechanism;
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, tasks = changed.Select(t => t.Name).ToArray(),
            robotId = robot?.UniqueId, robotPose = robot == null ? null : PoseSnapshot(robot), restartNeeded = true, saved = false };
    }

    private static void RequireStoppedController(RsTask task)
    {
        if (task.Parent is not VirtualController controller)
            throw new SceneConflictException("Selected task has no virtual controller");
        var state = ObserveController(controller);
        if (!state.Available || state.Rapid != "Stopped" || state.MotorsOn != false)
            throw new SceneConflictException("Tool attachment requires confirmed stopped RAPID and MotorsOff on the selected virtual controller");
    }
}
