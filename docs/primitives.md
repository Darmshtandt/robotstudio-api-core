# Primitive parts

POST `/api/parts/primitive` creates one permanent, unattached root Part with solid
geometry through the public ABB SDK. Shapes are `box`, `cylinder` and `sphere`.
It does not move robot axes, modify existing objects or write controller data.

Send application/json, 1–4096 bytes, with the existing localhost token:

```json
{"stationId":"<status.stationId>","name":"Product","shape":"box","translation":[1,0,0],"rotation":[0,0,0],"size":[0.05,0.05,0.05]}
```

For `cylinder`, replace size with `"radius":0.025,"height":0.05`.
For `sphere`, replace size with `"radius":0.025`.
All fields for the chosen shape are required; other shape dimensions, unknown or
duplicate fields and nulls are rejected. There are no defaults. stationId/name
are nonempty strings of at most 128 characters. Names must be unique among station
root graphic components, compared case-insensitively.

Translation is the Part's World origin in metres; rotation is World Euler ZYX
`[x,y,z]` radians. Each pose vector has exactly 3 finite numbers with absolute
value at most 10000. Box size has 3 positive finite numbers; radius and height are
positive finite scalars. Each dimension is at most 100 metres. These numeric bounds
do not guarantee acceptance of extreme sizes by the geometry kernel.

Geometry is created in the Part's local frame: box uses SDK identity origin and
extends along positive local axes by size; cylinder's base centre is local zero,
with height along positive local Z; sphere is centred at local zero. The requested
World pose is applied to the Part after creating its body. A returned origin is
not necessarily the geometry centre. Rotating a sphere still changes its Part frame.

The exact active station must match stationId, with simulator Init, Ready or
Stopped; protected ST_Palletizing_80 station names/files are rejected. If station
virtual controllers exist, every one must be observable through PC SDK with
RAPID Stopped and MotorsOff. Unavailable or unknown states fail closed. Existing
attachments are allowed because this operation creates a separate root Part.
No controller means no controller-state check is needed. These are preconditions,
not an interlock against subsequent controller changes or external systems.

200 returns `{stationId,objectId,name,shape,translation,rotation,saved:false}`.
GET `/api/objects` reads the created Part by objectId. Creation is one Undo step;
SDK failure rolls it back. Use POST station/save to persist the result separately.
New geometry can be selected as gripper productId if it meets that endpoint's
product requirements. It is not automatically associated with a gripper or tool.

400: invalid body/media type/size. 409: missing/stale/protected station, active
simulator, unavailable/running/motors-on controller, or duplicate root name.
401/403 retain token/host/origin policy; other methods return 405. 503 means queue
full or timeout; 500 means unexpected SDK/geometry failure. Errors are
`{error:string}`. Requests use the existing UI queue; no request IDs, replay cache
or version preconditions are provided. Same occupied name returns 409. After a
timeout/500/lost response inspect actual objects before retrying. Undo/manual
deletion can free the name; an identical later request can then create a new object.

Existing `/api/parts/box`, `/move` and `/delete` retain their stricter requirement
of no virtual controllers or attachments. New primitives enter the same session
eligibility registry, but move/delete still apply those restrictions and lose
eligibility after add-in restart. This route does not relax editing of existing
objects or add a generic deletion surface.

Public SDK reference: [Body solid creation methods](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Body.html).
