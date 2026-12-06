# Save the current station

`POST /api/station/save` persists the active station model to its existing `.rsstn` (or `.rsstnx` inside a RobotStudio 2026 project)
file using public ABB `Project.Save()`. This is a disk write, not an Undo step.
It does not save/export controller RAPID or create a controller backup.

Request: application/json, 1–4096 bytes; both strings required, unknown/duplicate
fields and nulls rejected. Read both values from fresh `GET /api/status`:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>"}
```

stationId is at most 128 characters; expectedStationFile is at most 1024. The path
must match the station's existing full path, case-insensitively, without path
normalization. It is an expected-value precondition, not a destination path.
Save As, initial save, creating missing files, arbitrary destinations and protected
ST_Palletizing_80 station names/files are unsupported. File must exist and be
writable. Simulator must be Init, Ready or Stopped. Every station controller must
be observable through PC SDK with RAPID Stopped; no motor-state change is made.
No controller means that this controller precondition is vacuously satisfied.

200: `{stationId,stationFile,saved:true,stationDirty:false,wasDirty,controllerDataSaved:false}`.
The handler calls Save only when dirty and checks the resulting station state and
file existence. No full reopen/content verification is implied. A clean station
returns success with wasDirty=false and performs no Save call. Other open projects
and their unsaved data are not included.

400: invalid body/media type/size. 409: no/stale station, protected station, file
mismatch/missing/read-only, active simulator, unavailable or non-stopped controller.
401/403 retain token/host/origin policy; other methods return 405. 503 means queue
full or timeout; 500 means unexpected save/read failure. Errors are `{error:string}`.
After timeout/500/lost response inspect stationDirty and the actual file before
retrying; disk writes cannot be rolled back by this endpoint. There is no request
ID, replay cache or file-version concurrency check. Requests are serialized on the
UI thread. Repeated saves can persist intervening manual edits; station/path checks
do not prove which edits the user intended to save.
