# RobotStudio API Core

An experimental local HTTP bridge for ABB RobotStudio. It provides station status, graphical-object inspection, test-station creation, limited edits to API-created box parts, and experimental robot-library discovery and import. It does not control RAPID, motors, or robot motion. This independent project is not affiliated with or endorsed by ABB.

## Requirements and status

- Windows, RobotStudio 2026.1 or later and a compatible RobotStudio SDK; .NET 10 SDK to build. ABB documents a RobotStudio Premium license requirement for add-ins referencing `ABB.Robotics.RobotStudio.dll`; check the applicable ABB license terms for your installation.
- Tested on one RobotStudio 2026.3 installation: installing an `.rspak`, loading a development DLL, creating an empty station, listing objects, and creating, moving and deleting an API-managed box with selected rejection responses. Other installations, versions, real controllers and concurrent use have not been comprehensively tested.
- This is an early foundation, not a general-purpose robot control API. `GET /api/status` does not report RAPID execution, motor, controller mode or coordinator state.

ABB RobotStudio and its SDK are separate proprietary products. Their DLLs are referenced from the local installation and are not distributed by this repository. Consult ABB's [SDK documentation](https://developercenter.robotstudio.com/api/robotstudio/) and its license terms.

## Build and offline tests

From the repository root, in PowerShell:

```powershell
dotnet build .\src\RobotStudioApiCore.csproj
dotnet run --project .\tests\RobotStudioApiCore.Tests.csproj
```

The default RobotStudio binary directory is `C:\Program Files (x86)\ABB\RobotStudio 2026\Bin`; it may differ on your machine. Locate the installed `Bin` directory containing `ABB.Robotics.RobotStudio.dll` and, for another installation, pass `-p:RobotStudioBin="X:\path\to\RobotStudio\Bin"` to `dotnet build`. The offline tests cover request policy and scene-request validation; they do not exercise RobotStudio or HTTP.

## Loading the add-in

`src/RobotStudioApiCore.rsaddin.template` is a development manifest. Copy it to an appropriate RobotStudio add-in location with a `.rsaddin` extension, replace its placeholder path with the build output directory, and follow ABB's [add-in instructions](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Add-Ins/Running-an-Add-In.html). An experimental `.rspak` was installed and loaded on one RobotStudio 2026.3 installation; installation on another system remains unverified. If another copy of this add-in is already registered, RobotStudio may report duplicate application identifiers; inspect the installed versions and loaded assembly path before testing. Do not replace a DLL loaded by a running RobotStudio process. Preserve the current station, unsaved work, controller state and simulation results before restarting.

To build an experimental `.rspak` locally, run `.\scripts\package.ps1` in PowerShell. It creates an archive in `dist` and refuses to overwrite an existing archive; it does not install the package. Follow ABB's [package installation instructions](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Add-Ins/Installing-an-Add-In.html) in a suitable test environment.

### Local script configuration

Both scripts accept `-RobotStudioBin` (the installed RobotStudio `Bin` directory, default `C:\Program Files (x86)\ABB\RobotStudio 2026\Bin`) and `-DotNet` (a .NET 10 SDK executable, default `dotnet` on `PATH`). Supply paths for your own machine; these examples are placeholders:

```powershell
.\scripts\package.ps1 -RobotStudioBin 'C:\path\to\RobotStudio\Bin' -DotNet 'C:\path\to\dotnet.exe' -Version '0.1.0'
.\scripts\development.ps1 -RobotStudioBin 'C:\path\to\RobotStudio\Bin' -DotNet 'C:\path\to\dotnet.exe'
```

`scripts/development.ps1` is an experimental local helper, not a general installer. It builds and deploys an autoloading development add-in under `%LOCALAPPDATA%\ABB\DistributionPackages2\VitalikMk.RobotStudioApiCore-Dev-0.1.0`; `-PackagesDirectory` overrides the parent directory if your installation uses a different location. Existing destination directories must contain the helper's marker file. The script refuses to run while RobotStudio is running and never closes it: first preserve open projects, stations, controller data, simulations and temporary objects. It does not test package installation.

Inspect installed copies and listeners before deployment: multiple copies can conflict on port 8766. The helper does not change other add-ins by default. To disable autoload in a specific existing production Core manifest, explicitly pass `-DisableAutoloadManifest 'C:\path\to\RobotStudioApiCore.rsaddin'`; the script checks its ApplicationId and changes that file in place. Record its prior setting if you need to restore it. Review other copies separately. `-Launch` starts RobotStudio after deployment and attempts to verify the loaded assembly path; startup and automatic verification are not yet reliable. It does not close or restart an already running instance. If verification fails, inspect the actual state before retrying.

## API and security

