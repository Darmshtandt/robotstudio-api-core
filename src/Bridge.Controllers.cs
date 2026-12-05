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

    private static void RequireStoppedController(RsTask task)
    {
        if (task.Parent is not VirtualController controller)
            throw new SceneConflictException("Selected task has no virtual controller");
        var state = ObserveController(controller);
        if (!state.Available || state.Rapid != "Stopped" || state.MotorsOn != false)
            throw new SceneConflictException("Tool attachment requires confirmed stopped RAPID and MotorsOff on the selected virtual controller");
    }
}
