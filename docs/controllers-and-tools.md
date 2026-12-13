# Controller panel, mapping and tools from library components (fork: station-building)

All bodies are `application/json` with `stationId`; IDs are station object GUIDs; metres/radians.

| Route | Body | Notes |
|---|---|---|
| `POST /api/controllers/panel` | `controllerId, mode?:auto\|manual, motors?:on\|off` | Virtual controllers only, RAPID must be stopped. Mode via `VirtualPanel` (watched, not `ChangeMode`, which never returns in RS 2026); motors via `Controller.State` under the default user. Manual leaves the controller in GuardStop, so use `auto` + `motors:off` where MotorsOff is required (tools). |
| `POST /api/controllers/restart` | `controllerId, mode?:warm\|istart\|pstart, mapMechanismIds?[], checkBaseFrame?` | `VirtualController.StartAsync`. Mapping works by the robot's library model name: a renamed robot makes RobotStudio show a manual-mapping dialog and the call times out. |
| `POST /api/controllers/taskframe` | `controllerId, taskName?, translation, rotation, updateBaseFrames?` | Moves a mapped robot by its task frame (GUI Set Position); follow with a warm restart. |
| `POST /api/tools/from-component` | `componentId, robotId, taskId, name?, toolData?, mass?(kg, default 1), synchronize?(default true)` | Copies a mounted library tool's `ToolDataInfo` (TCP, CoG, inertia) into the task as RsToolData. Needs RAPID stopped and MotorsOff. |
| `POST /api/tools/delete` | `toolId` (from `GET tools`) | Removes a station tooldata declaration from its task (RAPID in the controller is not touched). Refuses the task's active tool (409). |
| `POST /api/objects/delete` | `objectId` | Top-level station objects only, one undo step; attachments to/from it are removed. |
| `POST /api/objects/detach` | `childId, keepPosition?(default true)` | RobotStudio restores the attach-time pose; by default the child stays where it is. |

500 responses carry `at`: the failing method chain (names only, no paths).

## Reachability and collision check

`POST /api/robots/reach` — nothing is created in the station; the robot is put back where it was unless `keepAt` names a target.

