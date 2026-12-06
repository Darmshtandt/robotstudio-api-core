# Controller panel, mapping and tools from library components (fork: station-building)

All bodies are `application/json` with `stationId`; IDs are station object GUIDs; metres/radians.

| Route | Body | Notes |
|---|---|---|
| `POST /api/controllers/panel` | `controllerId, mode?:auto\|manual, motors?:on\|off` | Virtual controllers only, RAPID must be stopped. Mode via `VirtualPanel` (watched, not `ChangeMode`, which never returns in RS 2026); motors via `Controller.State` under the default user. Manual leaves the controller in GuardStop, so use `auto` + `motors:off` where MotorsOff is required (tools). |
| `POST /api/controllers/restart` | `controllerId, mode?:warm\|istart\|pstart, mapMechanismIds?[], checkBaseFrame?` | `VirtualController.StartAsync`. Mapping works by the robot's library model name: a renamed robot makes RobotStudio show a manual-mapping dialog and the call times out. |
| `POST /api/controllers/taskframe` | `controllerId, taskName?, translation, rotation, updateBaseFrames?` | Moves a mapped robot by its task frame (GUI Set Position); follow with a warm restart. |
| `POST /api/tools/from-component` | `componentId, robotId, taskId, name?, toolData?, mass?(kg, default 1), synchronize?(default true)` | Copies a mounted library tool's `ToolDataInfo` (TCP, CoG, inertia) into the task as RsToolData. Needs RAPID stopped and MotorsOff. |
| `POST /api/objects/delete` | `objectId` | Top-level station objects only, one undo step; attachments to/from it are removed. |
| `POST /api/objects/detach` | `childId, keepPosition?(default true)` | RobotStudio restores the attach-time pose; by default the child stays where it is. |

500 responses carry `at`: the failing method chain (names only, no paths).
