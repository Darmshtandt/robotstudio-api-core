using ABB.Robotics.RobotStudio.Stations;
using ABB.Robotics.RobotStudio.Stations.Forms;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.Math;
using DocumentWindow = ABB.Robotics.RobotStudio.Environment.DocumentWindow;
using UIEnvironment = ABB.Robotics.RobotStudio.Environment.UIEnvironment;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

// ABB SDK operations execute on RobotStudio's UI thread, not on listener threads.
public static partial class Bridge
{
    private sealed class NoActiveStationException : Exception { }
    private sealed class SceneConflictException(string message) : Exception(message) { }
    private const string Prefix = "http://127.0.0.1:8766/";
    private const int QueueLimit = 20;
    private static readonly ConcurrentQueue<(string Route, SceneRequest? Scene, TaskCompletionSource<object>? Result, RobotImportRequest? Robot, string? Library, SimulationRequest? Simulation)> Queue = new();
    private static readonly JobStore Jobs = new(64, TimeSpan.FromHours(1));
    private static readonly string PackageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABB", "DistributionPackages2");
    private static readonly Dictionary<string, (Station Station, Part Part)> ManagedParts = new();
    private static System.Windows.Forms.Timer? timer;
    private static HttpListener? listener;
    private static string token = "";
    private static int pending;
    private static bool busy;
    private static readonly string TokenFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RobotStudioApiCore", "token.txt");

