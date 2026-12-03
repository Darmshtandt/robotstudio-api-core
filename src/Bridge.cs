using ABB.Robotics.RobotStudio.Stations;
using ABB.Robotics.RobotStudio;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

// ABB SDK operations execute on RobotStudio's UI thread, not on listener threads.
public static class Bridge
{
    private sealed class NoActiveStationException : Exception { }
    private const string Prefix = "http://127.0.0.1:8766/";
    private const int QueueLimit = 20;
    private static readonly ConcurrentQueue<(string Route, TaskCompletionSource<object> Result)> Queue = new();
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
            if (Interlocked.Increment(ref pending) > QueueLimit)
            {
                Interlocked.Decrement(ref pending);
                await Reply(context, 503, new { error = "Queue full" });
                return;
            }
            var result = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue((route, result));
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
            catch { await Reply(context, 500, new { error = "Station read failed" }); }
        }
        catch { context.Response.Abort(); }
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (busy || !Queue.TryDequeue(out var item)) return;
        busy = true;
        try
        {
            if (item.Result.Task.IsCanceled) return;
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
                item.Result.TrySetResult(new { station = testStation.Name, stationFile = path,
                    simulationState = Simulator.State.ToString(), note = "Empty test station; no virtual controller or motion created" });
                return;
            }
            var station = Station.ActiveStation;
            if (item.Route == "/api/status")
                item.Result.TrySetResult(new { station = station?.Name, stationFile = station?.FileInfo?.FullName,
                    stationDirty = station?.IsDirty, simulationState = Simulator.State.ToString(),
                    assemblyPath = typeof(Bridge).Assembly.Location, timestampUtc = DateTimeOffset.UtcNow });
            else
            {
                if (station == null) throw new NoActiveStationException();
                var objects = station.GetAllObjects().OfType<GraphicComponent>().Select(o =>
                {
                    var m = o.Transform.GlobalMatrix;
                    return new { id = o.UniqueId.ToString(), name = o.Name, type = o.GetType().Name,
                        parent = o.Parent?.Name, visible = o.Visible, transient = o.IsTransient,
                        translation = new { x = m.t.x, y = m.t.y, z = m.t.z },
                        eulerZYX = new { x = m.EulerZYX.x, y = m.EulerZYX.y, z = m.EulerZYX.z } };
                }).ToArray();
                item.Result.TrySetResult(new { station = station.Name,
                    units = new { translation = "m", angles = "rad" }, objects });
            }
        }
        catch (Exception ex) { item.Result.TrySetException(ex); }
        finally { busy = false; Interlocked.Decrement(ref pending); }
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
