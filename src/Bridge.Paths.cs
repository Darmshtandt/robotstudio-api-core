using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static object ReadPaths(Station station) => new
    {
        stationId = station.UniqueId.ToString(),
        paths = station.VirtualControllers.SelectMany(c => c.Tasks)
            .SelectMany(task => task.PathProcedures.Select(path => PathSnapshot(task, path))).ToArray()
    };

    private static object PathSnapshot(RsTask task, RsPathProcedure path) => new
    {
        pathId = path.UniqueId.ToString(), name = path.Name,
        taskId = task.UniqueId.ToString(), robotId = task.Mechanism?.UniqueId.ToString(),
        synchronize = path.Synchronize,
        instructions = path.Instructions.Select(instruction => new
        {
            instructionId = instruction.UniqueId.ToString(), name = instruction.Name,
            targetIds = instruction is RsMoveInstruction move
                ? task.Targets.Where(t => t.RobTarget.Name == move.GetToPointArgument()?.Value &&
                    t.WorkObject.Name == move.GetWObjArgument()?.Value)
                    .Select(t => t.UniqueId.ToString()).ToArray() : Array.Empty<string>(),
            arguments = instruction.InstructionArguments.Select(a => new { name = a.Name, value = a.Value }).ToArray()
        }).ToArray()
    };

    private static object CreatePath(Station station, PathRequest request)
    {
        RequireEditableStation(station, request.StationId);
        var task = FindRobotTask(station, request.RobotId, request.TaskId);
        if (!task.IsValidRapidNameInTaskScope(request.Name) ||
            task.PathProcedures.Any(p => string.Equals(p.Name, request.Name, StringComparison.OrdinalIgnoreCase)) ||
            task.DataDeclarations.Any(d => string.Equals(d.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Path name is invalid or already used in the task");
        var tools = TaskTools(task).Where(t => request.ToolId is { } toolId
            ? Guid.Parse(t.UniqueId) == toolId : t.Name == "tool0").ToArray();
        if (tools.Length != 1 || !tools[0].RobotHold)
            throw new SceneConflictException("Select one robot-held tool from this task; default is tool0");
        var targets = request.Steps.Select(step =>
        {
            var matches = task.Targets.Where(t => Guid.Parse(t.UniqueId.ToString()) == step.TargetId).ToArray();
            if (matches.Length != 1 || matches[0].WorkObject.RobotHold || !matches[0].WorkObject.UserFrameProgrammed ||
                task.Targets.Count(t => t.RobTarget.Name == matches[0].RobTarget.Name && t.WorkObject.Name == matches[0].WorkObject.Name) != 1)
                throw new SceneConflictException("Each target must resolve uniquely in the selected task with a fixed workobject");
            return matches[0];
        }).ToArray();

        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create path");
        try
        {
            var path = new RsPathProcedure(request.Name) { Synchronize = false, Visible = true, ShowName = true };
            task.PathProcedures.Add(path);
            for (int i = 0; i < targets.Length; i++)
            {
                var step = request.Steps[i];
                var target = targets[i];
                var move = new RsMoveInstruction(task, "Move", "Default",
                    step.Motion == "MoveL" ? MotionType.Linear : MotionType.Joint,
                    target.WorkObject.Name, target.RobTarget.Name, tools[0].Name);
                path.Instructions.Add(move);
                var speed = move.InstructionArguments.SingleOrDefault(a => a.Name == "Speed");
                var zone = move.InstructionArguments.SingleOrDefault(a => a.Name == "Zone");
                if (speed == null || zone == null) throw new SceneConflictException("Move template must expose Speed and Zone arguments");
                speed.Value = step.Speed;
                zone.Value = step.Zone;
            }
            return new { stationId = request.StationId, path = PathSnapshot(task, path), saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
