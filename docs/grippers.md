# Smart Component gripper preparation

`GET /api/grippers` reads API-created gripper assemblies. `POST /api/grippers`
prepares an ABB Smart Component assembly around an existing API-created flange
tool. This phase configures the station model only: there is no grip/release,
signal-write, simulation-start, RAPID synchronization or controller I/O route.

The assembly uses the installed ABB `Attacher.rslib`, `Detacher.rslib` and two
instances of `LogicGate.rslib`, loaded through the public SDK from the runtime
RobotStudio installation's `ABB Library/Components`. The API does not accept a
library path, arbitrary code-behind class or a component from another station.
ABB binaries/assets are not redistributed. The same ABB libraries are needed
when opening the saved assembly on another computer.

## Request

POST requires application/json, 1–4096 bytes:

```json
{"stationId":"<status.stationId>","robotId":"<tool.robotId>","taskId":"<tool.taskId>","toolId":"<tool.toolId>","name":"VacuumGrip","productId":"<optional root Part GUID>"}
```

All fields except productId are required. Omit productId to prepare unbound Product;
explicit null is rejected. stationId is a nonempty string, maximum 128 characters.
Other IDs are GUIDs from current API reads. Name is 1–64 ASCII letters, digits or
underscores, with a letter/underscore first. Unknown/duplicate fields are rejected.
There are no implicit robot, task, tool or product selections.

The station ID must match and the simulator must be Init/Ready/Stopped. Protected
ST_Palletizing_80 station names/files are rejected. The robot must have one matching
mapped virtual motion task, and PC SDK must confirm RAPID Stopped and MotorsOff.
Tool must belong to that task and have a body recorded by POST tools, attached to
the robot's unique flange, with nothing attached to the body. Only one API gripper
per tool is allowed; names are unique among station Smart Components,
case-insensitively. If specified, Product must be an existing permanent root Part
with geometry and no attachments as parent/child; known tool bodies are excluded.
The API does not create, reposition, reparent or consume a product here.

## Prepared structure

The root exposes object-reference properties ToolBody and Product. Property
bindings connect ToolBody to Attach.Parent, and Product to both Attach.Child and
Detach.Child. Attach.Mount=false preserves the current pose when a future attach
is executed; Detach.KeepPosition=true requests preservation of World pose on release.
No attachment is created or removed during preparation.

After registration, each binding is explicitly initialized with public SDK
PropertyBinding.Update(). A successful POST confirms Attach.Parent resolves to
ToolBody and both action Child properties resolve to Product (null when omitted),
without starting simulation or setting Execute. If initialization does not match,
creation returns 409 and rolls back. GET does not repair or migrate assemblies
created by earlier versions; manually edited configurations are only observed.

Signals start at 0. diEnabled is a persistent DigitalInput; diGrip and diRelease
are auto-reset DigitalInputs. GripGate and ReleaseGate are AND gates with zero
delay: each combines diEnabled with its command and drives the action's Execute.
Attach.Executed and Detach.Executed feed auto-reset DigitalOutputs doGripExecuted
and doReleaseExecuted. In total the root has 4 children, 3 bindings and 8 connections.
No connections are added to station-level or controller signals.

This is a disabled structural scaffold, not a validated vacuum process. There is
no presence/contact sensor, TCP-distance check, physical vacuum/load simulation,
command arbitration, acknowledgement latch or recovery sequence. Executed outputs
are action pulses, not persistent holding confirmation. Holding state is separately
read from actual station attachments. Configuring Product and enabling/connecting
signals manually can activate the built-in actions; execution needs a separately
verified scenario. Simultaneous grip/release is not supported. An unbound Product
must be assigned before execution. The API provides no configuration-edit or
execution operation in this phase.

## Responses, errors and persistence

GET returns 200 with `{stationId,grippers}`. POST returns 200 with
`{stationId,gripper,saved:false}` using the same gripper representation. Each entry
has gripperId, name, schema (`abb-attacher-detacher-v1`), toolId, taskId, bodyId,
nullable productId, holdingProduct and executionApiAvailable=false. The component
and children expose componentId, name, codeBehindStatus, properties and signals.
Properties include name/type/value; object references are `{objectId}`, vectors
are arrays, and null remains null. Signals include name/type/value/autoReset.
Connections and bindings expose actual source/target IDs and signal/property names.
Unsupported property values return `{unsupportedType}` rather than serialized SDK
objects. All values are live model observations, not a cross-call snapshot.

GET includes only components bearing the API schema attribute; it is not a general
Smart Component inventory. Lists preserve SDK collection order without filters,
pagination or truncation. Manual edits can invalidate the prepared structure;
holdingProduct=false alone does not establish that the tool is empty or ready.

Creation uses one Undo step with rollback on SDK failure. Station-model data,
tool association, bindings and connections are saved by POST station/save or
RobotStudio Save; neither operation saves controller RAPID. Library load is
asynchronous and preconditions are rechecked before editing the station.

400: invalid body. 401/403: existing token/host/origin policy. 405: unsupported
method. 409: missing/stale/protected station, active simulator, mapping/state/tool/
product/name conflict, missing ABB libraries or incompatible interfaces/nonzero
initial signals. 500: unexpected SDK failure. 503: queue full or timeout. Errors
are `{error:string}`. The shared UI queue serializes operations; manual edits can
still intervene during library loading. There is no request ID/replay cache:
repeating an occupied name/tool returns 409. After timeout, 500 or lost response,
inspect GET and actual station state before any new mutation; work may have
completed after the caller timed out. Undo/manual deletion can free a name/tool.

Existing endpoints are unchanged. Strict clients must account for the new route
and representation. API Core owns this HTTP contract; ABB's model is authoritative
for component properties, signals, bindings and attachments.

Public SDK references: [SmartComponent](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.SmartComponent.html),
[PropertyBinding](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.PropertyBinding.html),
[Smart Component introduction](https://developercenter.robotstudio.com/api/robotstudio/articles/Concepts/SmartComponentTopics/SmartComponentIntroduction.html).
