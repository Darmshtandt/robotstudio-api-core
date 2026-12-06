using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static object CreatePrimitive(Station station, PrimitiveRequest request)
    {
        RequireEditableStation(station, request.StationId);
        foreach (var controller in station.VirtualControllers)
        {
            var observed = ObserveController(controller);
            if (!observed.Available || observed.Rapid != "Stopped" || observed.MotorsOn != false)
                throw new SceneConflictException("Primitive creation requires confirmed stopped RAPID and MotorsOff on every station controller");
        }
        if (station.GraphicComponents.Any(c => string.Equals(c.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Part name is already used at station root");
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create primitive part");
        try
        {
            var part = new Part { Name = request.Name };
            station.GraphicComponents.Add(part);
            var body = request.Shape switch
            {
                "box" when request.Size is { } size => Body.CreateSolidBox(Matrix4.Identity, new Vector3(size)),
                "cylinder" when request.Radius is { } radius && request.Height is { } height => Body.CreateSolidCylinder(Matrix4.Identity, radius, height),
                "sphere" when request.Radius is { } radius => Body.CreateSolidSphere(new Vector3(0, 0, 0), radius),
                _ => throw new InvalidOperationException("Invalid validated primitive")
            };
            part.Bodies.Add(body);
            part.Transform.GlobalMatrix = new Matrix4(new Vector3(request.Translation), new Vector3(request.Rotation));
            if (!part.HasGeometry) throw new InvalidOperationException("Primitive geometry was not created");
            var response = new { stationId = station.UniqueId, objectId = part.UniqueId, name = part.Name,
                shape = request.Shape, translation = request.Translation, rotation = request.Rotation, saved = false };
            ManagedParts[part.UniqueId] = (station, part);
            return response;
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