When loaded, the bridge listens on `http://127.0.0.1:8766/`. It creates a fresh token in `%LOCALAPPDATA%\RobotStudioApiCore\token.txt` at startup. Supply the token in the `X-RobotStudio-Token` request header. Requests with an `Origin` header or a Host other than `127.0.0.1:8766` are rejected. Do not expose the listener to a network, publish the token, or print it in logs. Other local processes able to read the token file can access the API; this is not a security boundary against them.

For example, after loading the add-in, obtain status without displaying the token:

```powershell
$token = (Get-Content "$env:LOCALAPPDATA\RobotStudioApiCore\token.txt" -Raw).Trim()
Invoke-RestMethod 'http://127.0.0.1:8766/api/status' -Headers @{ 'X-RobotStudio-Token' = $token }
```

- `GET /api/status`: active station name and file path, dirty flag, simulation state, loaded assembly path and UTC timestamp. Station fields may be null.
- `GET /api/simulation`: simulator `state`, current virtual `timeMilliseconds`, active `stationId` (null when no station is active), and `timestampUtc`. The time is the ABB simulator's current time, not wall-clock elapsed time. This read does not report RAPID execution or controller state and does not start or stop simulation.
- `POST /api/simulation/start`, `POST /api/simulation/stop`: experimental asynchronous simulation operations described below.
- `GET /api/objects`: graphical objects in the active station, including global translations in metres and Euler ZYX angles in radians. Returns HTTP 409 with `No active station` if no station is active. An object origin is not necessarily its TCP or geometric centre.
- `POST /api/station/create-test`: creates and saves a new empty station under `%LOCALAPPDATA%\RobotStudioApiCore\TestStations` and opens an add-in-owned graphical view. It requires no open projects and a simulator state of `Init`, `Ready` or `Stopped`. It does not copy a station or create a controller or motion. The graphical view is a separate add-in window, not a guarantee of the full native project workflow. A timeout or error can occur after station creation or saving; inspect the actual state and files before retrying.
- `POST /api/parts/box`, `/api/parts/move`, `/api/parts/delete`: experimental box-part edits described below.
- `GET /api/library/robots`, `POST /api/robots`, `GET /api/jobs/{jobId}`, `GET /api/robots/{objectId}/joints`: experimental robot import and model joint inspection described below.
- `GET /api/library/robotware`, `GET /api/controllers`: RobotWare package discovery and station virtual controller inspection.
- `GET /api/targets`, `POST /api/targets`: list and create station targets for virtual controller motion tasks.

For `POST /api/station/create-test`, send an explicitly empty body (`Content-Length: 0`); otherwise HTTP.sys may return 411 before the request reaches the add-in. For example, with the `$token` variable from above:

```powershell
Invoke-RestMethod 'http://127.0.0.1:8766/api/station/create-test' -Method Post -Headers @{ 'X-RobotStudio-Token' = $token } -Body ''
```

Do not close an active station, stop a simulation or run robot motion merely to test this API. Use a separately agreed test scenario and preserve unsaved data and transient objects.

### Experimental simulation operations

`POST /api/simulation/start` and `POST /api/simulation/stop` accept `application/json`, for example `{"requestId":"00112233445566778899aabbccddeeff","stationId":"<exact stationId from status>"}`. Supply a new lowercase 32-hex UUID per operation. An accepted request returns HTTP 202 and `jobId` equal to `requestId`; poll `GET /api/jobs/{jobId}`. The request ID is shared with robot-import jobs: the same ID and byte-identical body on the same simulation route returns the existing job, while a different route or body returns 409. Job retention, process-restart loss and uncertain results have the same limits described below for robot import.

At execution, the exact active station must still match. Start requires simulator state `Ready` or `Stopped`; stop requires `Running` or `Paused`. A failed precondition is reported in the job. A successful job means the ABB SDK call returned; its result includes a state and time snapshot, which may have changed again by the time it is read. An SDK error after invocation or a station switch is reported as an uncertain outcome. Inspect actual station and simulator state before taking further action; do not blindly retry. `GET /api/simulation` reports the simulator, not RAPID or physical controller state.

Start may load the simulation configuration's saved initial state, start RAPID or trigger simulated motion and other station logic; stop may alter or remove transient data. They are intended only for an explicitly authorized scenario. These operations share the UI queue with station work; a long or stuck operation can delay them and `/api/simulation`, and job state is volatile. **The API stop is not an emergency stop or a guaranteed stop mechanism.** Establish an independent stop and recovery plan.

### RobotWare and virtual controller inspection

