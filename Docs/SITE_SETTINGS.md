# Site types and JSON settings

The QGIS **Sites → Sites** layer uses `site_type` to identify what Unity
places at each point. The optional `settings_json` text field is reserved for
per-site overrides. Enter a JSON object in that field, or leave it blank to
use the game's defaults.

## Site types

Use the exact values below in `site_type`.

| Site type | What Unity places | JSON settings |
|---|---|---|
| `Horizon Chain node` | A Horizon Chain node. Supply a unique `id` and a `name`. | `startingChargePercent` |
| `Cabin` | A cabin. Supply a unique `id` and a `name`. | None yet. |
| `WorkTruck` | A drivable work truck. Set its direction with the existing `heading_deg` field. | None yet. |

## Horizon Chain node

### `startingChargePercent`

A number from **0 to 100** representing the percentage of battery capacity
used as the initial charge of each battery when that node starts. A value
of 0 starts the node with empty batteries. An omitted key or blank field
uses the normal starting charge.

```json
{"startingChargePercent": 40}
```

Malformed JSON or an invalid value uses the default charge and logs a
warning with the site name and ID. Other keys can be added to the JSON object
as more settings become available.

## Exporting site edits

Save the layer in QGIS and verify that `Assets/MapData/sites.geojson`
includes the updated `settings_json` value. Unity accepts either a nested
JSON object or a string containing JSON in that export. Re-enter Play mode to reload
the site data. Site edits require no terrain or relief rebake.
See the [QGIS rebake checklist](QGIS_UNITY_REBAKE.md).