    public static void AddinMain()
    {
        if (listener != null) return;
        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var server = new HttpListener();
        server.Prefixes.Add(Prefix);
        server.Start();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
            File.WriteAllText(TokenFile, token);
            timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += OnTick;
            timer.Start();
            listener = server;
            _ = Listen(server);
        }
        catch
        {
            server.Close();
            throw;
        }
    }

    private static async Task Listen(HttpListener server)
    {
        while (server.IsListening)
        {
            try { _ = Handle(await server.GetContextAsync()); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    private static async Task Handle(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            string route = request.Url!.AbsolutePath;
            int policy = RequestPolicy.Check(request.HttpMethod, route, request.UserHostName,
                request.Headers["Origin"], request.Headers["X-RobotStudio-Token"], token);
            if (policy != 200) { await Reply(context, policy, new { error = "Request rejected" }); return; }
            if (RequestPolicy.IsJobRoute(route))
            {
                var job = Jobs.Get(route[10..]);
                if (job == null) await Reply(context, 404, new { error = "Job not found" });
                else await Reply(context, 200, new { jobId = job.JobId, status = job.Status, result = job.Result, error = job.Error, outcomeUncertain = job.OutcomeUncertain });
                return;
            }
            if (route == "/api/library/robots")
            {
                try { await Reply(context, 200, new { models = RobotCatalog.Find(PackageRoot).Select(x => new { model = x.Model, package = x.Package }).ToArray(), scope = "per-user ABB IRB packages" }); }
                catch { await Reply(context, 500, new { error = "Robot catalog unavailable" }); }
                return;
            }
            if (route == "/api/library/robotware")
            {
                try
                {
                    var packages = RobotWareCatalog.Find(PackageRoot)
                        .Select(x => new { package = x.Package, packageVersion = x.PackageVersion }).ToArray();
                    await Reply(context, 200, new { packages, scope = "per-user ABB distribution packages" });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { await Reply(context, 500, new { error = "RobotWare catalog unavailable" }); }
                return;
            }
            if (route == "/api/robots")
            {
                if (request.ContentLength64 <= 0 || request.ContentLength64 > 4096 ||
                    !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                { await Reply(context, 400, new { error = "Expected application/json body of 1 to 4096 bytes" }); return; }
                RobotImportRequest import;
                string json;
                try
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8, false);
                    json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    import = RobotImportRequest.Parse(json);
                }
                catch (Exception ex) when (ex is JsonException or FormatException or TimeoutException)
                { await Reply(context, 400, new { error = "Invalid robot import request" }); return; }
                string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
                var existing = Jobs.Existing(import.RequestId, fingerprint);
                if (existing != null)
                {
                    if (existing == JobAdmission.Existing) await Reply(context, 202, new { jobId = import.RequestId });
                    else await Reply(context, 409, new { error = "Request ID reused with different body" });
                    return;
                }
                RobotModel? model;
                try { model = RobotCatalog.Find(PackageRoot).SingleOrDefault(x => x.Model == import.Model); }
                catch { await Reply(context, 500, new { error = "Robot catalog unavailable" }); return; }
                if (model == null) { await Reply(context, 404, new { error = "Robot model not found" }); return; }
                if (Interlocked.Increment(ref pending) > QueueLimit)
                {
                    Interlocked.Decrement(ref pending);
                    await Reply(context, 503, new { error = "Queue full" }); return;
                }
                var admission = Jobs.Admit(import.RequestId, fingerprint, DateTimeOffset.UtcNow);
                if (admission != JobAdmission.Created)
                {
                    Interlocked.Decrement(ref pending);
                    if (admission == JobAdmission.Existing) await Reply(context, 202, new { jobId = import.RequestId });
                    else await Reply(context, admission == JobAdmission.Conflict ? 409 : 503, new { error = admission == JobAdmission.Conflict ? "Request ID reused with different body" : "Job capacity full" });
                    return;
                }
                Queue.Enqueue((route, null, null, import, model.LibraryFile, null));
                await Reply(context, 202, new { jobId = import.RequestId });
                return;
            }
            if (route is "/api/simulation/start" or "/api/simulation/stop")
            {
                if (request.ContentLength64 <= 0 || request.ContentLength64 > 4096 ||
                    !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                { await Reply(context, 400, new { error = "Expected application/json body of 1 to 4096 bytes" }); return; }
                SimulationRequest simulation;
                string json;
                try
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8, false);
                    json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    simulation = SimulationRequest.Parse(json);
                }
                catch (Exception ex) when (ex is JsonException or FormatException or TimeoutException)
                { await Reply(context, 400, new { error = "Invalid simulation request" }); return; }
                string fingerprint = SimulationRequest.Fingerprint(route, json);
                var existing = Jobs.Existing(simulation.RequestId, fingerprint);
                if (existing != null)
                {
                    if (existing == JobAdmission.Existing) await Reply(context, 202, new { jobId = simulation.RequestId });
                    else await Reply(context, 409, new { error = "Request ID reused with different operation or body" });
                    return;
                }
                if (Interlocked.Increment(ref pending) > QueueLimit)
                {
                    Interlocked.Decrement(ref pending);
                    await Reply(context, 503, new { error = "Queue full" }); return;
                }
                var admission = Jobs.Admit(simulation.RequestId, fingerprint, DateTimeOffset.UtcNow);
                if (admission != JobAdmission.Created)
                {
                    Interlocked.Decrement(ref pending);
                    if (admission == JobAdmission.Existing) await Reply(context, 202, new { jobId = simulation.RequestId });
                    else await Reply(context, admission == JobAdmission.Conflict ? 409 : 503, new { error = admission == JobAdmission.Conflict ? "Request ID reused with different operation or body" : "Job capacity full" });
                    return;
                }
                Queue.Enqueue((route, null, null, null, null, simulation));
                await Reply(context, 202, new { jobId = simulation.RequestId });
                return;
            }
            if (ExtensionRoutes.IsExtension(route)) { await HandleExtension(context, route); return; }
            SceneRequest? scene = null;
            if (request.HttpMethod == "POST" && (route is "/api/targets" or "/api/paths" or "/api/tools" or "/api/station/save" or "/api/grippers" || route.StartsWith("/api/parts/", StringComparison.Ordinal)))
            {
                if (request.ContentLength64 <= 0 || request.ContentLength64 > 4096 ||
                    !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                { await Reply(context, 400, new { error = "Expected application/json body of 1 to 4096 bytes" }); return; }
                try
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8, false);
                    string json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    scene = SceneRequestParser.Parse(route, json);
                }
                catch (Exception ex) when (ex is JsonException or FormatException or TimeoutException)
                { await Reply(context, 400, new { error = "Invalid scene request" }); return; }
            }
            if (Interlocked.Increment(ref pending) > QueueLimit)
            {
                Interlocked.Decrement(ref pending);
                await Reply(context, 503, new { error = "Queue full" });
                return;
            }
            var result = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue((route, scene, result, null, null, null));
            try
            {
                var response = await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await Reply(context, 200, response);
            }
            catch (TimeoutException)
            {
                result.TrySetCanceled();
                await Reply(context, 503, new { error = "Request timed out; inspect actual state before any retry" });
            }
            catch (InvalidOperationException) when (route == "/api/station/create-test")
            { await Reply(context, 409, new { error = "Test station requires no open projects and an inactive simulator" }); }
            catch (NoActiveStationException)
            { await Reply(context, 409, new { error = "No active station" }); }
            catch (SceneConflictException ex)
            { await Reply(context, 409, new { error = ex.Message }); }
            catch { await Reply(context, 500, new { error = route == "/api/station/create-test"
                ? "Test station creation failed; inspect actual state and files before retry"
                : scene != null
                ? "Scene operation failed; inspect actual state before retry"
                : route == "/api/controllers" ? "Virtual controller inventory failed" : "Station read failed" }); }
        }
        catch { context.Response.Abort(); }
    }

    private static async void OnTick(object? sender, EventArgs e)
    {
        if (busy || !Queue.TryDequeue(out var item)) return;
        busy = true;
        try
        {
            if (item.Simulation != null)
            {
                bool invoked = false;
                Jobs.Start(item.Simulation.RequestId);
                try
                {
                    var simulationStation = Station.ActiveStation;
                    if (simulationStation == null || simulationStation.UniqueId.ToString() != item.Simulation.StationId ||
                        SynchronizationContext.Current == null || !SimulationRequest.IsAllowed(item.Route, Simulator.State.ToString()))
                        throw new InvalidOperationException("Simulation preconditions failed");
                    invoked = true;
                    if (item.Route == "/api/simulation/start") await Simulator.StartAsync();
                    else await Simulator.StopAsync();
                    if (!ReferenceEquals(Station.ActiveStation, simulationStation))
                        throw new InvalidOperationException("Active station changed during simulation operation");
                    Jobs.Finish(item.Simulation.RequestId, new { stationId = item.Simulation.StationId,
                        operation = item.Route, state = Simulator.State.ToString(), timeMilliseconds = Simulator.CurrentTime }, null, false, DateTimeOffset.UtcNow);
                }
                catch { Jobs.Finish(item.Simulation.RequestId, null, invoked ? "Simulation operation may have taken effect; inspect actual state" : "Simulation preconditions failed; inspect station and state", invoked, DateTimeOffset.UtcNow); }
                return;
            }
            if (item.Robot != null)
            {
                bool started = false;
                Jobs.Start(item.Robot.RequestId);
                try
                {
                    var result = await ImportRobot(item.Robot, item.Library!, () => started = true);
                    Jobs.Finish(item.Robot.RequestId, result, null, false, DateTimeOffset.UtcNow);
                }
                catch { Jobs.Finish(item.Robot.RequestId, null, started ? "Robot import may have partially changed the station; inspect it before retry" : "Robot import preconditions failed; inspect station and model", started, DateTimeOffset.UtcNow); }
                return;
            }
            if (item.Result!.Task.IsCanceled) return;
            if (ExtensionRoutes.IsExtension(item.Route))
            {
                item.Result.TrySetResult(await RunExtension(item.Route, item.Scene?.ExtensionJson));
                return;
            }
            if (item.Route == "/api/station/create-test")
            {
                if (Project.OpenProjects.Count != 0 || Project.ActiveProject != null || Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped"))
                    throw new InvalidOperationException("Close active projects and stop simulation before creating a test station");
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RobotStudioApiCore", "TestStations");
                Directory.CreateDirectory(directory);
                string name = "API_Core_Test_" + Guid.NewGuid().ToString("N");
                string path = Path.Combine(directory, name + ".rsstn");
                if (File.Exists(path)) throw new IOException("Test station already exists");
                var testStation = new Station(true);
                testStation.SaveAs(path);
                OpenTestStationView(testStation);
                testStation.Save();
                item.Result.TrySetResult(new { station = testStation.Name, stationFile = path,
                    simulationState = Simulator.State.ToString(), note = "Empty test station with a graphical view; no virtual controller or motion created" });
                return;
            }
            var station = Station.ActiveStation;
            if (item.Route == "/api/status")
                item.Result.TrySetResult(new { station = station?.Name, stationId = station?.UniqueId.ToString(), stationFile = station?.FileInfo?.FullName,
                    stationDirty = station?.IsDirty, simulationState = Simulator.State.ToString(),
                    assemblyPath = typeof(Bridge).Assembly.Location, timestampUtc = DateTimeOffset.UtcNow });
            else if (item.Route == "/api/simulation")
                item.Result.TrySetResult(new { stationId = station?.UniqueId.ToString(), state = Simulator.State.ToString(),
                    timeMilliseconds = Simulator.CurrentTime, timestampUtc = DateTimeOffset.UtcNow });
            else if (item.Route == "/api/controllers")
            {
                if (station == null) throw new NoActiveStationException();
                var controllers = station.VirtualControllers.Select(controller => new
                {
                    controllerId = controller.UniqueId.ToString(),
                    name = controller.Name,
                    systemState = controller.SystemState.ToString(),
                    mappingState = controller.MappingState.ToString(),
                    mechanicalUnits = controller.MechanicalUnits.Select(unit => new
                    {
                        name = unit.Name,
                        objectId = unit.Mechanism?.UniqueId.ToString()
                    }).ToArray()
                }).ToArray();
                item.Result.TrySetResult(new { stationId = station.UniqueId.ToString(), controllers });
            }
            else if (item.Route == "/api/station/save")
            {
                if (station == null) throw new NoActiveStationException();
                if (item.Scene?.Save is not { } saveRequest) throw new InvalidOperationException("Missing save request");
                item.Result.TrySetResult(SaveStation(station, saveRequest));
            }
            else if (item.Route == "/api/controllers/state")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadControllerStates(station));
            }
            else if (item.Route == "/api/parts/primitive")
            {
                if (station == null) throw new NoActiveStationException();
                if (item.Scene?.Primitive is not { } primitive) throw new InvalidOperationException("Missing primitive request");
                item.Result.TrySetResult(CreatePrimitive(station, primitive));
            }
            else if (item.Route == "/api/grippers")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(item.Scene?.Gripper is { } gripper ? await CreateGripper(station, gripper) : ReadGrippers(station));
            }
            else if (item.Route == "/api/tools")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(item.Scene?.Tool is { } tool ? CreateTool(station, tool) : ReadTools(station));
            }
            else if (item.Route == "/api/paths")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(item.Scene?.Path is { } path ? CreatePath(station, path) : ReadPaths(station));
            }
            else if (item.Route == "/api/targets")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(item.Scene is { } target ? CreateTarget(station, target) : ReadTargets(station));
            }
            else if (RequestPolicy.IsJointsRoute(item.Route))
            {
                if (station == null) throw new NoActiveStationException();
                var text = Uri.UnescapeDataString(item.Route[12..^7]);
                var id = Guid.Parse(text);
                var robot = station.GetAllObjects().OfType<Mechanism>().SingleOrDefault(x => Guid.TryParse(x.UniqueId.ToString(), out var found) && found == id && x.MechanismType == MechanismType.Robot);
                if (robot == null) throw new SceneConflictException("Robot not found in active station");
                item.Result.TrySetResult(new { stationId = station.UniqueId.ToString(), objectId = robot.UniqueId.ToString(), values = robot.GetJointValues(), jointTypes = robot.GetJointTypes().Select(x => x.ToString()).ToArray(), note = "Model joint values; rotational joints in radians, linear joints in metres; not controller execution state" });
            }
            else
            {
                if (station == null) throw new NoActiveStationException();
                if (item.Scene != null)
                {
                    item.Result.TrySetResult(EditPart(station, item.Route, item.Scene));
                    return;
                }
                var objects = station.GetAllObjects().OfType<GraphicComponent>().Select(o =>
                {
                    var m = o.Transform.GlobalMatrix;
                    return new { id = o.UniqueId.ToString(), name = o.Name, type = o.GetType().Name,
                        parent = o.Parent?.Name, visible = o.Visible, transient = o.IsTransient,
                        translation = new { x = m.t.x, y = m.t.y, z = m.t.z },
                        eulerZYX = new { x = m.EulerZYX.x, y = m.EulerZYX.y, z = m.EulerZYX.z } };
                }).ToArray();
                item.Result.TrySetResult(new { station = station.Name, stationId = station.UniqueId.ToString(),
                    units = new { translation = "m", angles = "rad" }, objects });
            }
        }
        catch (Exception ex) { item.Result?.TrySetException(ex); }
        finally { busy = false; Interlocked.Decrement(ref pending); }
    }

    private static async Task<object> ImportRobot(RobotImportRequest request, string library, Action markStarted)
    {
        var station = Station.ActiveStation;
        if (station == null || station.UniqueId.ToString() != request.StationId || SynchronizationContext.Current == null ||
            Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0)
            throw new InvalidOperationException("Unsafe station state");
        markStarted();
        var component = await station.GraphicComponents.AddLibraryComponentAsync(library);
        if (!ReferenceEquals(Station.ActiveStation, station) || Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") ||
            station.VirtualControllers.Count != 0 || station.Attachments.Count != 0 || component is not Mechanism robot || robot.MechanismType != MechanismType.Robot)
            throw new InvalidOperationException("Station or imported object changed");
        var t = request.Translation;
        var r = request.Rotation;
        robot.Transform.GlobalMatrix = new Matrix4(new Vector3(t[0], t[1], t[2]), new Vector3(r[0], r[1], r[2]));
        return new { stationId = request.StationId, objectId = robot.UniqueId.ToString(), model = request.Model, saved = false };
    }

    private static object ReadTargets(Station station)
    {
        var targets = station.VirtualControllers.SelectMany(controller => controller.Tasks)
            .SelectMany(task => task.Targets.Select(target => TargetSnapshot(task, target))).ToArray();
        return new { stationId = station.UniqueId.ToString(), units = new { translation = "m", angles = "rad" }, targets };
    }

    private static object TargetSnapshot(RsTask task, RsTarget target)
    {
        var pose = target.Transform.GlobalMatrix;
        var angles = pose.EulerZYX;
        return new
        {
            targetId = target.UniqueId.ToString(), target.Name,
            taskId = task.UniqueId.ToString(), robotId = task.Mechanism?.UniqueId.ToString(),
            workobject = target.WorkObject.Name,
            translation = new[] { pose.t.x, pose.t.y, pose.t.z },
            rotation = new[] { angles.x, angles.y, angles.z },
            configurationStatus = target.RobTarget.ConfigurationStatus.ToString()
        };
    }

    private static object CreateTarget(Station station, SceneRequest request)
    {
        if (station.UniqueId.ToString() != request.StationId)
            throw new SceneConflictException("Active station changed; refresh status");
        if (Simulator.State is not (SimulationState.Init or SimulationState.Ready or SimulationState.Stopped))
            throw new SceneConflictException("Target creation requires an inactive simulator");

        var robotId = Guid.Parse(request.ObjectId!);
        var tasks = station.VirtualControllers.Where(controller => controller.MappingState == ControllerMappingState.Mapped)
            .SelectMany(controller => controller.Tasks)
            .Where(task => task.Mechanism is { MechanismType: MechanismType.Robot } robot &&
                Guid.TryParse(robot.UniqueId.ToString(), out var id) && id == robotId).ToArray();
        if (tasks.Length != 1) throw new SceneConflictException("Robot must be mapped to exactly one virtual controller motion task");
        var task = tasks[0];
        var workobjects = task.DataDeclarations.OfType<RsWorkObject>()
            .Concat(task.ActiveWorkObject is { } active ? [active] : Array.Empty<RsWorkObject>())
            .Where(wobj => string.Equals(wobj.Name, request.WorkObject, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(wobj => wobj.UniqueId).ToArray();
        if (workobjects.Length != 1 || workobjects[0].RobotHold || !workobjects[0].UserFrameProgrammed)
            throw new SceneConflictException("Select a unique fixed workobject from the robot task");

        var name = request.Name!;
        if (!task.IsValidRapidNameInTaskScope(name) ||
            task.Targets.Any(target => string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            task.DataDeclarations.Any(data => string.Equals(data.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Target name is invalid or already used in the task");

        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create target");
        try
        {
            var robTarget = new RsRobTarget { Name = name };
            task.DataDeclarations.Add(robTarget);
            var target = new RsTarget(workobjects[0], robTarget) { Name = name };
            task.Targets.Add(target);
            var translation = request.Translation!;
            var rotation = request.Rotation!;
            target.Transform.GlobalMatrix = new Matrix4(
                new Vector3(translation[0], translation[1], translation[2]),
                new Vector3(rotation[0], rotation[1], rotation[2]));
            robTarget.ConfigurationStatus = ConfigurationStatus.Undefined;
            return new { stationId = request.StationId, target = TargetSnapshot(task, target), saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static void OpenTestStationView(Station station)
    {
        var view = new GraphicControl { RootObject = station, Camera = new Camera { LookFrom = new Vector3(3, 3, 3) } };
        var window = new DocumentWindow("RobotStudioApiCore.TestStation." + station.UniqueId, view, station.Name);
        EventHandler? stationClosed = null;
        stationClosed = (_, _) => window.Close();
        window.Closed += (_, _) => station.Closed -= stationClosed;
        station.Closed += stationClosed;
        try { UIEnvironment.Windows.Add(window); }
        catch
        {
            station.Closed -= stationClosed;
            window.Dispose();
            throw;
        }
    }

    private static object EditPart(Station station, string route, SceneRequest request)
    {
        if (!string.Equals(station.UniqueId.ToString(), request.StationId, StringComparison.Ordinal))
            throw new SceneConflictException("Active station changed; refresh status");
        if (Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0)
            throw new SceneConflictException("Scene edits require an inactive simulator and no virtual controllers or attachments");
        Part? part = null;
        if (route != "/api/parts/box")
        {
            if (!ManagedParts.TryGetValue(request.ObjectId!, out var entry) || !ReferenceEquals(entry.Station, station) ||
                !station.GraphicComponents.Contains(entry.Part))
                throw new SceneConflictException("Object is not an eligible part created during this add-in session");
            part = entry.Part;
        }
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: edit part");
        try
        {
            if (route == "/api/parts/box")
            {
                part = new Part { Name = request.Name! };
                station.GraphicComponents.Add(part);
                var s = request.Size!;
                part.Bodies.Add(Body.CreateSolidBox(Matrix4.Identity, new Vector3(s[0], s[1], s[2])));
            }
            if (route != "/api/parts/delete")
            {
                var t = request.Translation!;
                var r = request.Rotation!;
                part!.Transform.GlobalMatrix = new Matrix4(new Vector3(t[0], t[1], t[2]), new Vector3(r[0], r[1], r[2]));
            }
            string id = part!.UniqueId.ToString();
            if (route == "/api/parts/delete")
            {
                if (!station.GraphicComponents.Remove(part, true)) throw new SceneConflictException("Part could not be removed");
                ManagedParts.Remove(id);
            }
            else if (route == "/api/parts/box") ManagedParts[id] = (station, part);
            return new { stationId = request.StationId, objectId = id, operation = route, saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static async Task Reply(HttpListenerContext context, int status, object body)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = data.Length;
        await context.Response.OutputStream.WriteAsync(data);
        context.Response.Close();
    }
}
