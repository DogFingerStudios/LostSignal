# Gameplay Tuning Reference

Keep Driving source locations for the road materials and truck ground contact settings we discussed. Values below reflect the project files checked on November 29, 2026.

## Road and trail appearance

In Unity, select the route material under `Assets/_Game/Textures`. Edit **Tint → Alpha** for center opacity, **Tint → RGB** for color and brightness, or **Edge Fade Width (m)** for the fade along both shoulders.

| Route | Material | Tint RGB | Center opacity | Base fade width |
| --- | --- | --- | --- | --- |
| Dirt road | [Dirt Road.mat](../Assets/_Game/Textures/DirtRoad/Dirt%20Road.mat#L61) | `0.96, 0.95, 0.92` | `0.98` | `1.0 m` |
| Service track | [Service Track.mat](../Assets/_Game/Textures/ServiceTrack/Service%20Track.mat#L61) | `0.97, 0.96, 0.93` | `0.98` | `1.0 m` |
| Footpath | [Footpath.mat](../Assets/_Game/Textures/FootPath/Footpath.mat#L48) | `0.95, 0.94, 0.91` | `0.98` | `1.0 m` |

- **Transparency.** In the material file, edit the `a` component of `_BaseColor`. An alpha of `0.94` gives 94% maximum opacity. Higher values let less terrain show through. [Opacity calculation in RouteEdgeLit.shader](../Assets/KeepDriving/RouteEdgeLit.shader#L86)
- **Brightness.** Adjust the `r`, `g`, and `b` components of `_BaseColor` together. Values closer to `1` preserve more of the source texture brightness. The alpha component controls transparency separately.
- **Edge fade.** Edit `_EdgeFeather` in the material. The shader varies the requested width by roughly ±20% along the route, caps it at the route's half-width, and fades to full transparency at the edge. The material's saved value takes precedence over the shader default. [Fade calculation in RouteEdgeLit.shader](../Assets/KeepDriving/RouteEdgeLit.shader#L69)

The earlier tuning pass used `0.94` opacity and a `0.5 m` base fade. To reproduce it, set both values on all three materials.

## Truck jumping at road shoulders

| Source location | What to tweak |
| --- | --- |
| [TerrainStream.cs — route definitions](../Assets/KeepDriving/TerrainStream.cs#L152) | The **third argument** to each `AddLandRoute()` call is the mesh's height above terrain in meters. Current values are `0.15` for dirt roads, `0.10` for service tracks, and `0.05` for footpaths. Smaller values bring the road closer to the terrain and can let terrain show through uneven sections. |
| [PrototypeController.cs — GroundAt()](../Assets/KeepDriving/PrototypeController.cs#L663) | The current code adds the route height to terrain ray hits. This makes the tire support height step up at the shoulder. The previously discussed fix was to remove that addition from tire support while keeping it for skid mark placement. The current version still applies it to tire support. |
| [PrototypeController.cs — grounded vertical speed](../Assets/KeepDriving/PrototypeController.cs#L534) | The controller carries the frame-to-frame rise in support height into the next physics step as vertical speed. This is how a height step can turn into a jump. Real slope and crest behavior also uses this calculation. |
| [PrototypeController.cs — TireGroundGap](../Assets/KeepDriving/PrototypeController.cs#L91) | This is the tire clearance above the sampled surface, currently `0.01 m`. Increase it slightly if the treads clip the underlying terrain. |
| [CarMotion.cs — Ground Contact](../Assets/KeepDriving/CarMotion.cs#L40) | `lowSpeedContactLimit` is `7 m/s`, `lowSpeedContactTolerance` is `0.12 m`, and `contactTolerance` is `0.003 m`. Higher tolerances keep the truck grounded across larger drops and also make it less likely to leave real crests. See [Car Motion](CAR_MOTION.md) for the rest of the driving settings. |


## Woodland tree density

- **Density within a biome.** Edit `vegetation_density` in the QGIS **Biomes** layer. `0` leaves the biome ground texture with no procedural trees. `0.5` fills roughly half of eligible tree cells, and `1` fills all eligible cells. `0.999999999` is effectively `1`. [Density parsing](../Assets/KeepDriving/WoodlandBiomes.cs#L50)
- **Maximum tree count and spacing.** Edit `CellsPerTile` in [WoodlandBiomes.cs](../Assets/KeepDriving/WoodlandBiomes.cs#L14). A 500 m tile uses an 80 × 80 grid by default, with at most one tree per 6.25 m cell. Try `100` for 5 m cells and 56% more potential placements per tile.
- **What to expect.** A finer grid reshuffles tree positions and can increase rendering and collider costs. Roads, water, the player spawn area, and site-clearing polygons still exclude trees. [Tree placement](../Assets/KeepDriving/WoodlandBiomes.cs#L127) · [Vegetation exclusions](../Assets/KeepDriving/TerrainStream.cs#L785)
