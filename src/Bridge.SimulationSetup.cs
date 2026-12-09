using ABB.Robotics.Controllers;
using ABB.Robotics.Controllers.EventLogDomain;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using VirtualController = ABB.Robotics.RobotStudio.Stations.VirtualController;

namespace RobotStudioApiCore;

// Simulation Setup (which controller tasks run when the simulation starts) and the controller event log.
public static partial class Bridge
{
    private static SimulationConfiguration ActiveSimulationConfiguration(Station station) =>
        Simulator.ActiveConfiguration ?? throw new SceneConflictException("Station has no active simulation configuration");

    private static object TaskSetupSnapshot(TaskSimulationConfiguration? t, RsTask task) => t == null
        ? new { task = task.Name, configured = false }
        : new { task = task.Name, configured = true, active = t.Active, entryPoint = t.EntryPoint, runMode = t.RunMode };

    private static object SimulationSetupSnapshot(Station station)
    {
        var cfg = ActiveSimulationConfiguration(station);
        return new
        {
            stationId = station.UniqueId,
            configuration = cfg.Name,
            controllers = station.VirtualControllers.Select(c =>
            {
                var cc = cfg.ControllerConfigurations[c];
                return new
                {
                    controllerId = c.UniqueId, name = c.Name, configured = cc != null,
                    autoStartProgram = cc?.AutoStartProgram, autoStopSimulation = cc?.AutoStopSimulation, runMode = cc?.RunMode,
                    tasks = c.Tasks.Select(t => TaskSetupSnapshot(cc?.TaskConfigurations[t] ?? cfg.TaskConfigurations[t], t)).ToArray()
                };
            }).ToArray()
        };
    }

    // GET /api/simulation/setup
    private static object ReadSimulationSetup(Station station) => SimulationSetupSnapshot(station);

    // POST /api/simulation/setup: stationId, controllerId, taskName?, active?, entryPoint?, autoStartProgram?
    private static object SetSimulationSetup(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "controllerId", "taskName", "active", "entryPoint", "autoStartProgram");
        RequireEditableStation(station, r.Text("stationId"));
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        var cfg = ActiveSimulationConfiguration(station);
        var cc = cfg.ControllerConfigurations[controller] ?? throw new SceneConflictException("Controller is not in the simulation configuration");
        var active = r.OptBool("active");
        var entry = r.OptText("entryPoint", 32);
        var autoStart = r.OptBool("autoStartProgram");
        if (active == null && entry == null && autoStart == null) throw new BadRequestException("Nothing to change");
        var taskName = r.OptText("taskName", 32) ?? "T_ROB1";
        var task = controller.Tasks.FirstOrDefault(t => string.Equals(t.Name, taskName, StringComparison.OrdinalIgnoreCase))
            ?? throw new SceneConflictException($"Task '{taskName}' not found");
        InUndoStep("Simulation setup", () =>
        {
            if (autoStart != null) cc.AutoStartProgram = autoStart.Value;
            if (active != null || entry != null)
            {
                var t = cc.TaskConfigurations[task] ?? cfg.TaskConfigurations[task]
                    ?? throw new SceneConflictException("Task is not in the simulation configuration");
                if (active != null) t.Active = active.Value;
                if (entry != null) t.EntryPoint = entry;
            }
            return 0;
        });
        return new { saved = false, setup = SimulationSetupSnapshot(station) };
    }

    // GET /api/controllers/eventlog?controllerId=...&count=...: newest messages of the controller event log.
    private static object ReadControllerEventLog(Station station, string? json)
    {
        if (json == null) throw new BadRequestException("Give controllerId");
        var r = StrictJson.Parse(json, "controllerId", "count");
        var controller = FindObject<VirtualController>(station, r.Id("controllerId"), "Controller");
        int count = 30;
        if (r.Has("count") && (!int.TryParse(r.Text("count", 4), out count) || count < 1 || count > 200))
            throw new BadRequestException("count must be 1..200");
        using var connection = ConnectVirtual(controller);
        var category = connection.EventLog.GetCategory(CategoryType.Common);
        var messages = new List<EventLogMessage>();
        foreach (EventLogMessage m in category.Messages) messages.Add(m);
        var newest = messages.OrderByDescending(m => m.SequenceNumber).Take(count).Select(m => new
        {
            sequence = m.SequenceNumber, number = m.Number, type = m.Type.ToString(), timestamp = m.Timestamp,
            category = m.CategoryType.ToString(), title = m.Title, body = m.Body
        }).ToArray();
        return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name, total = messages.Count, messages = newest };
    }
}
