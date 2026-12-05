# Station paths (experimental)

The API Core owns this HTTP contract; ABB's station model is the authority for
paths, task and target identities. Intended consumer: a tester or script assembling
a virtual cell from existing targets. This addition does not change existing routes.
It requires the existing localhost token and request policy. No synchronization,
controller program changes or execution are performed.

`GET /api/paths` returns HTTP 200 with `{stationId, paths}` for the active station.
Each path contains `pathId`, `name`, `taskId`, nullable `robotId`, `synchronize`, and
ordered `instructions`. Each instruction has `instructionId`, `name`, `targetIds`
and `arguments: [{name,value}]` from the SDK. `targetIds` resolves the to-point and
workobject within that task; it can be empty or ambiguous for existing paths.
Arguments preserve SDK strings, including optional and custom arguments. Non-move
instructions have empty `targetIds`. Paths follow controller/task/SDK collection
order; no pagination, filtering, truncation or cross-request snapshot is provided.

`POST /api/paths` requires application/json, 1–4096 bytes:

```json
{"stationId":"<status.stationId>","robotId":"<target.robotId>","taskId":"<target.taskId>","name":"Transfer","steps":[{"targetId":"<target.targetId>","motion":"MoveJ","speed":"v50","zone":"fine"},{"targetId":"<another target.targetId>","motion":"MoveL","speed":"v10","zone":"z1"}]}
```

All fields except optional `toolId` are required; null, duplicate and unknown
properties are rejected.
Station ID is an opaque nonempty string, maximum 128 characters. Robot, task and
target IDs are GUIDs from current API reads. Name is 1–32 characters and must be
an available RAPID name in the selected task. Steps contain 1–32 entries, in path
order; repeated targets are allowed. Motion is exactly `MoveJ` or `MoveL`.
Speed is exactly `v10`, `v50` or `v100`: predefined RAPID speeddata, nominal TCP
translation in mm/s (10, 50, 100). Zone is `fine`, `z1`, `z5` or `z10`: predefined
zonedata; fine is a stop point, numeric names give nominal TCP blending radius in
mm. These are symbolic speeddata/zonedata references, not full custom records or
an execution guarantee. Other speed/zone components retain ABB predefined values.
Speed and zone have no defaults. Omitted `toolId` uses the task's unique `tool0`,
each target's fixed programmed workobject, and ABB `Move` / `Default` template.
An optional `toolId` now selects a robot-held tool from the same task; see the
[tools contract](tools-and-controller-state.md).

The active station ID must match. The simulator must be Init, Ready or Stopped.
Protected ST_Palletizing_80 station names/files are rejected. The selected robot
must be mapped to exactly one matching virtual controller motion task. Targets
must resolve uniquely in that task and workobject; robot-held or unprogrammed
workobjects are rejected. Undefined target configurations are accepted for static
structure inspection only. Simulator inactivity does not prove RAPID is stopped.

Success is HTTP 200 with `{stationId,path,saved:false}` using the GET representation.
One Undo step creates the path and all instructions; SDK failure rolls it back.
The path has `Synchronize=false`. Targets remain unchanged. The station is not saved.
Undo is available through RobotStudio, not an HTTP endpoint. Neither reachability
nor collision clearance is validated.

400 means invalid body; 401/403 retain existing token/host/origin rules; 405 means
unsupported method. 409 means no active station, stale station ID, protected
station, busy simulator, task/robot/target/tool/workobject conflict, invalid or
occupied name, or an incompatible Move template. 503 means queue full or timeout;
500 means an unexpected operation/read failure. Errors use `{error:string}`.
Operations run serially on the UI thread, without optimistic concurrency against
manual edits. There is no request ID or replay cache: another POST with an occupied
name returns 409. After timeout, 500 or lost response, inspect GET and the station
before any further mutation. Undo or manual deletion can free a name for reuse.

SDK references: [RsPathProcedure](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.RsPathProcedure.html),
[RsMoveInstruction](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.RsMoveInstruction.html).
