# Gameplay Tuning Reference

Keep Driving source locations for the road materials and truck ground contact settings we discussed. Values below reflect the project files checked on November 29, 2026.

## Third-person camera zoom

Scroll up to move the camera closer and down to move it farther away. Walking and driving keep separate zoom distances. The wheel controls the camera during third-person gameplay.

In the **KeepDriving** scene, select the GameObject with the **Prototype Controller** component and edit these fields. Values are distances from the camera pivot in meters.

| Inspector field | X (nearest) | Y (farthest) | Starting distance |
| --- | --- | --- | --- |
| Walking Camera Zoom Range | 3.5 m | 7 m | 4 m |
| Driving Camera Zoom Range | 6 m | 11 m | 7 m |

Lower X to allow closer zoom or raise Y to allow wider zoom. Keep Y at least as large as X. The camera can temporarily pull closer to avoid obstacles. The defaults and `CameraZoomStep` are in [PrototypeController.cs](../Assets/KeepDriving/PrototypeController.cs#L25).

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

## Truck weight, gravity, and road shoulders

Open the [ZIL130 Cover prefab](../Assets/ZIL130_MilitaryTruck/Prefabs/ZIL130_Cover.prefab) and edit **Car Motion → Ground Contact → Gravity Multiplier**. It defaults to `1.5`, about `14.7 m/s²` downward with standard project gravity. Increase it for shorter jumps and faster descents. A value of `1` uses the project gravity as-is. The controller applies this in its vertical motion calculation, including when it decides whether the truck stays in contact over a crest.

The prefab’s **Rigidbody → Mass** is `1200 kg`. The truck is kinematic, so Mass and Use Gravity do not control its fall speed. Use **Gravity Multiplier** to tune how heavy it feels in the air.

| Source location | What to tweak |
| --- | --- |
| [CarMotion.cs](../Assets/KeepDriving/CarMotion.cs#L40) | `gravityMultiplier` is the serialized per-truck setting. `lowSpeedContactLimit` is `7 m/s`, `lowSpeedContactTolerance` is `0.12 m`, and `contactTolerance` is `0.003 m`. Raising the tolerances helps keep tires in contact over drops and can reduce jumps at crests. See [Car Motion](CAR_MOTION.md) for the rest of the driving settings. |
| [PrototypeController.cs](../Assets/KeepDriving/PrototypeController.cs#L533) | The truck samples terrain and collider height for tire support. The road mesh lift is used for skid marks, so crossing a painted shoulder does not inject upward speed. A real rise in the terrain can still launch the truck at a crest. |
| [PrototypeController.cs](../Assets/KeepDriving/PrototypeController.cs#L91) | `TireGroundGap` is tire clearance above the sampled surface, currently `0.01 m`. Increase it slightly if the treads clip into the ground. |
| [TerrainStream.cs](../Assets/KeepDriving/TerrainStream.cs#L152) | The third argument to `AddLandRoute()` controls visual mesh height. The offsets are `0.15 m` for dirt roads, `0.10 m` for service tracks, and `0.05 m` for footpaths. |

## Woodland tree density

- **Density within a biome.** Edit `vegetation_density` in the QGIS **Biomes** layer. `0` leaves the biome ground texture with no procedural trees. `0.5` fills roughly half of eligible tree cells, and `1` fills all eligible cells. `0.999999999` is effectively `1`. [Density parsing](../Assets/KeepDriving/WoodlandBiomes.cs#L50)
- **Maximum tree count and spacing.** Edit `CellsPerTile` in [WoodlandBiomes.cs](../Assets/KeepDriving/WoodlandBiomes.cs#L14). A 500 m tile uses an 80 × 80 grid by default, with at most one tree per 6.25 m cell. Try `100` for 5 m cells and 56% more potential placements per tile.
- **What to expect.** A finer grid reshuffles tree positions and can increase rendering and collider costs. Roads, water, the player spawn area, and site-clearing polygons still exclude trees. [Tree placement](../Assets/KeepDriving/WoodlandBiomes.cs#L127) · [Vegetation exclusions](../Assets/KeepDriving/TerrainStream.cs#L785)


## Grassland ground and grass density

- **When grass appears.** Grass detail is prepared in the background after the initial terrain window is ready. The closest patches within draw distance are prepared first, including patches across tile boundaries. Unity installs each patch on the main thread. The queue follows the player as they move.
- **Grass visibility.** **Grassland Draw Distance** on Terrain Stream defaults to 120 m. Grass tiles use at least this distance for Unity terrain details.
- **Total grass clumps.** In [WoodlandBiomes.GenerateGrass()](../Assets/KeepDriving/WoodlandBiomes.cs#L171), `ClumpsPerSquareMeter = .24f` is the shared maximum-density target before exclusions. Each cell's expected count is `vegetation_density × ClumpsPerSquareMeter × cell area × local variation`. Variation ranges from `0.65` to `1.35`. The code randomly rounds fractional counts and caps each cell at 16 clumps. Raise `ClumpsPerSquareMeter` to add more of every grass type. A biome density of `0` removes its generated clumps while leaving ground paint in place.
- **How much of each grass type.** In [TerrainStream.LoadGrassland()](../Assets/KeepDriving/TerrainStream.cs#L860), the two `weights.Add` calls control the mix. With the current scene slots, `grass01.tga` gets 78%, `grass02.tga` 2%, Short Meadow Tuft 17%, and Tall Meadow Tuft 3%. Raise one weight to give that type a larger share of the same total. The weights are relative and follow the order of valid assets in the billboard and mesh lists.
- **Billboard grass tint.** In `LoadGrassland()`, `healthyColor` and `dryColor` set the billboard color range. The main grass uses olive RGB `(0.30, 0.36, 0.17)` and dark olive `(0.15, 0.18, 0.09)`. The accent grass uses muted straw RGB `(0.38, 0.39, 0.24)` and darker straw `(0.23, 0.21, 0.12)`. [Billboard tint settings](../Assets/KeepDriving/TerrainStream.cs#L880)
- **Ground texture blend.** `NewGrasslandGroundShare = .45f` gives grassland 45% ambientCG Grass 002 and 55% original `ground01.tga`. This changes the terrain paint, while clump density is controlled separately. [Blend setting](../Assets/KeepDriving/TerrainStream.cs#L56) · [Paint calculation](../Assets/KeepDriving/TerrainStream.cs#L744)
- **Grid and rendering.** `GrassDetailResolution = 128` sets the per-tile placement grid. Because the formula accounts for cell area, raising resolution mainly gives finer placement and more work per tile. The starting tile uses its existing detail resolution when preserving authored details. Unity's **Detail Density** and **Detail Distance** on the source terrain are copied to streamed tiles and affect how much of the generated detail is drawn. [Grid setting](../Assets/KeepDriving/TerrainStream.cs#L114) · [Terrain detail settings](../Assets/KeepDriving/TerrainStream.cs#L635)


## Minimap position and size

Select the top-level **Minimap** GameObject in the KeepDriving Hierarchy to see a layout preview in Scene view. The preview shows the frame, grid, and legend. The live map, routes, and markers appear in the Game view while playing.

- **Size on screen.** In the Minimap Inspector, **Screen Width** and **Screen Height** each have their own screen-height fraction and pixel limits. The scene starts with a fraction of 0.5 and limits of 120–220 px on both axes. Raise **Maximum Screen Width** to allow a wider map. Increase **Width Fraction Of Screen Height** too if the desired width does not reach that cap. [Layout fields](../Assets/KeepDriving/Minimap.cs#L11)
- **Position on screen.** **Right Inset** and **Bottom Inset** default to 24 px and 42 px. Increase the right inset to move the square left, or the bottom inset to move it up. The frame extends 8 px on each side, 26 px above, and 28 px below. [Layout calculation](../Assets/KeepDriving/Minimap.cs#L134)
- **Zoom and world coverage.** **Starting Width**, **Minimum Width**, and **Maximum Width** are 300 m, 10 m, and 50,000 m. These control east–west coverage. North–south coverage follows the map aspect ratio, keeping the same scale on both axes.

## World map padding

The **M** world map gets its viewport from [`WorldMap.MapRect()`](../Assets/KeepDriving/WorldMap.cs#L142). It currently leaves **50 px** on each side and **60 px** at the top and bottom.

```csharp
private static Rect MapRect() =>
    new Rect(50f, 60f, Screen.width - 100f, Screen.height - 120f);
```

The first two values are the left and top margins. Subtract the sum of both side margins from `Screen.width` and the sum of the top and bottom margins from `Screen.height`. For example, to leave 72 px on each side, change the first value to `72f` and subtract `144f` from `Screen.width`.

The map frame extends beyond the viewport by 16 px on each side, 42 px above, and 46 px below to make room for the title and controls. Zoom and drag bounds use the viewport dimensions automatically. Padding changes require no rebake.

## Rain intensity and density

In the KeepDriving scene, select **WeatherController** in the Hierarchy. **Rain Intensity** can be adjusted during Play mode. It defaults to **0.9** in the **Rain** preset. At **0** rainfall stops, and **1** gives the heaviest downpour. The slider also affects rain audio, ground splashes, and road wetness. [Inspector setting](../Assets/KeepDriving/WeatherController.cs#L22)

To increase the number of falling drops at every slider value, edit the emission rate in `UpdateRain()`. For example, multiply the current rate by `1.15f` for about 15% more drops per second. [Rain emission](../Assets/KeepDriving/WeatherController.cs#L327)

```csharp
emission.rateOverTime = underCover ? 0f : 1.15f * intensity * Mathf.Lerp(550f, 5200f, intensity);
```

`main.maxParticles` in `CreateRain()` caps how many drops can be alive at once. If that cap limits the extra rain near **1**, raise it from `5200` to `6000` to leave room for the example increase. More live particles can cost more to render. No QGIS rebake is needed. [Live particle cap](../Assets/KeepDriving/WeatherController.cs#L195)

## Rain audio

Assign loopable clips to **Soft Rain Clip**, **Medium Rain Clip**, and **Hard Rain Clip** on **WeatherController**. The active rain intensity crossfades between their reference levels of **0.2**, **0.5**, and **1.0**. Blank slots are skipped, and leaving all three blank uses the generated rain loop. All rain clips use the Master Audio Mixer’s **SFX** group and are muffled under a roof or in the truck cab.

## Snow intensity

In the KeepDriving scene, select **WeatherController** and adjust **Snow Intensity** from **0** to **1**. It defaults to **0** and can be changed during Play mode. Snow is independent of **Rain Intensity** and the weather preset. To get heavy rain and snow together, select **Rain** and set both sliders to **1**. Snowflakes drift with the wind and disappear under cover.

## Snow accumulation and tracks

**Maximum Snow Coverage** on **WeatherController** caps the visible snow on terrain and roads. It defaults to **0.9**. **Snow Accumulation Seconds** defaults to **60** at full snowfall. Lower **Snow Intensity** builds snow more slowly. **Snow Melt Seconds** defaults to **150** for a full cover after snowfall stops.

Bubba leaves alternating footprints, and the truck leaves tire tracks on snow-covered ground during normal driving. Continued snowfall gradually fills the impressions. Recent marks use map coordinates so they stay aligned across terrain tile and world-origin changes. Coverage is visual and requires no QGIS rebake.

## Road puddles

On **WeatherController**, **Puddle Fill Seconds** defaults to **60**. This is the time to reach maximum coverage at full rain intensity. At the default rain intensity of **0.9**, it takes about **67 seconds** from dry roads. Small puddles appear first and spread as more rain falls. **Puddle Drain Seconds** defaults to **100** and sets the time for fully grown puddles to drain once rainfall stops.

Puddles form in fixed patches on flatter parts of roads, tracks, and paths. They keep their positions as terrain tiles stream in and out, and nearby raindrops make larger ripples where they land in puddles. The effect runs in the route shader and requires no QGIS rebake. [WeatherController](../Assets/KeepDriving/WeatherController.cs) and [route shader](../Assets/KeepDriving/RouteEdgeLit.shader)

## Daylight

Select **Sun** in the KeepDriving Hierarchy. In its Light component, **Intensity** is `1.3` and **Color** is warm white RGB `(1.00, 0.96, 0.89)`. The previous settings were intensity `2` and pure white. Adjust intensity to change direct daylight, or move the color toward white to reduce the warm tint. [Sun Light settings](../Assets/Scenes/KeepDriving.unity#L695)

## Distance fog

In Unity, open **Window → Rendering → Lighting → Environment → Other Settings**. The KeepDriving scene uses **Linear** fog with **Start 90 m**, **End 425 m**, and gray-green RGB **(0.42, 0.47, 0.44)**. Lower Start to bring haze closer or raise End to keep the background clearer. Adjust the fog color against the horizon. [Scene fog settings](../Assets/Scenes/KeepDriving.unity#L17)

## Color grade

Select **Daylight Color Grade** in the Hierarchy and open its Volume profile. **Color Adjustments** uses **Post Exposure −0.2 EV** and **Saturation −12**. Move either value toward zero for a brighter or more colorful look. **Player Camera** has **Post Processing** enabled. The scene profile also zeros out Bloom and Vignette and sets Tonemapping to None so the pipeline sample profile does not add those effects. [Daylight Volume profile](../Assets/Settings/KeepDrivingDaylightProfile.asset)

## Generated hill and ridge smoothing

Select the terrain object with **Terrain Stream** in the KeepDriving scene. Restart Play mode after changing either control so the tiles are regenerated.

| Inspector setting | Default | Effect |
|---|---:|---|
| Terrain Smoothing Radius | 35 m | Increase to round ridges over a wider area. The radius rounds to the nearest heightmap sample interval and supports values from 0 to 80 m. |
| Terrain Smoothing Strength | 0.75 | Increase toward 1 to use more of the filtered height. Set to 0 to use raw map elevations. |

Smoothing applies to generated tiles. Tiles share filter samples across their borders and blend into the authored starting terrain. **Streaming Grid Size** controls how many tiles load around the player independently of smoothing.