`GET /api/library/robotware` lists RobotWare distribution package candidates in the current user's default ABB package directory. The response includes `package` and `packageVersion`, derived from the directory name (for example `ABB.RobotWare-6.16.3007` and `6.16.3007`), sorted by numeric version descending. Missing or unsupported package locations can yield an empty array. A listed package does not establish compatibility with a given mechanism or the version a controller is running.

After creating a controller in RobotStudio, call `GET /api/controllers`. Match its `stationId` to the intended station. Compare each controller's `mappingState` and the `mechanicalUnits[].objectId` values with the imported robot's ID from `GET /api/objects`. An unlinked unit has a null `objectId`. `controllerId` identifies the controller object in the station and `systemState` reports its SDK state. An active station with no virtual controllers returns an empty array. With no active station the route returns 409. This inventory reads only virtual controllers in the active station and does not report RAPID execution or motor state. Automated creation from layout is not yet available.

### Experimental station targets

After creating a virtual controller in RobotStudio, use `GET /api/controllers` and `GET /api/objects` to identify its mapped robot. Create a target using `POST /api/targets` with `Content-Type: application/json` and this shape:

```json
{"stationId":"<exact active station ID>","robotId":"<robot object GUID>","name":"AboveA","translation":[0.35,0,0.3],"rotation":[0,0,0],"workobject":"wobj0"}
```

`translation` uses world metres. `rotation` uses world Euler ZYX angles as `[x,y,z]` in radians. The optional `workobject` defaults to `wobj0` and must resolve to one existing fixed workobject in the robot task. The caller must specify the active station and a robot mapped to exactly one virtual controller motion task. With an inactive simulator, the API creates the target as one undo step and returns HTTP 200 with `target` and `saved: false`. An invalid body returns 400. A station mismatch, an unavailable or ambiguous mapping/workobject, or a duplicate or unavailable RAPID name returns 409. On timeout, check the target list before retrying.

`GET /api/targets` returns the active station ID, units and a `targets` array for its virtual controller motion tasks. Each target includes `targetId`, `Name`, `taskId`, `robotId` (null if unmapped), `workobject`, world pose and `configurationStatus`. No active station returns 409. New targets have configuration status `Undefined`. Creation updates only the station model. It neither calculates reachability nor writes or executes RAPID. Verify the configuration, TCP and clearances before using a target in a path.

### Experimental scene edits

These operations require an active station whose `stationId` matches the value returned by `GET /api/status` or `GET /api/objects`, simulator state `Init`, `Ready` or `Stopped`, and no station virtual controllers or attachments. These checks do not establish the state of external controllers or RAPID. Use only a suitable, separately authorized test station; do not assume these guards make changes safe around real equipment. Each edit is an undo step and is not saved automatically. Creation, translation, rotation and deletion were checked through the API on a single empty test station in RobotStudio 2026.3; graphical display, persistence across reloads, real controllers and concurrent use remain unverified.

Send `application/json`, a known `Content-Length` of at most 4096 bytes, and the token header. All fields are required; unknown or duplicate fields are rejected. Coordinates and box dimensions are in metres, rotation is Euler ZYX `[x,y,z]` in radians, and pose is absolute in the world frame. `size` must contain three positive finite numbers; all vectors contain three finite numbers with absolute values at most 10000. Names and IDs are nonempty strings of at most 128 characters. Obtain the object ID from the create response or object listing, not from its display name.

```json
POST /api/parts/box
{"stationId":"<stationId>","name":"Box","size":[0.2,0.1,0.1],"translation":[0,0,0],"rotation":[0,0,0]}

POST /api/parts/move
{"stationId":"<stationId>","objectId":"<objectId>","translation":[0.3,0,0],"rotation":[0,0,0]}

POST /api/parts/delete
{"stationId":"<stationId>","objectId":"<objectId>"}
```

Move and delete accept only root-level box parts created through this API during the current add-in session. Existing objects, robot mechanisms and parts from earlier sessions are not editable through these endpoints. The in-memory eligibility list is lost on restart; undo, manual changes or a station switch can also make an object ineligible. A successful response contains `stationId`, `objectId`, `operation` and `saved: false`. Invalid input returns 400; absent or changed station, blocked simulator/controller/attachment state and ineligible parts return 409. Authentication and request policy errors retain their existing behavior. A 500, timeout or lost response can mean a partial or completed change: inspect the station and object list before any retry. Requests are serialized on the UI thread, but do not provide idempotency keys or optimistic concurrency for intervening manual changes. Existing clients with strict response schemas should account for the added `stationId` field in status and object-list responses.

