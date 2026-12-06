# Site types and JSON settings

The QGIS **Sites → Sites** layer uses `site_type` to identify what Unity
places at each point. The optional `settings_json` text field is reserved for
per-site overrides. Enter a JSON object in that field, or leave it blank to
use the game's defaults.

## Site types

Use the exact values below in `site_type`.

| Site type | What Unity places | JSON settings |
|---|---|---|
| `Horizon Chain node` | A Horizon Chain node. Supply a unique `id` and a `name`. | `startingChargePercent` is planned. |
| `Cabin` | A cabin. Supply a unique `id` and a `name`. | None yet. |
| `WorkTruck` | A drivable work truck. Set its direction with the existing `heading_deg` field. | None yet. |

## Horizon Chain node

### `startingChargePercent` (planned)

A number from **0 to 100** representing the percentage of battery capacity
available when that node starts. An omitted key or blank field will use
the normal starting charge.

```json
{"startingChargePercent": 40}
```

The Sites export already carries `settings_json`. Unity does not yet read
this setting, so entering the example currently has no effect.

## Exporting site edits

Save the layer in QGIS and verify that `Assets/MapData/sites.geojson`
includes the updated `settings_json` value. Re-enter Play mode to reload
the site data. Site edits require no terrain or relief rebake.
See the [QGIS rebake checklist](QGIS_UNITY_REBAKE.md).
