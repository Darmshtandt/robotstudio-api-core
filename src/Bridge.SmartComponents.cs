using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.Drawing;
using System.Text.Json;

namespace RobotStudioApiCore;

// Smart Components and Station Logic: containers, properties, signals,
// I/O connections, property bindings and manual signal changes (I/O simulator).
public static partial class Bridge
{
    private static object ConnectionSnapshot(IOConnection c) => new
    {
        sourceId = c.SourceObject?.UniqueId, source = c.SourceObject?.Name, sourceSignal = c.SourceSignal,
        targetId = c.TargetObject?.UniqueId, target = c.TargetObject?.Name, targetSignal = c.TargetSignal, allowCycle = c.AllowCycle
    };

    private static object BindingSnapshot(PropertyBinding b) => new
    {
        sourceId = b.SourceObject?.UniqueId, source = b.SourceObject?.Name, sourceProperty = b.SourceProperty,
        targetId = b.TargetObject?.UniqueId, target = b.TargetObject?.Name, targetProperty = b.TargetProperty
    };

    private static object ReadSmartComponents(Station station) => new
    {
        stationId = station.UniqueId,
        stationSignals = station.IOSignals.Select(s => new { name = s.Name, type = s.SignalType.ToString(), value = SmartValue(s.Value) }).ToArray(),
        stationConnections = station.Connections.Select(ConnectionSnapshot).ToArray(),
        stationBindings = station.Bindings.Select(BindingSnapshot).ToArray(),
        components = station.GetAllObjects().OfType<SmartComponent>().Select(c => new
        {
            snapshot = SmartSnapshot(c), parentId = c.Parent?.UniqueId, parent = c.Parent?.Name,
            connections = c.Connections.Select(ConnectionSnapshot).ToArray(),
            bindings = c.Bindings.Select(BindingSnapshot).ToArray()
        }).ToArray()
    };

    private static object CreateSmartComponent(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "name", "parentId");
        RequireEditableStation(station, r.Text("stationId"));
        var name = r.Text("name", 64);
        SmartComponent? parent = r.OptId("parentId") is { } pid ? FindObject<SmartComponent>(station, pid, "Parent Smart Component") : null;
        if (parent == null) RequireUniqueRootName(station, name);
        else if (parent.GraphicComponents.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException($"Name '{name}' is already used in the parent Smart Component");
        return InUndoStep("create smart component", () =>
        {
            var component = new SmartComponent { Name = name };
            if (parent != null) parent.GraphicComponents.Add(component);
            else station.GraphicComponents.Add(component);
            return new { stationId = station.UniqueId, objectId = component.UniqueId, name = component.Name, saved = false };
        });
    }