| Field | Meaning |
|---|---|
| `robotId` | Robot mapped to exactly one motion task |
| `tool?`, `workObject?` | Names of task data (default: the task's active tool / work object) |
| `targets[]` (≤ 64) | `{name, position[m], quaternion[q1..q4 as in RAPID], cfg?[cf1,cf4,cf6,cfx]}` in the work object, or `{name, joints[deg]}` (jointtarget) |
| `collisionIds?[]` | Objects to check against at each solution (e.g. positioner, containers) |
| `robotSideIds?[]` | Objects moving with the robot to include besides the robot itself (tool bodies attached to the flange) |
| `nearMiss?` | m, default 0.005 |
| `keepAt?` | Leave the robot at this target's solution (for a screenshot) |

Per target: `canReach` (SDK `CanReachAsync`), `reachable` (a solution exists; with `cfg`, one matching cf1/cf4/cf6), `configurations` (all solutions),
`cfg` and `jointsDeg` of the chosen solution (with `cfg`: the matching one; without: the one nearest the previous target's solution, so a
sequence of targets is solved like a path), `tcp`/`tcpQuaternion` in the work object, `tcpWorld`, `collisions[]`
(`robotSide, robotPart, other, otherPart, type: Collision|NearMiss, distance`), `minDistance` and `closest` pair.
Only the target poses are checked: to check a motion, send interpolated targets (linear positions for MoveL, joint values for MoveJ).

## Controller configuration and I/O signals

| Route | Body / query | Notes |
|---|---|---|
| `POST /api/controllers/config` | `controllerId, file` (absolute local `.cfg`), `mode?: add\|replace\|resetAndAdd` (default add) | Copies the file to the controller HOME as `api_<name>.cfg` and loads it (Configuration → Load Parameters) under the default user with CFG mastership. RAPID must be stopped. Takes effect after `controllers/restart` (warm). The file header must match the RobotWare version (RW 6: `EIO:CFG_1.0:6:1::`). A virtual controller does not resolve `HOME:/x`; the full HOME path is used. |
| `GET /api/controllers/signals?controllerId=` | | All I/O signals: `name, type, value, unit` (user signals without a device have `unit: ""`). |

## Removing station logic

| Route | Body | Notes |
|---|---|---|
| `POST /api/connections/delete` | `ownerId?, sourceId, sourceSignal, targetId, targetSignal` | Same fields as `POST connections`; no `ownerId` = Station Logic. |
| `POST /api/bindings/delete` | `ownerId?, sourceId, sourceProperty, targetId, targetProperty` | Same fields as `POST bindings`. |
| `POST /api/objects/delete` | `objectId` | Now also children of a Smart Component; the owner's connections and bindings that use the child are removed with it. |

Smart Component notes (RobotStudio 2026): `PoseMover.Pose` is a pose index (for a mechanism with poses Pose_0, Pose_180 created by
`POST mechanisms`: 0/1 = home/sync, 2 = Pose_0, 3 = Pose_180); PoseMover pulses `Executed` only while the simulation runs.
PlaneSensor detects surface intersections: a plane lying entirely inside a solid senses nothing. An Attacher does not re-attach a
child that is still attached elsewhere — detach first. Highlighter colouring is not visible in `GET screenshot`.
Highlighter colours only temporarily: the original colour returns when `Active` goes to 0 or `Object` changes — for a lasting
colour replace the part (Sink deletes it, a Source copies a differently coloured hidden template to the same pose, an Attacher
re-attaches the copy). Connections pass only signal *changes*: an input that must start at 1 (e.g. fed from an SRLatch
`InvOutput`) has to be set once with `POST signals/set`, and state left over from the previous simulation can fire edges at
`SimulationStarted` — block such chains with a latch set by `SimulationEvents.SimulationStarted`.

## RAPID in station controllers

| Route | Body / query | Notes |
|---|---|---|
| `GET /api/controllers/rapid?controllerId=` | | Tasks: execution status, modules (name, attributes), program pointer. |
| `POST /api/controllers/rapid/load` | `controllerId, file` (absolute `.mod/.modx/.sys/.sysx`), `taskName?` (default T_ROB1), `deleteModules?[]` | Copies the file to HOME as `api_<name>`, deletes the named modules, loads with Replace under RAPID mastership, runs CheckProgram (`programErrors`), resets PP to main when there are none. RAPID must be stopped. **The file must be ASCII**: a UTF-8 file with diacritics makes `LoadModuleFromFile` return false (409 "Module was not loaded"). |

## Simulation Setup and controller event log

| Route | Body / query | Notes |
|---|---|---|
| `GET /api/simulation/setup` | — | Active simulation configuration per controller: `autoStartProgram`, `autoStopSimulation`, `runMode`, and per task `active`, `entryPoint`, `runMode`. |
| `POST /api/simulation/setup` | `stationId, controllerId, taskName?` (default T_ROB1), `active?, entryPoint?, autoStartProgram?` | Undo step, `saved:false`. At least one value must be given. |
| `GET /api/controllers/eventlog?controllerId=&count=` | `count` 1..200 (default 30) | Newest messages of the Common category (sequence, number, type, timestamp, title, body XML). First place to look when RAPID does not start in a simulation (e.g. 50xxx "Undefined Load" for tooldata with cog [0,0,0]). |

## Pack and Go

| Route | Body | Notes |
|---|---|---|
| `POST /api/station/packandgo` | `stationId, file` (absolute `.rspag`, folder must exist), `overwrite?`, `abbLibraries?` (`doNotPack` default \| `copy`), `includeExternalMedia?` (default false) | Station must be saved (`stationDirty:false`) and the simulator inactive. Calls RobotStudio's internal `ApiServices.PackAndGo` inside an undo step (without one it fails at the end with "DeltaState not open"): user libraries copied, controller backups created, no password. Returns `success`, `reason` (`PackAndGoFailureReason`), `bytes` and the progress log. Everything in the project folder is packed, so keep stray files out of it. |
