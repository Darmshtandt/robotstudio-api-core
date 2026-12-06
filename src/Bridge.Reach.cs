using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

// POST /api/robots/reach: reachability of RAPID-style robtargets for a mapped robot, without
// creating anything in the station. Each target is solved for all configurations; the one
// matching cfg (or the one nearest the current joints) is reported and, optionally, checked
// for collisions against given objects. The robot is put back where it was unless keepAt names a target.
public static partial class Bridge
{
    private static async Task<object> CheckReach(Station station, string json)
    {
        var r = StrictJson.Parse(json, "stationId", "robotId", "tool", "workObject", "targets",
            "collisionIds", "robotSideIds", "nearMiss", "keepAt");
        RequireEditableStation(station, r.Text("stationId"));
        var robot = FindObject<Mechanism>(station, r.Id("robotId"), "Robot");
        if (robot.MechanismType != MechanismType.Robot) throw new SceneConflictException("robotId is not a robot");
        var tasks = station.VirtualControllers.SelectMany(c => c.Tasks)
            .Where(t => t.IsMotionTask && ReferenceEquals(t.Mechanism, robot)).ToArray();
        if (tasks.Length != 1) throw new SceneConflictException("Robot must be mapped to exactly one motion task");
        var task = tasks[0];

        var toolName = r.OptText("tool", 32);
        var tool = toolName == null ? task.ActiveTool
            : TaskTools(task).FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase));
        if (tool == null) throw new SceneConflictException($"Tool '{toolName}' not found in task {task.Name}");
        var wobjName = r.OptText("workObject", 32);
        var wobj = wobjName == null ? task.ActiveWorkObject
            : task.DataDeclarations.OfType<RsWorkObject>().Concat(task.ActiveWorkObject is { } a ? [a] : Array.Empty<RsWorkObject>())
                .FirstOrDefault(w => string.Equals(w.Name, wobjName, StringComparison.OrdinalIgnoreCase));
        if (wobj == null) throw new SceneConflictException($"Work object '{wobjName}' not found in task {task.Name}");

        var others = (r.Has("collisionIds") ? r.Ids("collisionIds", 32) : [])
            .Select(id => FindObject<GraphicComponent>(station, id, "Collision object")).ToArray();
        var robotSide = new List<GraphicComponent> { robot };
        if (r.Has("robotSideIds")) robotSide.AddRange(r.Ids("robotSideIds", 8).Select(id => FindObject<GraphicComponent>(station, id, "Robot-side object")));
        var nearMiss = r.OptNumber("nearMiss", 1, true) ?? 0.005;
        var keepAt = r.OptText("keepAt", 32);

        var specs = r.Objects("targets", 64, "name", "position", "quaternion", "cfg", "joints");
        // Forward kinematics is relative to the robot base; wobj.UserFrame.GlobalMatrix is already in world.
        var baseFrame = robot.Transform.GlobalMatrix;
        var wobjFrame = wobj.UserFrame.GlobalMatrix.Multiply(wobj.ObjectFrame.Matrix);
        var toolFrame = tool.Frame.Matrix;
        var original = robot.GetJointValues();
        double[]? keepJoints = null;
        var results = new List<object>();
        var reference = original;
        try
        {
            foreach (var s in specs)
            {
                var name = s.Text("name", 32);
                double[]? joints = null;
                ConfigurationData[] all = [];
                bool? canReach = null;
                int[]? cfg = null;
                if (s.Has("joints"))
                {
                    if (s.Has("position") || s.Has("quaternion") || s.Has("cfg")) throw new BadRequestException($"{name}: give joints or position+quaternion");
                    joints = s.Numbers("joints", 6, 400).Select(d => d * Math.PI / 180).ToArray();
                    if (joints.Length != original.Length) throw new BadRequestException($"{name}: expected {original.Length} joint values");
                    robot.CalculateForwardKinematics(joints, out ForwardKinematicsResult fk);
                    if (fk != ForwardKinematicsResult.InsideLimits) joints = null;
                }
                else
                {
                var p = s.Vector("position", 3, 10);
                var q = s.Vector("quaternion", 4, 1.0001);
                cfg = s.Has("cfg") ? s.Vector("cfg", 4, 16).Select(v => (int)v).ToArray() : null;

                var robTarget = new RsRobTarget();
                robTarget.Frame.Matrix = new Matrix4(new Vector3(p[0], p[1], p[2]), new Quaternion(q[0], q[1], q[2], q[3]));
                if (cfg != null) robTarget.SetConfiguration(cfg[0], cfg[1], cfg[2], cfg[3]);
                var target = new RsTarget(wobj, robTarget);

                canReach = await robot.CanReachAsync(robTarget, wobj, tool);
                try { all = await robot.GetAllConfigurationsAsync(target, tool, false) ?? []; }
                catch (Exception) { all = []; }

                if (all.Length > 0)
                {
                    var pick = cfg != null
                        ? all.Where(c => c.Cf1 == cfg[0] && c.Cf4 == cfg[1] && c.Cf6 == cfg[2]).ToArray()
                        : all;
                    if (pick.Length > 0)
                        joints = pick.Select(c => c.GetJointValues())
                            .OrderBy(j => j.Zip(reference, (x, y) => Math.Abs(x - y)).Sum()).First();
                }
                }
                if (joints != null) reference = joints;
                int[]? solvedCfg = null;
                double[]? tcp = null, tcpRotation = null, tcpWorld = null;
                if (joints != null)
                {
                    solvedCfg = robot.GetConfiguration(joints).GetConfigurationData();
                    var flange = robot.CalculateForwardKinematics(joints, out _);
                    var world = baseFrame.Multiply(flange.Multiply(toolFrame));
                    tcpWorld = [Math.Round(world.t.x, 4), Math.Round(world.t.y, 4), Math.Round(world.t.z, 4)];
                    var inWobj = wobjFrame.InverseRigid().Multiply(world);
                    tcp = [Math.Round(inWobj.t.x, 4), Math.Round(inWobj.t.y, 4), Math.Round(inWobj.t.z, 4)];
                    var qq = inWobj.Quaternion;
                    tcpRotation = [Math.Round(qq.q1, 6), Math.Round(qq.q2, 6), Math.Round(qq.q3, 6), Math.Round(qq.q4, 6)];
                }

                object[] collisions = [];
                double? minDistance = null;
                string? closest = null;
                if (joints != null && others.Length > 0)
                {
                    if (!robot.SetJointValues(joints)) throw new SceneConflictException($"Joint values for {name} rejected");
                    var hits = new List<object>();
                    foreach (var mine in robotSide)
                        foreach (var other in others)
                        {
                            var type = CollisionDetector.CheckCollision(mine, other, nearMiss, out Part part1, out Part part2);
                            var d = CollisionDetector.MinimumDistance(mine, other, out _, out _);
                            if (d >= 0 && (minDistance == null || d < minDistance)) { minDistance = d; closest = mine.Name + "/" + other.Name; }
                            if (type != CollisionType.None)
                                hits.Add(new { robotSide = mine.Name, robotPart = part1?.Name, other = other.Name, otherPart = part2?.Name,
                                    type = type.ToString(), distance = d });
                        }
                    collisions = hits.ToArray();
                }
                if (keepAt != null && string.Equals(keepAt, name, StringComparison.OrdinalIgnoreCase)) keepJoints = joints;

                results.Add(new
                {
                    name, canReach, reachable = joints != null,
                    cfgRequested = cfg, cfg = solvedCfg, tcp, tcpQuaternion = tcpRotation, tcpWorld,
                    configurations = all.Select(c => c.GetConfigurationData()).ToArray(),
                    jointsDeg = joints?.Select(j => Math.Round(j * 180 / Math.PI, 2)).ToArray(),
                    collisions, minDistance, closest
                });
            }
        }
        finally
        {
            robot.SetJointValues(keepJoints ?? original);
        }
        return new
        {
            stationId = station.UniqueId, robotId = robot.UniqueId, task = task.Name, tool = tool.Name, workObject = wobj.Name,
            units = new { position = "m", quaternion = "q1..q4 as in RAPID", joints = "deg" },
            targets = results, leftAt = keepJoints != null ? keepAt : null
        };
    }
}