    private static object SetSmartProperties(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "componentId", "properties");
        RequireEditableStation(station, r.Text("stationId"));
        var component = FindObject<SmartComponent>(station, r.Id("componentId"), "Smart Component");
        InUndoStep("set smart component properties", () => { ApplyProperties(station, component, r); return 0; });
        return new { stationId = station.UniqueId, component = SmartSnapshot(component), saved = false };
    }

    private static void ApplyProperties(Station station, SmartComponent component, StrictJson r)
    {
        foreach (var (name, value) in r.Map("properties", 64))
        {
            var property = component.Properties.FirstOrDefault(p => p.Name == name)
                ?? throw new BadRequestException($"Property '{name}' not found on {component.Name}");
            var converted = ConvertPropertyValue(station, property.ValueType, value, name);
            var info = property.TrySetValue(converted);
            if (!info.Success) throw new SceneConflictException($"Property '{name}' rejected: {info.ErrorMessage}");
        }
    }

    private static object? ConvertPropertyValue(Station station, Type type, JsonElement value, string name)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (typeof(ProjectObject).IsAssignableFrom(type))
        {
            if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id)) throw new BadRequestException($"{name}: expected object id");
            var obj = FindObject(station, id, name);
            return type.IsInstanceOfType(obj) ? obj : throw new SceneConflictException($"{name}: object is not a {type.Name}");
        }
        if (type == typeof(bool)) return value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new BadRequestException($"{name}: expected bool") };
        if (type == typeof(string)) return value.ValueKind == JsonValueKind.String ? value.GetString() : throw new BadRequestException($"{name}: expected string");
        if (type == typeof(double)) return StrictJson.Number(value, name);
        if (type == typeof(float)) return (float)StrictJson.Number(value, name);
        if (type == typeof(int)) return (int)StrictJson.Number(value, name, int.MaxValue);
        if (type == typeof(Vector3)) return new Vector3(StrictJson.Vector(value, name));
        if (type == typeof(Color))
        {
            var c = StrictJson.Vector(value, name, 3, 255);
            return Color.FromArgb((int)c[0], (int)c[1], (int)c[2]);
        }
        if (type.IsEnum)
        {
            if (value.ValueKind != JsonValueKind.String || !Enum.TryParse(type, value.GetString(), true, out var e)) throw new BadRequestException($"{name}: expected one of {string.Join(",", Enum.GetNames(type))}");
            return e;
        }
        throw new BadRequestException($"{name}: property type {type.FullName} is not supported");
    }

    private static object AddSmartSignals(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "componentId", "signals");
        RequireEditableStation(station, r.Text("stationId"));
        var owner = FindObject(station, r.Id("componentId"), "Signal owner");
        var signals = (owner as IHasIOSignals)?.IOSignals ?? throw new SceneConflictException("Object cannot own signals");
        var requested = r.Objects("signals", 32, "name", "type", "autoReset");
        InUndoStep("add signals", () =>
        {
            foreach (var s in requested)
            {
                var name = s.Text("name", 64);
                if (!IOSignal.IsValidName(name) || signals.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new SceneConflictException($"Signal name '{name}' is invalid or already used");
                var type = Enum.Parse<IOSignalType>(s.Enum("type", Enum.GetNames<IOSignalType>()));
                var signal = new IOSignal(name, type);
                if (s.OptBool("autoReset") is { } autoReset) signal.AutoReset = autoReset;
                signals.Add(signal);
            }
            return 0;
        });
        return new { stationId = station.UniqueId, ownerId = owner.UniqueId,
            signals = signals.Select(x => new { name = x.Name, type = x.SignalType.ToString(), value = SmartValue(x.Value) }).ToArray(), saved = false };
    }

    private static object AddConnection(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "ownerId", "sourceId", "sourceSignal", "targetId", "targetSignal", "allowCycle");
        RequireEditableStation(station, r.Text("stationId"));
        var owner = r.OptId("ownerId") is { } oid ? FindObject(station, oid, "Owner") : station;
        var connections = (owner as IHasIOConnections)?.Connections ?? throw new SceneConflictException("Owner cannot hold I/O connections");
        var source = FindObject(station, r.Id("sourceId"), "Source");
        var target = FindObject(station, r.Id("targetId"), "Target");
        var sourceSignal = r.Text("sourceSignal", 64);
        var targetSignal = r.Text("targetSignal", 64);
        if (connections.Any(c => c.SourceObject == source && c.SourceSignal == sourceSignal && c.TargetObject == target && c.TargetSignal == targetSignal))
            throw new SceneConflictException("Connection already exists");
        var connection = InUndoStep("add I/O connection", () =>
        {
            var c = new IOConnection(source, sourceSignal, target, targetSignal, r.OptBool("allowCycle") ?? false);
            connections.Add(c);
            return c;
        });
        return new { stationId = station.UniqueId, ownerId = owner.UniqueId, connection = ConnectionSnapshot(connection), saved = false };
    }

    private static object AddBinding(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "ownerId", "sourceId", "sourceProperty", "targetId", "targetProperty");
        RequireEditableStation(station, r.Text("stationId"));
        var owner = r.OptId("ownerId") is { } oid ? FindObject(station, oid, "Owner") : station;
        var bindings = (owner as IHasPropertyBindings)?.Bindings ?? throw new SceneConflictException("Owner cannot hold property bindings");
        var source = FindObject(station, r.Id("sourceId"), "Source");
        var target = FindObject(station, r.Id("targetId"), "Target");
        var binding = InUndoStep("add property binding", () =>
        {
            var b = new PropertyBinding(source, r.Text("sourceProperty", 64), target, r.Text("targetProperty", 64));
            bindings.Add(b);
            return b;
        });
        return new { stationId = station.UniqueId, ownerId = owner.UniqueId, binding = BindingSnapshot(binding), saved = false };
    }

    // Manual signal change, like the I/O Simulator window: for testing Smart Components.
    private static object SetSignal(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "objectId", "signal", "value", "pulse");
        if (r.Text("stationId") != station.UniqueId) throw new SceneConflictException("Active station changed; refresh status");
        var owner = FindObject(station, r.Id("objectId"), "Signal owner");
        var name = r.Text("signal", 64);
        var signal = ((owner as IHasIOSignals)?.IOSignals ?? throw new SceneConflictException("Object has no signals"))
            .FirstOrDefault(s => s.Name == name) ?? throw new SceneConflictException($"Signal '{name}' not found");
        if (r.OptBool("pulse") == true) signal.Pulse();
        else
        {
            var number = r.Number("value", 1e9);
            object value = signal.GetValueType() == typeof(double) ? number : (object)(int)number;
            var info = signal.TrySetValue(value);
            if (!info.Success) throw new SceneConflictException($"Signal value rejected: {info.ErrorMessage}");
        }
        return new { stationId = station.UniqueId, objectId = owner.UniqueId, signal = signal.Name, value = SmartValue(signal.Value) };
    }

    // POST /api/connections/delete and /api/bindings/delete: remove one I/O connection / property binding
    // (same fields as when it was added; ownerId omitted = Station Logic).
    private static object DeleteConnection(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "ownerId", "sourceId", "sourceSignal", "targetId", "targetSignal");
        RequireEditableStation(station, r.Text("stationId"));
        var owner = r.OptId("ownerId") is { } oid ? FindObject(station, oid, "Owner") : station;
        var connections = (owner as IHasIOConnections)?.Connections ?? throw new SceneConflictException("Owner cannot hold I/O connections");
        var source = FindObject(station, r.Id("sourceId"), "Source");
        var target = FindObject(station, r.Id("targetId"), "Target");
        var sourceSignal = r.Text("sourceSignal", 64);
        var targetSignal = r.Text("targetSignal", 64);
        var found = connections.Where(c => ReferenceEquals(c.SourceObject, source) && c.SourceSignal == sourceSignal &&
            ReferenceEquals(c.TargetObject, target) && c.TargetSignal == targetSignal).ToArray();
        if (found.Length == 0) throw new SceneConflictException("Connection not found");
        InUndoStep("delete I/O connection", () => { foreach (var c in found) connections.Remove(c); return 0; });
        return new { stationId = station.UniqueId, ownerId = owner.UniqueId, deleted = found.Length, saved = false };
    }

    private static object DeleteBinding(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "ownerId", "sourceId", "sourceProperty", "targetId", "targetProperty");
        RequireEditableStation(station, r.Text("stationId"));
        var owner = r.OptId("ownerId") is { } oid ? FindObject(station, oid, "Owner") : station;
        var bindings = (owner as IHasPropertyBindings)?.Bindings ?? throw new SceneConflictException("Owner cannot hold property bindings");
        var source = FindObject(station, r.Id("sourceId"), "Source");
        var target = FindObject(station, r.Id("targetId"), "Target");
        var sp = r.Text("sourceProperty", 64);
        var tp = r.Text("targetProperty", 64);
        var found = bindings.Where(b => ReferenceEquals(b.SourceObject, source) && b.SourceProperty == sp &&
            ReferenceEquals(b.TargetObject, target) && b.TargetProperty == tp).ToArray();
        if (found.Length == 0) throw new SceneConflictException("Binding not found");
        InUndoStep("delete property binding", () => { foreach (var b in found) bindings.Remove(b); return 0; });
        return new { stationId = station.UniqueId, ownerId = owner.UniqueId, deleted = found.Length, saved = false };
    }
}
