using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private const string GripperSchemaKey = "RobotStudioApiCore.GripperSchema";
    private const string GripperSchema = "abb-attacher-detacher-v1";
    private const string GripperToolKey = "RobotStudioApiCore.GripperToolId";
    private const string GripperTaskKey = "RobotStudioApiCore.GripperTaskId";

    private static bool IsCoreGripper(SmartComponent component) =>
        component.Attributes.TryGetValue<string>(GripperSchemaKey, out var schema) && schema == GripperSchema;

    private static object? SmartValue(object? value) => value switch
    {
        null => null,
        ProjectObject obj => new { objectId = obj.UniqueId },
        Vector3 v => new[] { v.x, v.y, v.z },
        bool or string or int or double => value,
        _ => new { unsupportedType = value.GetType().FullName }
    };

    private static object SmartSnapshot(SmartComponent component) => new
    {
        componentId = component.UniqueId, name = component.Name,
        codeBehindStatus = component.CodeBehindStatus.ToString(),
        properties = component.Properties.Select(p => new { name = p.Name, type = p.ValueType.FullName, value = SmartValue(p.Value) }).ToArray(),
        signals = component.IOSignals.Select(s => new { name = s.Name, type = s.SignalType.ToString(), value = SmartValue(s.Value), autoReset = s.AutoReset }).ToArray()
    };

    private static object GripperSnapshot(Station station, SmartComponent component)
    {
        var body = component.Properties.SingleOrDefault(p => p.Name == "ToolBody")?.Value as Part;
        var product = component.Properties.SingleOrDefault(p => p.Name == "Product")?.Value as Part;
        component.Attributes.TryGetValue<string>(GripperToolKey, out var toolId);
        component.Attributes.TryGetValue<string>(GripperTaskKey, out var taskId);
        return new
        {
            gripperId = component.UniqueId, name = component.Name, schema = GripperSchema, toolId, taskId,
            bodyId = body?.UniqueId, productId = product?.UniqueId,
            holdingProduct = body != null && product != null && station.Attachments.Any(a => a.AttachmentParent?.UniqueId == body.UniqueId && a.AttachmentChild?.UniqueId == product.UniqueId),
            executionApiAvailable = false,
            component = SmartSnapshot(component),
            children = component.GraphicComponents.OfType<SmartComponent>().Select(SmartSnapshot).ToArray(),
            connections = component.Connections.Select(c => new { sourceId = c.SourceObject?.UniqueId, sourceSignal = c.SourceSignal,
                targetId = c.TargetObject?.UniqueId, targetSignal = c.TargetSignal }).ToArray(),
            bindings = component.Bindings.Select(b => new { sourceId = b.SourceObject?.UniqueId, sourceProperty = b.SourceProperty,
                targetId = b.TargetObject?.UniqueId, targetProperty = b.TargetProperty }).ToArray()
        };
    }

    private static object ReadGrippers(Station station) => new
    {
        stationId = station.UniqueId,
        grippers = station.GetAllObjects().OfType<SmartComponent>().Where(IsCoreGripper).Select(c => GripperSnapshot(station, c)).ToArray()
    };

    private static (RsTask Task, Part Body, Part? Product) ValidateGripper(Station station, GripperRequest request)
    {
        RequireEditableStation(station, request.StationId);
        var task = FindRobotTask(station, request.RobotId, request.TaskId);
        RequireStoppedController(task);
        var tool = TaskTools(task).SingleOrDefault(t => Guid.Parse(t.UniqueId) == request.ToolId);
        if (tool == null || !tool.RobotHold || !tool.Attributes.TryGetValue<string>(ToolBodyKey, out var bodyId))
            throw new SceneConflictException("Select an API-created robot-held tool from this task");
        var body = station.GetAllObjects().OfType<Part>().SingleOrDefault(p => p.UniqueId == bodyId);
        var flanges = task.Mechanism.GetFlanges();
        if (body == null || flanges.Length != 1 || station.Attachments.Count(a => a.AttachmentChild?.UniqueId == bodyId &&
                a.AttachmentParent?.UniqueId == flanges[0].Link.UniqueId) != 1 ||
            station.Attachments.Any(a => a.AttachmentParent?.UniqueId == bodyId))
            throw new SceneConflictException("Tool must have an empty body attached to its robot flange");
        if (station.GetAllObjects().OfType<SmartComponent>().Any(c => string.Equals(c.Name, request.Name, StringComparison.OrdinalIgnoreCase) ||
                (IsCoreGripper(c) && c.Attributes.TryGetValue<string>(GripperToolKey, out var usedTool) &&
                    Guid.TryParse(usedTool, out var usedId) && usedId == request.ToolId)))
            throw new SceneConflictException("Gripper name or tool is already in use");
        Part? product = null;
        if (request.ProductId is { } productId)
        {
            product = station.GraphicComponents.OfType<Part>().SingleOrDefault(p => Guid.Parse(p.UniqueId) == productId);
            var toolBodies = station.VirtualControllers.SelectMany(c => c.Tasks).SelectMany(TaskTools)
                .Select(t => t.Attributes.TryGetValue<string>(ToolBodyKey, out var id) ? id : null).ToHashSet();
            if (product == null || product.IsTransient || !product.HasGeometry || toolBodies.Contains(product.UniqueId) ||
                station.Attachments.Any(a => a.AttachmentChild?.UniqueId == product.UniqueId || a.AttachmentParent?.UniqueId == product.UniqueId))
                throw new SceneConflictException("Product must be an unattached permanent root Part with geometry, separate from tool bodies");
        }
        return (task, body, product);
    }

    private static async Task<SmartComponent> LoadGripperPrimitive(string name)
    {
        var bin = Path.GetDirectoryName(typeof(Station).Assembly.Location) ?? throw new InvalidOperationException("SDK location unavailable");
        var path = Path.GetFullPath(Path.Combine(bin, "..", "ABB Library", "Components", name + ".rslib"));
        if (!File.Exists(path)) throw new SceneConflictException("Required ABB Smart Component library is unavailable");
        var library = await GraphicComponentLibrary.LoadAsync(path, true);
        if (library.RootComponent.CopyInstance() is not SmartComponent component)
            throw new SceneConflictException("ABB library must contain a Smart Component");
        // Verify installed component interfaces instead of assigning CodeBehindLocation.
        foreach (var signal in component.IOSignals)
            if (Convert.ToDouble(signal.Value) != 0) throw new SceneConflictException("ABB primitive has nonzero initial signals");
        var properties = name switch
        {
            "Attacher" => new[] { "Parent", "Child", "Mount" },
            "Detacher" => new[] { "Child", "KeepPosition" },
            _ => new[] { "Operator", "Delay" }
        };
        var inputs = name == "LogicGate" ? new[] { "InputA", "InputB" } : new[] { "Execute" };
        var output = name == "LogicGate" ? "Output" : "Executed";
        if (properties.Any(p => !component.Properties.Any(actual => actual.Name == p && !actual.ReadOnly)) ||
            inputs.Any(s => !component.IOSignals.Any(actual => actual.Name == s && actual.SignalType == IOSignalType.DigitalInput)) ||
            !component.IOSignals.Any(s => s.Name == output && s.SignalType == IOSignalType.DigitalOutput))
            throw new SceneConflictException("Installed ABB primitive interface is incompatible");
        return component;
    }

    private static async Task<object> CreateGripper(Station station, GripperRequest request)
    {
        ValidateGripper(station, request);
        var attach = await LoadGripperPrimitive("Attacher");
        var detach = await LoadGripperPrimitive("Detacher");
        var gripGate = await LoadGripperPrimitive("LogicGate");
        var releaseGate = await LoadGripperPrimitive("LogicGate");
        if (!ReferenceEquals(Station.ActiveStation, station)) throw new SceneConflictException("Active station changed during library load");
        var (_, body, product) = ValidateGripper(station, request);
        var attachmentsBefore = station.Attachments.Select(a => a.UniqueId).ToHashSet();
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: prepare Smart Component gripper");
        try
        {
            var gripper = new SmartComponent { Name = request.Name };
            station.GraphicComponents.Add(gripper);
            attach.Name = "Attach"; detach.Name = "Detach"; gripGate.Name = "GripGate"; releaseGate.Name = "ReleaseGate";
            foreach (var child in new[] { attach, detach, gripGate, releaseGate }) gripper.GraphicComponents.Add(child);
            var toolProperty = new DynamicProperty("ToolBody", typeof(GraphicComponent).FullName);
            var productProperty = new DynamicProperty("Product", typeof(GraphicComponent).FullName);
            gripper.Properties.Add(toolProperty); gripper.Properties.Add(productProperty);
            toolProperty.Value = body;
            if (product != null) productProperty.Value = product;
            foreach (var name in new[] { "diEnabled", "diGrip", "diRelease", "doGripExecuted", "doReleaseExecuted" })
            {
                var input = name.StartsWith("di", StringComparison.Ordinal);
                var signal = new IOSignal(name, input ? IOSignalType.DigitalInput : IOSignalType.DigitalOutput) { AutoReset = name != "diEnabled" };
                gripper.IOSignals.Add(signal);
                signal.Value = 0;
            }
            attach.Properties["Mount"].Value = false;
            detach.Properties["KeepPosition"].Value = true;
            gripGate.Properties["Operator"].Value = "AND"; releaseGate.Properties["Operator"].Value = "AND";
            foreach (var gate in new[] { gripGate, releaseGate }) gate.Properties["Delay"].Value = 0.0;
            gripper.Bindings.Add(new PropertyBinding(gripper, "ToolBody", attach, "Parent"));
            gripper.Bindings.Add(new PropertyBinding(gripper, "Product", attach, "Child"));
            gripper.Bindings.Add(new PropertyBinding(gripper, "Product", detach, "Child"));
            // Binding registration alone need not propagate the source's initial
            // value. Initialize through the public SDK while Execute stays low.
            foreach (var binding in gripper.Bindings) binding.Update();
            if ((attach.Properties["Parent"].Value as ProjectObject)?.UniqueId != body.UniqueId ||
                (attach.Properties["Child"].Value as ProjectObject)?.UniqueId != product?.UniqueId ||
                (detach.Properties["Child"].Value as ProjectObject)?.UniqueId != product?.UniqueId)
                throw new SceneConflictException("Prepared bindings did not initialize action object references");
            gripper.Connections.Add(new IOConnection(gripper, "diEnabled", gripGate, "InputA"));
            gripper.Connections.Add(new IOConnection(gripper, "diGrip", gripGate, "InputB"));
            gripper.Connections.Add(new IOConnection(gripGate, "Output", attach, "Execute"));
            gripper.Connections.Add(new IOConnection(gripper, "diEnabled", releaseGate, "InputA"));
            gripper.Connections.Add(new IOConnection(gripper, "diRelease", releaseGate, "InputB"));
            gripper.Connections.Add(new IOConnection(releaseGate, "Output", detach, "Execute"));
            gripper.Connections.Add(new IOConnection(attach, "Executed", gripper, "doGripExecuted"));
            gripper.Connections.Add(new IOConnection(detach, "Executed", gripper, "doReleaseExecuted"));
            gripper.Attributes.Add(GripperSchemaKey, GripperSchema);
            gripper.Attributes.Add(GripperToolKey, request.ToolId.ToString("B"));
            gripper.Attributes.Add(GripperTaskKey, request.TaskId.ToString("B"));
            if (new[] { gripper, attach, detach, gripGate, releaseGate }.SelectMany(c => c.IOSignals).Any(s => Convert.ToDouble(s.Value) != 0))
                throw new SceneConflictException("Prepared gripper must have all signals low");
            if (!attachmentsBefore.SetEquals(station.Attachments.Select(a => a.UniqueId)))
                throw new SceneConflictException("Preparation must not change attachments");
            return new { stationId = station.UniqueId, gripper = GripperSnapshot(station, gripper), saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
