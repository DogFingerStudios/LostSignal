# Yanorra map data in Unity

Keep spawn_point.geojson and sites.geojson in Assets/MapData. Unity imports
the QGIS files directly. Set exactly one spawn point and give each Horizon
Chain node a unique id and a name. The KeepDriving scene already references
the data files and SatelliteDish prefab. Update the files in place so their
Unity asset references stay intact.

The spawn point selects the logical starting tile and the player's position
within the terrain already in the scene. That terrain and its hand-placed
objects keep their scene coordinates. The streamed terrain uses a common
vertical offset to meet the authored terrain at the spawn, and blends to
the authored height along the starting tile edges. The grid is 500 m per
tile and the streamer loads at most nine terrain tiles. Map-created dishes
are kept independently of terrain for the current play session.

Keep elevation_control_points.geojson in Assets/MapData. Unity interpolates
the saved height_m values on a triangulated surface. The KeepDriving scene
loads the baked surface from elevation_surface.bytes to skip startup
triangulation. After exporting new control points, regenerate the bake from
the repository root:

```sh
python3 Docs/BakeElevationSurface.py
```

After exporting elevations or biomes, run **KeepDriving → Bake Minimap Relief**
in Unity to refresh the imagery used by both the world map and minimap.
Standalone builds rebake that imagery automatically.

Reenter Play Mode to load the updated bake, or rebuild a standalone game.
Unity falls back to triangulating the GeoJSON if the bake is missing or its
source files have changed. Keep a point at each world corner to control
heights along the edges. Missing corners use elevation.bytes, or 0 m if
that asset is absent. The QGIS GeoTIFF is for previewing terrain in QGIS.
Scenes without control points can use elevation.bytes directly.

Scene-authored terrain, trees, and props remain in place. Seeded height,
tree, and water generation is disabled for streamed tiles.