For a repeatable live check, create a separate station with `POST /api/station/create-test`, inspect its status and verify the loaded DLL, then run `scripts/test-scene.ps1 -ExpectedStationId '<id from status>' -ExpectedAssemblyPath 'C:\path\to\loaded\RobotStudioApiCoreDevelopment.dll'`. The helper checks the active station ID, its test-station path, the loaded DLL path and simulator state before testing. It creates, moves and deletes one uniquely named box, verifies the world pose and selected rejection cases, and can leave the station dirty. It stops on an uncertain outcome without automatically retrying or cleaning up; inspect the station before any further action. These checks do not replace independent controller and session safety checks.

### Experimental robot import and jobs

`GET /api/library/robots` lists candidates from per-user `%LOCALAPPDATA%\ABB\DistributionPackages2\ABB.RobotStudio.Models.IRB*` packages only, with at most 2000 files. Other RobotStudio package locations and non-IRB models are not discovered. Each returned `model` is an opaque package-and-library identifier; it is not a filesystem path to supply yourself. A listed library is a candidate, not proof it contains a usable robot or matches a RobotWare version. On RobotStudio 2026.3 the tester imported an IRB 120, read six model joint values and repeated the same request without creating a second mechanism. Controller creation and robot motion remain unverified.

`POST /api/robots` accepts an `application/json` body of at most 4096 bytes:

```json
{"requestId":"<32 lowercase hexadecimal UUID characters>","stationId":"<active station ID>","model":"<exact model from catalog>","translation":[0,0,0],"rotation":[0,0,0]}
```

Generate a new UUID **before** sending the request and retain both the ID and exact JSON body. On acceptance the endpoint returns HTTP 202 and `jobId`, equal to `requestId`; `GET /api/jobs/{jobId}` returns `queued`, `running`, `done` or `failed`, with `result`, `error` and `outcomeUncertain`. Resubmitting the exact same body and ID while the job remains recorded returns the existing ID; a different body with that ID returns 409. Equivalence is byte-for-byte JSON text, including whitespace and property order. Admission can fail with 503 when the queue or job store is full. Existing request policy and 400/404 validation errors also apply.

Jobs are held **only in memory**; restarting RobotStudio loses them, and a 404 after restart or expiry does not prove that the import did not happen. The store holds up to 64 jobs and removes completed jobs on later submissions after at least one hour; queued and running jobs are not expired. If an SDK call starts and then fails, or the station changes during import, the job is marked failed with `outcomeUncertain: true`: an object may already exist. Inspect the station before taking further action. Do not retry a mutation after an unknown job, lost process, timeout or uncertain outcome. Job polling stays available during import, but other queued station operations wait until it completes.

Import checks the exact active station ID, inactive simulator state, absence of virtual controllers and attachments, and an available UI synchronization context. It then imports a selected library and sets the robot's world pose (metres and Euler ZYX `[x,y,z]` radians). The operation may leave the station dirty and does not save it or create a virtual controller. Existing scene-edit controller restrictions still apply. `GET /api/robots/{objectId}/joints` reports the active station's model joint values and types: rotations are radians and linear axes metres. These are model values, not proof of controller mode, RAPID state or physical position. The API does not yet create controllers, synchronized RAPID programs or gripper logic.

## Station paths

`GET /api/paths` reads station paths; `POST /api/paths` creates an unsynchronized
path from existing target IDs. See the [API contract](docs/paths.md).
This stage does not synchronize or execute RAPID.

## Tools and controller state

`GET /api/controllers/state` reads RAPID and motor state independently of the
simulator. `GET/POST /api/tools` reads or creates station tooldata with explicit TCP
and a simple body attached to the flange. Paths accept an optional `toolId`.
See the [API contract](docs/tools-and-controller-state.md) for request examples
and response semantics.

## Save the station

`POST /api/station/save` saves the active station to its existing file, with station
ID and expected-file checks. Controller/RAPID data is not saved by this operation.
See the [save contract](docs/station-save.md).

## Smart Component gripper preparation

`GET/POST /api/grippers` reads or prepares a disabled gripper assembly using ABB
Attacher, Detacher and LogicGate components, associated with an API-created tool.
This phase exposes configuration only, without executing grip/release or writing
controller signals. See the [API contract](docs/grippers.md).

## Primitive geometry

`POST /api/parts/primitive` creates a box, cylinder or sphere as a new root Part.
Creation is available with virtual controllers when RAPID is confirmed stopped
and motors off. Dimensions use metres; pose uses World metres/radians.
See the [API contract](docs/primitives.md).

## Contributing

Please open an issue to discuss substantive changes before submitting a pull request. Run the offline tests before submitting. A full add-in build requires a compatible local ABB installation; the CI workflow only runs offline tests and does not validate the add-in or RobotStudio integration.

## License

The code in this repository is available under the [MIT License](LICENSE). ABB software, SDK and trademarks remain subject to ABB's terms.
