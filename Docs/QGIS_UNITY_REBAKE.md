# Refreshing Unity after QGIS map edits

Save your QGIS layer edits, then verify that the updated GeoJSON files are in
`Assets/MapData`. Unity reads those copies. If the QGIS project macros are
disabled, export the edited layers and copy them into that folder.

| QGIS change | What to refresh |
|---|---|
| Elevation control points | Refresh `elevation_control_points.geojson`. Regenerate `Maps/Elevation-from-points.tif` for the QGIS preview. From the repository root, run `python3 Docs/BakeElevationSurface.py`, then in Unity choose **KeepDriving → Bake Minimap Relief**. |
| Biomes | Refresh `biomes.geojson`, then choose **KeepDriving → Bake Minimap Relief** in Unity. |
| Spawn point, roads, water bodies, rivers, sites, or clearings | Refresh the corresponding GeoJSON files. These changes require no rebake. |

Exit and re-enter Play mode to load the updated data. The elevation bake skips
startup triangulation. The relief bake updates the imagery used by both the
**M** world map and the minimap. Rebake once per batch of relevant QGIS edits.

See [Yanorra map data in Unity](YanorraMap.md) for details.
