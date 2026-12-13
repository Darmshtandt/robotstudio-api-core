using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using ABB.Robotics.RobotStudio.Stations.Forms;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

// Station-building operations: screenshot/view, compound parts, geometry import,
// library components, mechanisms, attachments, Smart Components and Station Logic.
// All ABB calls run on the UI thread through the shared queue.
public static partial class Bridge
{
    private sealed class BadRequestException(string message) : Exception(message) { }

    private static async Task HandleExtension(HttpListenerContext context, string route)
    {
        var request = context.Request;
        string? json = null;
        if (request.HttpMethod == "POST")
        {
            int limit = ExtensionRoutes.BodyLimit(route);
            if (request.ContentLength64 <= 0 || request.ContentLength64 > limit ||
                !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
            { await Reply(context, 400, new { error = $"Expected application/json body of 1 to {limit} bytes" }); return; }
            try
            {
                using var reader = new StreamReader(request.InputStream, Encoding.UTF8, false);
                json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
                using var _ = JsonDocument.Parse(json);
            }
            catch (Exception ex) when (ex is JsonException or TimeoutException)
            { await Reply(context, 400, new { error = "Invalid JSON body" }); return; }
        }
        else if (request.Url!.Query.Length > 0)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.Url.Query);
            json = JsonSerializer.Serialize(query.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => query[k]));
        }
        if (Interlocked.Increment(ref pending) > QueueLimit)
        {
            Interlocked.Decrement(ref pending);
            await Reply(context, 503, new { error = "Queue full" });
            return;
        }
        var result = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Enqueue((route, new SceneRequest("", null, null, null, null, null, ExtensionJson: json), result, null, null, null));
        try
        {
            var response = await result.Task.WaitAsync(TimeSpan.FromSeconds(120));
            if (response is byte[] png)
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "image/png";
                context.Response.Headers["Cache-Control"] = "no-store";
                context.Response.ContentLength64 = png.Length;
                await context.Response.OutputStream.WriteAsync(png);
                context.Response.Close();
            }
            else await Reply(context, 200, response);
        }
        catch (TimeoutException)
        {
            result.TrySetCanceled();
            await Reply(context, 503, new { error = "Request timed out; inspect actual state before any retry" });
        }
        catch (Exception ex) when (ex is FormatException or BadRequestException)
        { await Reply(context, 400, new { error = ex.Message }); }
        catch (NoActiveStationException)
        { await Reply(context, 409, new { error = "No active station" }); }
        catch (SceneConflictException ex)
        { await Reply(context, 409, new { error = ex.Message }); }
        catch (Exception ex)
        { await Reply(context, 500, new { error = "Operation failed; inspect actual state before retry", detail = ex.GetType().Name + ": " + ex.Message, at = FailurePoint(ex) }); }
    }

    // Method names only (no file paths), so a 500 says where it failed without leaking machine details.
    private static string FailurePoint(Exception ex)
    {
        var frames = new System.Diagnostics.StackTrace(ex, false).GetFrames();
        return string.Join(" <- ", frames.Take(4).Select(f => f.GetMethod() is { } m ? m.DeclaringType?.Name + "." + m.Name : "?"));
    }

    private static async Task<object> RunExtension(string route, string? json)
    {
        if (route == "/api/screenshot") return Screenshot(json);
        var station = Station.ActiveStation ?? throw new NoActiveStationException();
        if (route == "/api/smartcomponents" && json == null) return ReadSmartComponents(station);
        if (route == "/api/simulation/setup" && json == null) return ReadSimulationSetup(station);
        if (json == null) throw new BadRequestException("Missing body");
        return route switch
        {
            "/api/view" => SetView(station, json),
            "/api/parts/compound" => CreateCompoundPart(station, json),
            "/api/geometry/import" => await ImportGeometry(station, json),
            "/api/library/components" => await AddLibraryComponent(station, json),
            "/api/mechanisms" => CreateMechanism(station, json),
            "/api/tools/from-component" => CreateToolFromComponent(station, json),
            "/api/tools/delete" => DeleteTool(station, json),
            "/api/controllers/panel" => await SetControllerPanel(station, json),
            "/api/controllers/restart" => await RestartController(station, json),
            "/api/controllers/taskframe" => SetTaskFrame(station, json),
            "/api/objects/delete" => DeleteObject(station, json),
            "/api/mechanisms/pose" => await MoveMechanism(station, json),
            "/api/objects/attach" => AttachObject(station, json),
            "/api/objects/detach" => DetachObject(station, json),
            "/api/objects/update" => UpdateObject(station, json),
            "/api/smartcomponents" => CreateSmartComponent(station, json),
            "/api/smartcomponents/properties" => SetSmartProperties(station, json),
            "/api/smartcomponents/signals" => AddSmartSignals(station, json),
            "/api/connections" => AddConnection(station, json),
            "/api/connections/delete" => DeleteConnection(station, json),
            "/api/bindings/delete" => DeleteBinding(station, json),
            "/api/bindings" => AddBinding(station, json),
            "/api/signals/set" => SetSignal(station, json),
            "/api/robots/reach" => await CheckReach(station, json),
            "/api/controllers/config" => await LoadControllerConfig(station, json),
            "/api/controllers/signals" => ReadControllerSignals(station, json),
            "/api/controllers/rapid" => ReadControllerRapid(station, json),
            "/api/controllers/rapid/load" => await LoadRapidModule(station, json),
            "/api/controllers/eventlog" => ReadControllerEventLog(station, json),
            "/api/simulation/setup" => SetSimulationSetup(station, json),
            "/api/station/packandgo" => PackAndGo(station, json),
            _ => throw new BadRequestException("Unknown route")
        };
    }

    // ---------- shared helpers ----------

    private static Matrix4 Pose(double[]? translation, double[]? rotation) =>
        new(new Vector3(translation ?? [0, 0, 0]), new Vector3(rotation ?? [0, 0, 0]));

    private static ProjectObject FindObject(Station station, Guid id, string what = "Object")
    {
        if (Guid.TryParse(station.UniqueId, out var sid) && sid == id) return station;
        var found = station.GetAllObjects().Where(o => Guid.TryParse(o.UniqueId, out var g) && g == id)
            .Concat(station.VirtualControllers.Where(o => Guid.TryParse(o.UniqueId, out var g) && g == id)).FirstOrDefault();
        return found ?? throw new SceneConflictException($"{what} not found in active station");
    }

    private static T FindObject<T>(Station station, Guid id, string what) where T : ProjectObject =>
        FindObject(station, id, what) as T ?? throw new SceneConflictException($"{what} has the wrong type");

    private static void RequireUniqueRootName(Station station, string name)
    {
        if (station.GraphicComponents.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException($"Name '{name}' is already used at station root");
    }

    private static T InUndoStep<T>(string name, Func<T> action)
    {
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: " + name);
        try { return action(); }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static object PoseSnapshot(GraphicComponent component)
    {
        var m = component.Transform.GlobalMatrix;
        return new { translation = new[] { m.t.x, m.t.y, m.t.z }, rotation = new[] { m.EulerZYX.x, m.EulerZYX.y, m.EulerZYX.z } };
    }

    // ---------- view ----------

    private static GraphicControl ActiveView() =>
        GraphicControl.ActiveGraphicControl ?? GraphicControl.GetAllGraphicControls().FirstOrDefault()
        ?? throw new SceneConflictException("No graphics view is open");

    private static byte[] Screenshot(string? json)
    {
        int width = 0, height = 0;
        if (json != null)
        {
            var q = StrictJson.Parse(json, "width", "height");
            if (q.Has("width") != q.Has("height")) throw new BadRequestException("Give both width and height");
            if (q.Has("width"))
            {
                if (!int.TryParse(q.Text("width", 5), out width) || !int.TryParse(q.Text("height", 5), out height) ||
                    width < 64 || height < 64 || width > 4096 || height > 4096) throw new BadRequestException("width/height must be 64..4096");
            }
        }
        var view = ActiveView();
        using var bitmap = width > 0 ? view.ScreenShot(width, height) : view.ScreenShot();
        if (bitmap == null) throw new SceneConflictException("Screenshot unavailable");
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static object SetView(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "lookAt", "lookFrom", "viewAll", "objectId");
        if (r.Text("stationId") != station.UniqueId) throw new SceneConflictException("Active station changed; refresh status");
        // Prefer the 3D view that shows this station; GraphicControl.ViewAll and a null Camera
        // on the main view both threw NullReferenceException in RobotStudio 2026, so the
        // camera is always built here and pushed with SyncCamera.
        var view = GraphicControl.GetAllGraphicControls().FirstOrDefault(g => ReferenceEquals(g.RootObject, station)) ?? ActiveView();
        Vector3 at, from;
        if (r.OptBool("viewAll") == true || r.OptId("objectId") != null)
        {
            var boxes = r.OptId("objectId") is { } id
                ? new[] { FindObject<GraphicComponent>(station, id, "Object").GetBoundingBox(true) }
                : station.GraphicComponents.Where(c => c.Visible).Select(c => c.GetBoundingBox(true))
                    .Where(b => b.max.x >= b.min.x).ToArray();
            if (boxes.Length == 0) { at = new Vector3(0, 0, 0.5); from = new Vector3(4, -4, 3); }
            else
            {
                double minX = boxes.Min(b => b.min.x), minY = boxes.Min(b => b.min.y), minZ = boxes.Min(b => b.min.z);
                double maxX = boxes.Max(b => b.max.x), maxY = boxes.Max(b => b.max.y), maxZ = boxes.Max(b => b.max.z);
                at = new Vector3((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);
                double size = Math.Max(0.3, Math.Sqrt(Math.Pow(maxX - minX, 2) + Math.Pow(maxY - minY, 2) + Math.Pow(maxZ - minZ, 2)));
                from = new Vector3(at.x + size * 1.4, at.y - size * 1.7, at.z + size * 1.2);
            }
        }
        else
        {
            at = new Vector3(r.Vector("lookAt"));
            from = new Vector3(r.Vector("lookFrom"));
        }
        var camera = new Camera();
        camera.SetView(at, from, new Vector3(0, 0, 1));
        view.SyncCamera(camera, true, 0);
        view.Invalidate();
        return new { lookAt = new[] { at.x, at.y, at.z }, lookFrom = new[] { from.x, from.y, from.z } };
    }

    // ---------- geometry ----------

    private static object CreateCompoundPart(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "name", "bodies", "translation", "rotation", "color", "visible");
        RequireEditableStation(station, r.Text("stationId"));
        var name = r.Text("name");
        RequireUniqueRootName(station, name);
        var bodies = r.Objects("bodies", 64, "shape", "size", "radius", "height", "translation", "rotation");
        var color = r.OptColor("color");
        return InUndoStep("create compound part", () =>
        {
            var part = new Part { Name = name };
            station.GraphicComponents.Add(part);
            foreach (var b in bodies)
            {
                var local = Pose(b.OptVector("translation"), b.OptVector("rotation"));
                var shape = b.Enum("shape", "box", "cylinder", "cone", "sphere");
                Body body;
                switch (shape)
                {
                    case "box":
                        var size = b.Vector("size", 3, 100, true);
                        local.TranslateLocal(-size[0] / 2, -size[1] / 2, -size[2] / 2); // box translation is its centre
                        body = Body.CreateSolidBox(local, new Vector3(size));
                        break;
                    case "cylinder":
                        body = Body.CreateSolidCylinder(local, b.Number("radius", 100, true), b.Number("height", 100, true));
                        break;
                    case "cone":
                        body = Body.CreateSolidCone(local, b.Number("radius", 100, true), b.Number("height", 100, true));
                        break;
                    default:
                        body = Body.CreateSolidSphere(local.Translation,b.Number("radius", 100, true));
                        break;
                }
                part.Bodies.Add(body);
            }
            part.Transform.GlobalMatrix = Pose(r.OptVector("translation"), r.OptVector("rotation"));
            if (color != null) part.Color = Color.FromArgb(color[0], color[1], color[2]);
            if (r.OptBool("visible") is { } visible) part.Visible = visible;
            if (!part.HasGeometry) throw new InvalidOperationException("Geometry was not created");
            ManagedParts[part.UniqueId] = (station, part);
            return new { stationId = station.UniqueId, objectId = part.UniqueId, name = part.Name, bodies = part.Bodies.Count, saved = false };
        });
    }

    private static readonly string[] ImportExtensions = [".step", ".stp", ".sat", ".igs", ".iges", ".x_t", ".jt", ".stl", ".wrl", ".sldprt", ".sldasm"];

    private static async Task<object> ImportGeometry(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "file", "name", "translation", "rotation", "color");
        RequireEditableStation(station, r.Text("stationId"));
        var file = Path.GetFullPath(r.Text("file", 400));
        if (!File.Exists(file) || !ImportExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            throw new BadRequestException("File not found or unsupported geometry type");
        if (!GraphicComponent.CanImport(file)) throw new SceneConflictException("RobotStudio cannot import this file (license or format)");
        var name = r.OptText("name");
        if (name != null) RequireUniqueRootName(station, name);
        var color = r.OptColor("color");
        var component = await GraphicComponent.ImportAsync(file, new GraphicImportSettings { AsPart = true }, null!);
        if (!ReferenceEquals(Station.ActiveStation, station)) throw new SceneConflictException("Active station changed during import");
        if (component.Parent == null) station.GraphicComponents.Add(component);
        if (name != null) component.Name = name;
        component.Transform.GlobalMatrix = Pose(r.OptVector("translation"), r.OptVector("rotation"));
        if (color != null) component.Color = Color.FromArgb(color[0], color[1], color[2]);
        if (component is Part part) ManagedParts[part.UniqueId] = (station, part);
        var box = component.GetBoundingBox(true);
        return new { stationId = station.UniqueId, objectId = component.UniqueId, name = component.Name, type = component.GetType().Name,
            boundingBox = new { min = new[] { box.min.x, box.min.y, box.min.z }, max = new[] { box.max.x, box.max.y, box.max.z } }, saved = false };
    }

    // ---------- library components ----------

    private static string ResolveLibrary(string library)
    {
        var bin = Path.GetDirectoryName(typeof(Station).Assembly.Location)!;
        var abbLibrary = Path.GetFullPath(Path.Combine(bin, "..", "ABB Library"));
        string path = Path.IsPathRooted(library) ? Path.GetFullPath(library) : Path.GetFullPath(Path.Combine(abbLibrary, library));
        if (!Path.HasExtension(path)) path += ".rslib";
        if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".rslib", StringComparison.OrdinalIgnoreCase))
            throw new BadRequestException("Library file not found (relative paths resolve under 'ABB Library')");
        return path;
    }

    private static async Task<object> AddLibraryComponent(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "library", "name", "parentId", "mountToRobotId", "translation", "rotation", "properties");
        RequireEditableStation(station, r.Text("stationId"));
        var path = ResolveLibrary(r.Text("library", 400));
        var name = r.OptText("name");
        SmartComponent? parent = r.OptId("parentId") is { } pid ? FindObject<SmartComponent>(station, pid, "Parent Smart Component") : null;
        Mechanism? robot = r.OptId("mountToRobotId") is { } rid ? FindObject<Mechanism>(station, rid, "Robot") : null;
        if (name != null && parent == null) RequireUniqueRootName(station, name);
        if (name != null && parent != null && parent.GraphicComponents.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException($"Name '{name}' is already used in the parent Smart Component");

        var component = await station.GraphicComponents.AddLibraryComponentAsync(path);
        if (!ReferenceEquals(Station.ActiveStation, station)) throw new SceneConflictException("Active station changed during library load");
        if (name != null) component.Name = name;
        if (parent != null)
        {
            station.GraphicComponents.Remove(component);
            parent.GraphicComponents.Add(component);
        }
        if (r.Has("translation") || r.Has("rotation")) component.Transform.GlobalMatrix = Pose(r.OptVector("translation"), r.OptVector("rotation"));
        bool? mounted = null;
        if (robot != null) mounted = robot.AttachToFlange(component, true);
        if (component is SmartComponent smart && r.Has("properties")) ApplyProperties(station, smart, r);
        return new { stationId = station.UniqueId, objectId = component.UniqueId, name = component.Name, type = component.GetType().Name,
            library = path, mounted, component = component is SmartComponent sc ? SmartSnapshot(sc) : null, saved = false };
    }

    // ---------- tooldata from a mounted library tool ----------

    // What the GUI does on "mount + update tooldata": copy the tool component's ToolDataInfo
    // (TCP relative to the flange, CoG, inertia) into the robot task as RsToolData.
    // The SDK's ToolDataInfo has no mass, so it is given in the request.
    private static object CreateToolFromComponent(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "componentId", "robotId", "taskId", "name", "toolData", "mass", "synchronize");
        RequireEditableStation(station, r.Text("stationId"));
        var task = FindRobotTask(station, r.Id("robotId"), r.Id("taskId"));
        var component = FindObject<Mechanism>(station, r.Id("componentId"), "Tool component");
        var infos = component.GetToolDataInfo();
        if (infos.Length == 0) throw new SceneConflictException("Component has no tool data");
        var wanted = r.OptText("toolData");
        var matches = infos.Where(i => wanted == null || string.Equals(i.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
            throw new SceneConflictException("Choose toolData: " + string.Join(", ", infos.Select(i => i.Name)));
        var info = matches[0];

        var flanges = task.Mechanism.GetFlanges();
        var robotIds = flanges.Select(f => f.Link.UniqueId).Append(task.Mechanism.UniqueId)
            .Concat(station.GetAllObjects().Where(o => ReferenceEquals(o.Parent, task.Mechanism)).Select(o => o.UniqueId)).ToHashSet();
        if (!station.Attachments.Any(a => a.AttachmentChild?.UniqueId == component.UniqueId &&
                a.AttachmentParent != null && robotIds.Contains(a.AttachmentParent.UniqueId)))
            throw new SceneConflictException("Tool component is not mounted on this robot's flange");

        var name = r.OptText("name") ?? info.Name;
        if (!task.IsValidRapidNameInTaskScope(name) ||
            task.DataDeclarations.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            TaskTools(task).Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Tool name is invalid or already used in the task");
        double mass = r.OptNumber("mass") ?? 1.0;
        if (mass <= 0 || mass > 100) throw new BadRequestException("mass must be in (0, 100] kg");
        RequireStoppedController(task);

        return InUndoStep("create tooldata from component", () =>
        {
            var tool = new RsToolData { Name = name, RobotHold = true, Synchronize = r.OptBool("synchronize") ?? true, Visible = true, ShowName = true };
            tool.Frame.Matrix = info.ToolFrame;
            tool.LoadData = new RsLoadData(mass, info.CenterOfGravity, info.AxesOfMoment, info.Inertia);
            task.DataDeclarations.Add(tool);
            tool.Attributes.Add(ToolBodyKey, component.UniqueId);
            var flange = flanges[0].Link.Transform.GlobalMatrix;
            var tcpWorld = flange.Multiply(info.ToolFrame);
            return new { stationId = station.UniqueId, toolData = infos.Select(i => i.Name).ToArray(),
                tool = ToolSnapshot(station, task, tool), tcpWorld = new[] { tcpWorld.t.x, tcpWorld.t.y, tcpWorld.t.z }, saved = false };
        });
    }

    // Removes a station tooldata declaration (e.g. one a PowerPac created in the wrong task).
    // Only the station object; RAPID in the controller is not touched. The task's active tool is refused.
    private static object DeleteTool(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "toolId");
        RequireEditableStation(station, r.Text("stationId"));
        var id = r.Id("toolId");
        var found = station.VirtualControllers.SelectMany(c => c.Tasks)
            .SelectMany(t => t.DataDeclarations.OfType<RsToolData>().Select(tool => (task: t, tool)))
            .Where(x => Guid.Parse(x.tool.UniqueId.ToString()) == id).ToArray();
        if (found.Length != 1) throw new SceneConflictException("Tool not found among task data declarations");
        var (task, tool) = found[0];
        if (task.ActiveTool != null && task.ActiveTool.UniqueId == tool.UniqueId)
            throw new SceneConflictException("Tool is the task's active tool");
        var name = tool.Name;
        bool ok = InUndoStep("delete tooldata", () => task.DataDeclarations.Remove(tool));
        if (!ok) throw new SceneConflictException("Delete rejected by RobotStudio");
        return new { stationId = station.UniqueId, toolId = id, name, taskId = task.UniqueId, deleted = true, saved = false };
    }

    // ---------- mechanisms ----------

    private static object CreateMechanism(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "name", "type", "links", "baseLink", "joints", "flanges", "poses", "syncPose", "transitionTime");
        RequireEditableStation(station, r.Text("stationId"));
        var name = r.Text("name", 64);
        RequireUniqueRootName(station, name);
        var type = r.Enum("type", "device", "tool", "externalAxis") switch
        {
            "tool" => MechanismType.Tool, "externalAxis" => MechanismType.ExternalAxis, _ => MechanismType.Other
        };
        var links = r.Objects("links", 16, "name", "partId")
            .Select(l => (Name: l.Text("name", 32), Part: FindObject<GraphicComponent>(station, l.Id("partId"), "Link part"))).ToArray();
        if (links.Select(l => l.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != links.Length ||
            links.Select(l => l.Part.UniqueId).Distinct().Count() != links.Length) throw new BadRequestException("Link names and parts must be unique");
        var baseLink = r.Text("baseLink", 32);
        if (!links.Any(l => l.Name == baseLink)) throw new BadRequestException("baseLink must name one of the links");
        var joints = r.Objects("joints", 12, "name", "parent", "child", "axisStart", "axisEnd", "type", "min", "max");
        var flanges = r.OptObjects("flanges", 4, "name", "link", "translation", "rotation");
        return InUndoStep("create mechanism", () =>
        {
            var builder = new MechanismBuilder(type) { Name = name, ModelName = name };
            foreach (var (linkName, part) in links) builder.AddLink(linkName, part);
            builder.BaseLink = baseLink;
            var jointNames = new List<string>();
            foreach (var j in joints)
            {
                var jointName = j.Text("name", 32);
                var jointType = j.Enum("type", "rotational", "prismatic") == "rotational" ? JointType.Rotational : JointType.Prismatic;
                builder.AddJoint(jointName, j.Text("parent", 32), j.Text("child", 32), new Vector3(j.Vector("axisStart")), new Vector3(j.Vector("axisEnd")), jointType, true);
                builder.SetJointLimit(jointName, j.Number("min"), j.Number("max"));
                jointNames.Add(jointName);
            }
            foreach (var f in flanges)
                builder.AddFlange(f.Text("name", 32), f.Text("link", 32), Pose(f.OptVector("translation"), f.OptVector("rotation")), false);
            if (r.Has("syncPose")) builder.SetSyncJointPosition(r.Numbers("syncPose", 12));
            var mechanism = builder.CompileMechanism() ?? throw new InvalidOperationException("Mechanism compilation failed");
            if (mechanism.Parent == null) station.GraphicComponents.Add(mechanism);
            if (r.Has("poses"))
            {
                var poses = r.Map("poses", 16).ToDictionary(p => p.Key, p => StrictJson.Vector(p.Value, p.Key, jointNames.Count));
                mechanism.SetUserDefinedJointPositions(poses);
                if (r.OptNumber("transitionTime", 600, true) is { } seconds)
                {
                    var names = poses.Keys.Append("SyncPose").ToArray();
                    var times = new Dictionary<string[], double>();
                    foreach (var from in names) foreach (var to in names) if (from != to) times[[from, to]] = seconds;
                    mechanism.SetTransitionTimes(times);
                }
            }
            return new { stationId = station.UniqueId, objectId = mechanism.UniqueId, name = mechanism.Name, type = mechanism.MechanismType.ToString(),
                joints = mechanism.GetJointValues(), poses = mechanism.GetUserDefinedJointPositions().Keys.ToArray(),
                flanges = mechanism.GetFlanges().Select(f => f.Link?.Name).ToArray(), saved = false };
        });
    }

    private static async Task<object> MoveMechanism(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "mechanismId", "pose", "joints");
        RequireEditableStation(station, r.Text("stationId"));
        var mechanism = FindObject<Mechanism>(station, r.Id("mechanismId"), "Mechanism");
        if (r.OptText("pose", 32) is { } pose) await mechanism.MoveToPoseAsync(pose);
        else if (!mechanism.SetJointValues(r.Numbers("joints", 12))) throw new SceneConflictException("Joint values rejected (limits?)");
        return new { stationId = station.UniqueId, objectId = mechanism.UniqueId, joints = mechanism.GetJointValues() };
    }

    // ---------- attachments and object edits ----------

    private static object AttachObject(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "childId", "parentId", "mount", "translation", "rotation");
        RequireEditableStation(station, r.Text("stationId"));
        var child = FindObject(station, r.Id("childId"), "Child") as IAttachableChild ?? throw new SceneConflictException("Child cannot be attached");
        var parentObject = FindObject(station, r.Id("parentId"), "Parent");
        bool mount = r.OptBool("mount") ?? false;
        var offset = Pose(r.OptVector("translation"), r.OptVector("rotation"));
        bool ok = InUndoStep("attach", () => parentObject switch
        {
            Mechanism mechanism => mechanism.AttachToFlange(child, mount, offset),
            IAttachableParent parent => parent.Attach(child, mount, offset),
            _ => throw new SceneConflictException("Parent cannot hold attachments")
        });
        if (!ok) throw new SceneConflictException("Attachment rejected by RobotStudio");
        return new { stationId = station.UniqueId, childId = ((ProjectObject)child).UniqueId, parentId = parentObject.UniqueId, mount, saved = false };
    }

    private static object DetachObject(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "childId", "keepPosition");
        RequireEditableStation(station, r.Text("stationId"));
        var childObject = FindObject(station, r.Id("childId"), "Child");
        var attachment = station.Attachments.FirstOrDefault(a => a.AttachmentChild?.UniqueId == childObject.UniqueId)
            ?? throw new SceneConflictException("Object is not attached");
        // RobotStudio's Detach restores the pose the child had when it was attached; by default
        // keep it where it is now (what the GUI shows), keepPosition:false restores the old pose.
        bool keep = r.OptBool("keepPosition") ?? true;
        var component = childObject as GraphicComponent;
        var before = component?.Transform.GlobalMatrix;
        bool ok = InUndoStep("detach", () =>
        {
            if (!(attachment.AttachmentParent is IAttachableParent parent && childObject is IAttachableChild child && parent.Detach(child))) return false;
            if (keep && component != null && before is { } m) component.Transform.GlobalMatrix = m;
            return true;
        });
        if (!ok) throw new SceneConflictException("Detach rejected by RobotStudio");
        return new { stationId = station.UniqueId, childId = childObject.UniqueId, pose = component == null ? null : PoseSnapshot(component), saved = false };
    }

    // Removes a top-level station object (part, mechanism, Smart Component) in one undo step.
    // Attachments to and from it are removed with it.
    private static object DeleteObject(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "objectId");
        RequireEditableStation(station, r.Text("stationId"));
        var component = FindObject<GraphicComponent>(station, r.Id("objectId"), "Object");
        // Top-level objects, or children of a Smart Component (its I/O connections and bindings that
        // reference the child are removed with it).
        var owner = component.Parent as SmartComponent;
        if (!ReferenceEquals(component.Parent, station) && owner == null)
            throw new SceneConflictException("Only top-level station objects or Smart Component children can be deleted");
        var name = component.Name;
        bool ok = InUndoStep("delete object", () =>
        {
            foreach (var a in station.Attachments.Where(a => a.AttachmentChild?.UniqueId == component.UniqueId ||
                         a.AttachmentParent?.UniqueId == component.UniqueId).ToArray())
                station.Attachments.Remove(a);
            if (owner == null) return station.GraphicComponents.Remove(component);
            foreach (var c in owner.Connections.Where(c => ReferenceEquals(c.SourceObject, component) || ReferenceEquals(c.TargetObject, component)).ToArray())
                owner.Connections.Remove(c);
            foreach (var b in owner.Bindings.Where(b => ReferenceEquals(b.SourceObject, component) || ReferenceEquals(b.TargetObject, component)).ToArray())
                owner.Bindings.Remove(b);
            return owner.GraphicComponents.Remove(component);
        });
        if (!ok) throw new SceneConflictException("Delete rejected by RobotStudio");
        return new { stationId = station.UniqueId, objectId = r.Id("objectId"), name, deleted = true, saved = false };
    }

    private static object UpdateObject(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "objectId", "name", "translation", "rotation", "color", "visible");
        RequireEditableStation(station, r.Text("stationId"));
        var target = FindObject<GraphicComponent>(station, r.Id("objectId"), "Object");
        if ((r.Has("translation") || r.Has("rotation")) && target is Mechanism m &&
            station.VirtualControllers.Any(c => c.MechanicalUnits.Any(u => u.Mechanism?.UniqueId == m.UniqueId)))
            throw new SceneConflictException("Move controller-mapped mechanisms in RobotStudio so the task frame is updated");
        var color = r.OptColor("color");
        var name = r.OptText("name");
        return InUndoStep("update object", () =>
        {
            if (name != null) target.Name = name;
            if (r.Has("translation") || r.Has("rotation"))
            {
                var current = target.Transform.GlobalMatrix;
                target.Transform.GlobalMatrix = Pose(r.OptVector("translation") ?? [current.t.x, current.t.y, current.t.z],
                    r.OptVector("rotation") ?? [current.EulerZYX.x, current.EulerZYX.y, current.EulerZYX.z]);
            }
            if (color != null) target.Color = Color.FromArgb(color[0], color[1], color[2]);
            if (r.OptBool("visible") is { } visible) target.Visible = visible;
            return new { stationId = station.UniqueId, objectId = target.UniqueId, name = target.Name, visible = target.Visible, pose = PoseSnapshot(target), saved = false };
        });
    }
}
