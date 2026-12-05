using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private const string ToolBodyKey = "RobotStudioApiCore.ToolBodyId";

    private static void RequireEditableStation(Station station, string stationId)
    {
        if (station.UniqueId.ToString() != stationId)
            throw new SceneConflictException("Active station changed; refresh status");
        if (station.Name.StartsWith("ST_Palletizing_80", StringComparison.OrdinalIgnoreCase) ||
            System.IO.Path.GetFileNameWithoutExtension(station.FileInfo?.FullName ?? "").StartsWith("ST_Palletizing_80", StringComparison.OrdinalIgnoreCase))
            throw new SceneConflictException("Protected station");
        if (Simulator.State is not (SimulationState.Init or SimulationState.Ready or SimulationState.Stopped))
            throw new SceneConflictException("Station editing requires an inactive simulator");
    }

    private static RsTask FindRobotTask(Station station, Guid robotId, Guid taskId)
    {
        var tasks = station.VirtualControllers.Where(c => c.MappingState == ControllerMappingState.Mapped)
            .SelectMany(c => c.Tasks).Where(t => Guid.Parse(t.UniqueId.ToString()) == taskId && t.IsMotionTask &&
                t.Mechanism is { MechanismType: MechanismType.Robot } robot && Guid.Parse(robot.UniqueId.ToString()) == robotId).ToArray();
        if (tasks.Length != 1) throw new SceneConflictException("Select one mapped robot motion task");
        return tasks[0];
    }

    private static IEnumerable<RsToolData> TaskTools(RsTask task) => task.DataDeclarations.OfType<RsToolData>()
        .Concat(task.ActiveTool is { } active ? [active] : Array.Empty<RsToolData>()).DistinctBy(t => t.UniqueId);

    private static object ReadTools(Station station) => new
    {
        stationId = station.UniqueId.ToString(),
        units = new { translation = "m", angles = "rad", mass = "kg", inertia = "kg*m^2" },
        tools = station.VirtualControllers.SelectMany(c => c.Tasks)
            .SelectMany(task => TaskTools(task).Select(tool => ToolSnapshot(station, task, tool))).ToArray()
    };

    private static object ToolSnapshot(Station station, RsTask task, RsToolData tool)
    {
        var pose = tool.Frame.Matrix;
        var rotation = pose.EulerZYX;
        var load = tool.LoadData;
        var bodyId = tool.Attributes.TryGetValue<string>(ToolBodyKey, out var storedId) ? storedId : null;
        var attachments = station.Attachments.Where(a => a.AttachmentChild?.UniqueId == bodyId).ToArray();
        return new
        {
            toolId = tool.UniqueId, name = tool.Name, taskId = task.UniqueId, robotId = task.Mechanism?.UniqueId,
            robotHold = tool.RobotHold, synchronize = tool.Synchronize,
            tcp = new { translation = new[] { pose.t.x, pose.t.y, pose.t.z }, rotation = new[] { rotation.x, rotation.y, rotation.z } },
            load = new { mass = load.Mass, cog = new[] { load.Cog.x, load.Cog.y, load.Cog.z },
                axesOfMoment = new[] { load.Aom.q1, load.Aom.q2, load.Aom.q3, load.Aom.q4 },
                inertia = new[] { load.Inertia.x, load.Inertia.y, load.Inertia.z } },
            bodyId, attachmentIds = attachments.Select(a => a.UniqueId).ToArray(),
            attachmentParentIds = attachments.Select(a => a.AttachmentParent?.UniqueId).ToArray()
        };
    }

    private static object CreateTool(Station station, ToolRequest request)
    {
        RequireEditableStation(station, request.StationId);
        var task = FindRobotTask(station, request.RobotId, request.TaskId);
        var robot = task.Mechanism;
        if (!task.IsValidRapidNameInTaskScope(request.Name) ||
            task.DataDeclarations.Any(d => string.Equals(d.Name, request.Name, StringComparison.OrdinalIgnoreCase)) ||
            task.PathProcedures.Any(p => string.Equals(p.Name, request.Name, StringComparison.OrdinalIgnoreCase)) ||
            TaskTools(task).Any(t => string.Equals(t.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Tool name is invalid or already used in the task");
        var flanges = robot.GetFlanges();
        if (flanges.Length != 1 || station.Attachments.Any(a => a.AttachmentParent?.UniqueId == flanges[0].Link.UniqueId))
            throw new SceneConflictException("Select a robot with one empty flange");
        RequireStoppedController(task);

        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create flange tool");
        try
        {
            var tool = new RsToolData { Name = request.Name, RobotHold = true, Synchronize = false, Visible = true, ShowName = true };
            tool.Frame.Matrix = new Matrix4(new Vector3(request.Translation), new Vector3(request.Rotation));
            tool.LoadData = new RsLoadData(request.Mass, new Vector3(request.Cog),
                new Quaternion(request.AxesOfMoment[0], request.AxesOfMoment[1], request.AxesOfMoment[2], request.AxesOfMoment[3]),
                new Vector3(request.Inertia));
            task.DataDeclarations.Add(tool);
            var body = new Part { Name = request.Name + "_Body" };
            body.Bodies.Add(Body.CreateSolidBox(Matrix4.Identity, new Vector3(request.BodySize)));
            station.GraphicComponents.Add(body);
            if (!robot.AttachToFlange(body, true, Matrix4.Identity))
                throw new SceneConflictException("Tool body could not be attached to the flange");
            var attachments = station.Attachments.Where(a => a.AttachmentChild?.UniqueId == body.UniqueId &&
                a.AttachmentParent?.UniqueId == flanges[0].Link.UniqueId).ToArray();
            if (attachments.Length != 1) throw new SceneConflictException("Tool flange attachment was not confirmed");
            tool.Attributes.Add(ToolBodyKey, body.UniqueId);
            return new { stationId = request.StationId, tool = ToolSnapshot(station, task, tool), saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
