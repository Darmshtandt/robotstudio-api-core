using RobotStudioApiCore;

const string token = "test-secret";
var cases = new (string Method, string Route, string Host, string? Origin, string? Supplied, int Expected)[]
{
    ("GET", "/api/status", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/objects", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/controllers", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/targets", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/targets", "127.0.0.1:8766", null, token, 200),
    ("DELETE", "/api/targets", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/targets", "127.0.0.1:8766", null, null, 401),
    ("POST", "/api/controllers", "127.0.0.1:8766", null, token, 405),
    ("GET", "/api/library/robotware", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/library/robotware", "127.0.0.1:8766", null, null, 401),
    ("GET", "/api/simulation", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/simulation", "127.0.0.1:8766", null, "wrong", 401),
    ("POST", "/api/simulation", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/simulation/start", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/simulation/stop", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/simulation/stop", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/simulation/start", "127.0.0.1:8766", null, "wrong", 401),
    ("POST", "/api/station/create-test", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/box", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/move", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/parts/delete", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/parts/delete", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/parts/box", "127.0.0.1:8766", null, "wrong", 401),
    ("GET", "/api/library/robots", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/robots", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/jobs/00112233445566778899aabbccddeeff", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/jobs/not-a-job", "127.0.0.1:8766", null, token, 404),
    ("GET", "/api/robots/00112233-4455-6677-8899-aabbccddeeff/joints", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/robots/%7B00112233-4455-6677-8899-aabbccddeeff%7D/joints", "127.0.0.1:8766", null, token, 200),
    ("POST", "/api/robots/00112233-4455-6677-8899-aabbccddeeff/joints", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/station/create-test", "127.0.0.1:8766", null, "wrong", 401),
    ("GET", "/api/status", "127.0.0.1:8766", null, null, 401),
    ("GET", "/api/status", "localhost:8766", null, token, 403),
    ("GET", "/api/status", "127.0.0.1:8766", "https://example.com", token, 403),
    ("POST", "/api/status", "127.0.0.1:8766", null, token, 405),
    ("GET", "/api/station/create-test", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/unknown", "127.0.0.1:8766", null, token, 404)
};
foreach (var c in cases)
{
    int actual = RequestPolicy.Check(c.Method, c.Route, c.Host, c.Origin, c.Supplied, token);
    if (actual != c.Expected) throw new Exception($"Expected {c.Expected}, got {actual}");
}
Console.WriteLine($"Passed {cases.Length} offline request-policy cases.");

var simulationJson = "{\"requestId\":\"00112233445566778899aabbccddeeff\",\"stationId\":\"station\"}";
if (SimulationRequest.Parse(simulationJson).StationId != "station") throw new Exception("Simulation request parsing failed");
foreach (var invalid in new[] { "{}", simulationJson.Replace("00112233445566778899aabbccddeeff", "00112233445566778899AABBCCDDEEFF"),
    simulationJson.Replace("\"stationId\":\"station\"", "\"stationId\":\"station\",\"stationId\":\"other\""),
    simulationJson.Replace("\"stationId\":\"station\"", "\"stationId\":null"),
    simulationJson.Replace("\"stationId\":\"station\"", "\"stationId\":\"station\",\"other\":1") })
{
    try { SimulationRequest.Parse(invalid); throw new Exception("Invalid simulation request accepted"); }
    catch (FormatException) { }
}
foreach (var state in new[] { "Init", "Ready", "Stopped", "Running", "Paused", "Shutdown", "unknown" })
{
    if (SimulationRequest.IsAllowed("/api/simulation/start", state) != (state is "Ready" or "Stopped") ||
        SimulationRequest.IsAllowed("/api/simulation/stop", state) != (state is "Running" or "Paused"))
        throw new Exception("Simulation state guard failed");
}
if (SimulationRequest.IsAllowed("/api/simulation/other", "Ready")) throw new Exception("Unknown simulation operation accepted");
var simulationJobs = new JobStore(2, TimeSpan.FromHours(1));
var simFingerprint = SimulationRequest.Fingerprint("/api/simulation/start", simulationJson);
if (simulationJobs.Admit("id", simFingerprint, DateTimeOffset.UtcNow) != JobAdmission.Created ||
    simulationJobs.Admit("id", simFingerprint, DateTimeOffset.UtcNow) != JobAdmission.Existing ||
    simulationJobs.Admit("id", SimulationRequest.Fingerprint("/api/simulation/stop", simulationJson), DateTimeOffset.UtcNow) != JobAdmission.Conflict ||
    simulationJobs.Admit("id", SimulationRequest.Fingerprint("/api/simulation/start", simulationJson + " "), DateTimeOffset.UtcNow) != JobAdmission.Conflict)
    throw new Exception("Simulation operation deduplication failed");
Console.WriteLine("Passed simulation request and state guard cases.");

var validBox = "{\"stationId\":\"s\",\"name\":\"box\",\"size\":[1,2,3],\"translation\":[0,0,0],\"rotation\":[0,0,0]}";
var box = SceneRequestParser.Parse("/api/parts/box", validBox);
if (box.Size![1] != 2 || box.StationId != "s") throw new Exception("Box request parsing failed");
SceneRequestParser.Parse("/api/parts/move", "{\"stationId\":\"s\",\"objectId\":\"o\",\"translation\":[1,2,3],\"rotation\":[0,0,0]}");
SceneRequestParser.Parse("/api/parts/delete", "{\"stationId\":\"s\",\"objectId\":\"o\"}");
foreach (var invalid in new[] {
    validBox.Replace("[1,2,3]", "[1,0,3]"),
    validBox.Replace("[1,2,3]", "[1,2]"),
    validBox.Replace("[1,2,3]", "[1,2,1e999]"),
    validBox.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"stationId\":\"other\""),
    validBox.Replace("\"name\":\"box\"", "\"name\":\"box\",\"unexpected\":true"),
    validBox.Replace("\"name\":\"box\",", "") })
{
    try { SceneRequestParser.Parse("/api/parts/box", invalid); throw new Exception("Invalid scene request accepted"); }
    catch (FormatException) { }
}
Console.WriteLine("Passed scene request validation cases.");

const string targetJson = """{"stationId":"s","robotId":"{00112233-4455-6677-8899-aabbccddeeff}","name":"AboveA","translation":[0.35,0,0.3],"rotation":[0,0,0]}""";
var target = SceneRequestParser.Parse("/api/targets", targetJson);
if (target.WorkObject != "wobj0" || target.Translation is not [0.35, 0, 0.3] || target.Name != "AboveA")
    throw new Exception("Target pose or default workobject parsing failed");
if (SceneRequestParser.Parse("/api/targets", targetJson[..^1] + ",\"workobject\":\"tableA\"}").WorkObject != "tableA")
    throw new Exception("Explicit target workobject parsing failed");
foreach (var invalid in new[] { targetJson.Replace("robotId", "objectId"),
    targetJson.Replace("{00112233-4455-6677-8899-aabbccddeeff}", "missing-guid"),
    targetJson.Replace("[0,0,0]", "[0,0,1e999]"), targetJson[..^1] + ",\"workobject\":null}" })
{
    try { SceneRequestParser.Parse("/api/targets", invalid); throw new Exception("Invalid target request accepted"); }
    catch (FormatException) { }
}
Console.WriteLine("Passed target request validation cases.");

var robotJson = "{\"requestId\":\"00112233445566778899aabbccddeeff\",\"stationId\":\"station\",\"model\":\"pkg/model.rslib\",\"translation\":[0,0,0],\"rotation\":[0,0,0]}";
if (RobotImportRequest.Parse(robotJson).Model != "pkg/model.rslib") throw new Exception("Robot request parsing failed");
foreach (var invalid in new[] { robotJson.Replace("00112233445566778899aabbccddeeff", "invalid"), robotJson.Replace("[0,0,0]", "[0,1e999,0]"), robotJson.Replace("\"stationId\":\"station\"", "\"stationId\":\"station\",\"stationId\":\"other\"") })
{
    try { RobotImportRequest.Parse(invalid); throw new Exception("Invalid robot request accepted"); }
    catch (FormatException) { }
}
var now = DateTimeOffset.UtcNow;
var jobs = new JobStore(1, TimeSpan.FromHours(1));
if (jobs.Admit("id", "same", now) != JobAdmission.Created || jobs.Get("id")?.Status != "queued" ||
    jobs.Admit("id", "same", now) != JobAdmission.Existing || jobs.Admit("id", "different", now) != JobAdmission.Conflict ||
    jobs.Admit("other", "body", now) != JobAdmission.Full) throw new Exception("Job admission failed");
jobs.Start("id");
if (jobs.Get("id")?.Status != "running") throw new Exception("Job start failed");
jobs.Finish("id", null, "partial", true, now);
if (jobs.Get("id") is not { Status: "failed", OutcomeUncertain: true } ||
    jobs.Admit("other", "body", now.AddMinutes(59)) != JobAdmission.Full ||
    jobs.Admit("other", "body", now.AddHours(1)) != JobAdmission.Created) throw new Exception("Job failure or retention failed");
jobs.Start("other");
jobs.Finish("other", "result", null, false, now);
if (jobs.Get("other") is not { Status: "done", Result: "result", OutcomeUncertain: false }) throw new Exception("Job completion failed");
var concurrentJobs = new JobStore(64, TimeSpan.FromHours(1));
var admissions = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => concurrentJobs.Admit("id", "same", now))));
if (admissions.Count(x => x == JobAdmission.Created) != 1 || admissions.Count(x => x == JobAdmission.Existing) != 39 ||
    concurrentJobs.Existing("id", "other") != JobAdmission.Conflict) throw new Exception("Concurrent duplicate admission failed");
Console.WriteLine("Passed robot request and job lifecycle cases.");

var catalogRoot = Path.Combine(Path.GetTempPath(), "robotstudio-api-catalog-test-" + Guid.NewGuid().ToString("N"));
try
{
    var robotDir = Path.Combine(catalogRoot, "ABB.RobotStudio.Models.IRB120-1.1", "RobotStudio", "LibraryComponents");
    var otherDir = Path.Combine(catalogRoot, "Other.Package", "RobotStudio", "LibraryComponents");
    Directory.CreateDirectory(robotDir);
    Directory.CreateDirectory(otherDir);
    File.WriteAllText(Path.Combine(robotDir, "IRB120_3_58_G_01.rslib"), "fixture");
    File.WriteAllText(Path.Combine(robotDir, "fixture.rslib"), "fixture");
    File.WriteAllText(Path.Combine(otherDir, "IRB000.rslib"), "fixture");
    var models = RobotCatalog.Find(catalogRoot);
    if (models.Length != 1 || models[0].Model != "ABB.RobotStudio.Models.IRB120-1.1/IRB120_3_58_G_01.rslib")
        throw new Exception("Robot catalog scope or model identity failed");
    Console.WriteLine("Passed robot catalog scope case.");

    foreach (var package in new[] { "ABB.RobotWare-6.9.0", "ABB.RobotWare-6.16.3007", "ABB.RobotWare-unknown", "Other.RobotWare-8.0.0" })
    {
        var directory = Path.Combine(catalogRoot, package);
        Directory.CreateDirectory(Path.Combine(directory, "RobotPackages"));
        File.WriteAllText(Path.Combine(directory, "manifest.xml"), "<DistributionPackage />");
    }
    Directory.CreateDirectory(Path.Combine(catalogRoot, "ABB.RobotWare-8.2.1"));
    var versions = RobotWareCatalog.Find(catalogRoot).Select(x => x.PackageVersion);
    if (!versions.SequenceEqual(new[] { "6.16.3007", "6.9.0" }))
        throw new Exception("RobotWare catalog scope or numeric version ordering failed");
    Console.WriteLine("Passed RobotWare catalog scope and version ordering case.");
}
finally
{
    var fullRoot = Path.GetFullPath(catalogRoot);
    var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    if (Directory.Exists(fullRoot))
    {
        if (!string.Equals(Path.GetDirectoryName(fullRoot), tempRoot, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(fullRoot).StartsWith("robotstudio-api-catalog-test-", StringComparison.Ordinal) ||
            (File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
            throw new Exception("Refusing to delete an unexpected catalog test directory");
        Directory.Delete(fullRoot, true);
    }
}

var pathJson = """
{"stationId":"station","robotId":"00112233-4455-6677-8899-aabbccddeeff","taskId":"00112233-4455-6677-8899-aabbccddeeff","name":"Transfer","steps":[{"targetId":"00112233-4455-6677-8899-aabbccddeeff","motion":"MoveL","speed":"v50","zone":"fine"}]}
""";
var pathRequest = PathRequest.Parse(pathJson);
if (pathRequest.Steps.Length != 1 || pathRequest.Steps[0].Speed != "v50" ||
    SceneRequestParser.Parse("/api/paths", pathJson).Path?.TaskId != pathRequest.TaskId)
    throw new Exception("Path request mapping failed");
var pathStepJson = pathJson[(pathJson.IndexOf("[{", StringComparison.Ordinal) + 1)..^2];
var pathPrefix = pathJson[..pathJson.IndexOf("[{", StringComparison.Ordinal)];
if (PathRequest.Parse(pathJson.Replace("MoveL", "MoveJ")).Steps[0].Motion != "MoveJ" ||
    PathRequest.Parse(pathPrefix + "[" + string.Join(",", Enumerable.Repeat(pathStepJson, 32)) + "]}").Steps.Length != 32)
    throw new Exception("Supported path motion or step boundary failed");
var badPaths = new[] {
    pathJson.Replace("MoveL", "MoveC"), pathJson.Replace("v50", "v500"),
    pathJson.Replace("fine", "z100"), pathJson.Replace("targetId", "targetName"),
    pathJson.Replace("\"name\":", "\"extra\":0,\"name\":"),
    pathJson.Replace("\"zone\":\"fine\"", "\"zone\":null"),
    pathJson.Replace("\"motion\":\"MoveL\"", "\"motion\":\"MoveL\",\"motion\":\"MoveJ\""),
    pathJson.Replace("00112233-4455-6677-8899-aabbccddeeff", "invalid"),
    pathJson.Replace("\"steps\":[{", "\"steps\":null,\"ignored\":[{"), "[]",
    pathJson[..pathJson.IndexOf("[{", StringComparison.Ordinal)] + "[]}",
    pathPrefix + "[" + string.Join(",", Enumerable.Repeat(pathStepJson, 33)) + "]}"
};
foreach (var bad in badPaths) {
    try { PathRequest.Parse(bad); throw new Exception("Invalid path accepted"); }
    catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException) { }
}
foreach (var method in new[] { "GET", "POST", "DELETE" })
    if (RequestPolicy.Check(method, "/api/paths", "127.0.0.1:8766", null, token, token) != (method == "DELETE" ? 405 : 200))
        throw new Exception("Path route policy failed");
if (RequestPolicy.Check("POST", "/api/paths", "127.0.0.1:8766", null, null, token) != 401)
    throw new Exception("Path authentication failed");
Console.WriteLine($"Passed path mapping, {badPaths.Length} rejection and 4 route-policy cases.");

var toolJson = """
{"stationId":"station","robotId":"00112233-4455-6677-8899-aabbccddeeff","taskId":"00112233-4455-6677-8899-aabbccddeeff","name":"ApiTool","tcp":{"translation":[0,0,0.12],"rotation":[0,0,0]},"bodySize":[0.04,0.04,0.1],"load":{"mass":0.5,"cog":[0,0,0.05],"axesOfMoment":[1,0,0,0],"inertia":[0,0,0]}}
""";
var toolRequest = SceneRequestParser.Parse("/api/tools", toolJson).Tool;
if (toolRequest is null || toolRequest.Mass != 0.5 || toolRequest.Translation[2] != 0.12 || toolRequest.BodySize[0] != 0.04)
    throw new Exception("Tool request mapping failed");
var badTools = new[] {
    toolJson.Replace("\"mass\":0.5", "\"mass\":-1"),
    toolJson.Replace("[0.04,0.04,0.1]", "[0,0.04,0.1]"),
    toolJson.Replace("[1,0,0,0]", "[0,0,0,0]"),
    toolJson.Replace("\"inertia\":[0,0,0]", "\"inertia\":[3,1,1]"),
    toolJson.Replace("\"tcp\":{", "\"tcp\":{\"rotation\":[0,0,0],"),
    toolJson.Replace("\"rotation\":[0,0,0]", "\"rotation\":null"),
    toolJson.Replace("\"cog\":[0,0,0.05],", ""),
    toolJson.Replace("\"load\":{", "\"load\":{\"extra\":1,"),
    toolJson.Replace("[0,0,0.12]", "[0,0,1e999]"),
    toolJson.Replace("00112233-4455-6677-8899-aabbccddeeff", "invalid")
};
foreach (var bad in badTools) {
    try { ToolRequest.Parse(bad); throw new Exception("Invalid tool accepted"); }
    catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException) { }
}
var toolPathJson = pathJson.Replace("\"name\":", "\"toolId\":\"00112233-4455-6677-8899-aabbccddeeff\",\"name\":");
if (PathRequest.Parse(toolPathJson).ToolId != Guid.Parse("00112233-4455-6677-8899-aabbccddeeff") || PathRequest.Parse(pathJson).ToolId != null)
    throw new Exception("Explicit/default path tool failed");
try { PathRequest.Parse(toolPathJson.Replace("\"toolId\":\"00112233-4455-6677-8899-aabbccddeeff\"", "\"toolId\":null")); throw new Exception("Null tool ID accepted"); }
catch (FormatException) { }
foreach (var route in new[] { "/api/tools", "/api/controllers/state" }) {
    foreach (var method in new[] { "GET", "POST", "DELETE" }) {
        var expected = method == "GET" || route == "/api/tools" && method == "POST" ? 200 : 405;
        if (RequestPolicy.Check(method, route, "127.0.0.1:8766", null, token, token) != expected)
            throw new Exception("Tool/controller route policy failed");
    }
    if (RequestPolicy.Check("GET", route, "127.0.0.1:8766", null, null, token) != 401)
        throw new Exception("Tool/controller authentication failed");
}
Console.WriteLine($"Passed tool request mapping, {badTools.Length} rejection cases, path tool selection and controller/tool route policy.");

var saveJson = """
{"stationId":"station","expectedStationFile":"C:\\Test\\API_Test.rsstn"}
""";
if (SceneRequestParser.Parse("/api/station/save", saveJson).Save?.ExpectedStationFile != @"C:\Test\API_Test.rsstn")
    throw new Exception("Save request mapping failed");
foreach (var bad in new[] { "{}", saveJson.Replace("\"station\"", "null"), saveJson.Replace("\"stationId\":", "\"extra\":1,\"stationId\":"),
    saveJson.Replace("\"stationId\":", "\"stationId\":\"duplicate\",\"stationId\":") }) {
    try { StationSaveRequest.Parse(bad); throw new Exception("Invalid save accepted"); }
    catch (FormatException) { }
}
foreach (var method in new[] { "GET", "POST", "DELETE" })
    if (RequestPolicy.Check(method, "/api/station/save", "127.0.0.1:8766", null, token, token) != (method == "POST" ? 200 : 405))
        throw new Exception("Save route policy failed");
if (RequestPolicy.Check("POST", "/api/station/save", "127.0.0.1:8766", null, null, token) != 401)
    throw new Exception("Save authentication failed");
Console.WriteLine("Passed station-save request mapping, 4 malformed requests and route/auth policy.");

var gripperJson = """
{"stationId":"station","robotId":"00112233-4455-6677-8899-aabbccddeeff","taskId":"00112233-4455-6677-8899-aabbccddeeff","toolId":"00112233-4455-6677-8899-aabbccddeeff","name":"Grip_Test"}
""";
var gripperRequest = SceneRequestParser.Parse("/api/grippers", gripperJson).Gripper;
if (gripperRequest?.Name != "Grip_Test" || gripperRequest.ProductId != null)
    throw new Exception("Gripper request mapping failed");
var withProduct = gripperJson.Replace("\"name\":", "\"productId\":\"00112233-4455-6677-8899-aabbccddeeff\",\"name\":");
if (GripperRequest.Parse(withProduct).ProductId != Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"))
    throw new Exception("Gripper product mapping failed");
var badGrippers = new[] { "{}", "[]", gripperJson.Replace("Grip_Test", "Bad Name"), gripperJson.Replace("Grip_Test", new string('a',65)),
    gripperJson.Replace("\"toolId\"", "\"unknown\""), gripperJson.Replace("\"name\":", "\"name\":\"duplicate\",\"name\":"),
    withProduct.Replace("\"productId\":\"00112233-4455-6677-8899-aabbccddeeff\"", "\"productId\":null"),
    gripperJson.Replace("00112233-4455-6677-8899-aabbccddeeff", "invalid") };
foreach (var bad in badGrippers) {
    try { GripperRequest.Parse(bad); throw new Exception("Invalid gripper accepted"); }
    catch (FormatException) { }
}
foreach (var method in new[] { "GET", "POST", "DELETE" })
    if (RequestPolicy.Check(method, "/api/grippers", "127.0.0.1:8766", null, token, token) != (method == "DELETE" ? 405 : 200))
        throw new Exception("Gripper route policy failed");
if (RequestPolicy.Check("POST", "/api/grippers", "127.0.0.1:8766", null, null, token) != 401)
    throw new Exception("Gripper authentication failed");
Console.WriteLine($"Passed gripper mapping with/without product, {badGrippers.Length} invalid requests and route/auth policy.");

var primitiveBox = """
{"stationId":"station","name":"Product","shape":"box","translation":[1,0,0],"rotation":[0,0,0],"size":[0.05,0.05,0.05]}
""";
var primitiveCylinder = primitiveBox.Replace("\"box\"", "\"cylinder\"").Replace("\"size\":[0.05,0.05,0.05]", "\"radius\":0.025,\"height\":0.05");
var primitiveSphere = primitiveBox.Replace("\"box\"", "\"sphere\"").Replace("\"size\":[0.05,0.05,0.05]", "\"radius\":0.025");
if (SceneRequestParser.Parse("/api/parts/primitive", primitiveBox).Primitive?.Size?[0] != 0.05 ||
    PrimitiveRequest.Parse(primitiveCylinder).Height != 0.05 || PrimitiveRequest.Parse(primitiveSphere).Radius != 0.025)
    throw new Exception("Primitive shape mapping failed");
var invalidPrimitives = new[] { "{}", "[]", primitiveBox.Replace("box", "cone"), primitiveBox.Replace("0.05,0.05,0.05", "0,0.05,0.05"),
    primitiveBox.Replace("[1,0,0]", "[1e999,0,0]"), primitiveBox.Replace("\"size\":[0.05,0.05,0.05]", "\"size\":null"),
    primitiveBox.Replace("\"name\":", "\"name\":\"Duplicate\",\"name\":"), primitiveBox.Replace("box", "sphere"),
    primitiveCylinder.Replace("\"height\":0.05", "\"height\":101"), primitiveSphere.Replace("0.025", "-1") };
foreach (var bad in invalidPrimitives) {
    try { PrimitiveRequest.Parse(bad); throw new Exception("Invalid primitive accepted"); }
    catch (FormatException) { }
}
foreach (var method in new[] { "GET", "POST", "DELETE" })
    if (RequestPolicy.Check(method, "/api/parts/primitive", "127.0.0.1:8766", null, token, token) != (method == "POST" ? 200 : 405))
        throw new Exception("Primitive route policy failed");
if (RequestPolicy.Check("POST", "/api/parts/primitive", "127.0.0.1:8766", null, null, token) != 401)
    throw new Exception("Primitive auth policy failed");
Console.WriteLine($"Passed three primitive shapes, {invalidPrimitives.Length} invalid requests and route/auth policy.");
