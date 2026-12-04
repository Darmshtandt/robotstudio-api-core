using RobotStudioApiCore;

const string token = "test-secret";
var cases = new (string Method, string Route, string Host, string? Origin, string? Supplied, int Expected)[]
{
    ("GET", "/api/status", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/objects", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/simulation", "127.0.0.1:8766", null, token, 200),
    ("GET", "/api/simulation", "127.0.0.1:8766", null, "wrong", 401),
    ("POST", "/api/simulation", "127.0.0.1:8766", null, token, 405),
    ("POST", "/api/simulation/start", "127.0.0.1:8766", null, token, 404),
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
