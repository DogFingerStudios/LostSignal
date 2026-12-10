using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TerrainStream))]
    public sealed class WorldMap : MonoBehaviour
    {
        [SerializeField] private bool showSpawnedTileOutline = true;
        [SerializeField, Min(0f), Tooltip("Show the yellow outline at this map width in kilometers or closer.")]
        private float spawnedTileOutlineMaxWidthKm = 100f;
        [SerializeField] private bool showSpawnedTileGrid = true;
        [SerializeField, Min(0f), Tooltip("Show the individual tile lines at this map width in kilometers or closer.")]
        private float spawnedTileGridMaxWidthKm = 12.5f;

        [SerializeField] private List<MapMarker> trackedMarkers = new();

        internal void TrackMarker(MapMarker marker) => trackedMarkers.Add(marker);

        private TerrainStream _stream;
        private const float MinSpan = 10f;
        [SerializeField, Min(0.01f)] private float startingWidthKm = 50f;
        [SerializeField] private UnityEngine.Audio.AudioMixerGroup zoomOutput;
        private static readonly Color Panel = new(.06f, .10f, .10f);
        private static readonly Color Border = new(.35f, .46f, .43f);
        private static readonly Color NodeColor = new(1f, .72f, .29f);
        private static readonly Color PlayerColor = new(.42f, 1f, .92f);
        private static readonly Color TileOutline = new(1f, .91f, .2f);
        private static readonly Color TileGrid = new(.15f, .17f, .18f, .55f);
        private readonly HashSet<Vector2Int> _loadedTiles = new();
        private readonly List<(Vector2 Position, bool IsCabin)> _mapSites = new();
        private Node[] _sceneNodes;
        private Texture2D _playerArrow, _house;
        private BakedMinimap _relief;
        private float _span;
        private Vector2 _viewCenter;
        private Vector2 _lastPointer;
        private bool _dragging;
        private AudioSource _zoomSource;
        private AudioClip _zoomTick;
        private GUIStyle _label, _title, _centered;

        public bool IsOpen { get; private set; }
        public float WidthKm => Mathf.Min(_span, MaxSpan(MapRect())) / 1000f;

        private void Awake()
        {
            _stream = GetComponent<TerrainStream>();
            _span = Mathf.Clamp(startingWidthKm * 1000f, MinSpan, YanorraMap.WorldSize);
            _relief = new BakedMinimap();
        }

        private void OnDisable() => Close();

        private void Update() => _relief.Pump();

        public bool TryOpen(Vector3 position)
        {
            if (!isActiveAndEnabled || !_stream.HasSource) return false;
            _viewCenter = _stream.ToMapPosition(position);
            _stream.CollectWorldMapSites(_mapSites);
            _sceneNodes = Object.FindObjectsByType<Node>(FindObjectsSortMode.None);
            IsOpen = true;
            return true;
        }

        public void Close()
        {
            IsOpen = false;
            _dragging = false;
        }

        public void Navigate(Vector2 pointer, bool pressed, bool held, int zoom)
        {
            Rect map = MapRect();
            if (map.width <= 0 || map.height <= 0) return;
            Rect view = GetView(map);
            if (pressed) _dragging = map.Contains(pointer);
            if (!held) _dragging = false;
            if (_dragging)
            {
                Vector2 delta = pointer - _lastPointer;
                if (!pressed)
                    _viewCenter = view.center - new Vector2(delta.x, -delta.y) * (view.width / map.width);
            }
            _lastPointer = pointer;
            view = GetView(map);
            _viewCenter = view.center;
            if (zoom == 0) return;

            float maxSpan = MaxSpan(map);
            float next = Mathf.Clamp(zoom > 0 ? view.width * .5f : view.width * 2f,
                Mathf.Min(MinSpan, maxSpan), maxSpan);
            if (Mathf.Approximately(next, view.width)) return;

            if (map.Contains(pointer))
            {
                // Keep the map location under the pointer stable unless we hit a world edge.
                var fromCenter = new Vector2((pointer.x - map.center.x) / map.width,
                    (map.center.y - pointer.y) / map.height);
                _viewCenter += Vector2.Scale(fromCenter,
                    new Vector2(view.width - next, view.height - next * map.height / map.width));
            }
            _span = next;
            _viewCenter = GetView(map).center;
            PlayZoomTick(zoom);
        }

        private void PlayZoomTick(int direction)
        {
            if (!_zoomSource)
            {
                _zoomSource = gameObject.AddComponent<AudioSource>();
                _zoomSource.playOnAwake = false;
                _zoomSource.spatialBlend = 0f;
                _zoomSource.outputAudioMixerGroup = zoomOutput;
            }
            if (!_zoomTick) _zoomTick = CreateZoomTick();
            _zoomSource.pitch = direction > 0 ? 1.12f : .88f;
            _zoomSource.Stop();
            _zoomSource.PlayOneShot(_zoomTick, .32f);
        }

        private static AudioClip CreateZoomTick()
        {
            const int sampleRate = 24000;
            var samples = new float[1200];
            for (int i = 0; i < samples.Length; i++)
            {
                float time = i / (float)sampleRate;
                float envelope = Mathf.Min(1f, i / 48f) * Mathf.Pow(1f - i / (float)samples.Length, 3f);
                samples[i] = Mathf.Sin(2f * Mathf.PI * 860f * time) * envelope * .45f;
            }
            var clip = AudioClip.Create("World map zoom tick", samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static Rect MapRect() =>
            new Rect(50f, 60f, Screen.width - 100f, Screen.height - 120f);

        private static float MaxSpan(Rect map) =>
            YanorraMap.WorldSize * Mathf.Min(1f, map.width / map.height);

        private Rect GetView(Rect map)
        {
            float width = Mathf.Min(_span, MaxSpan(map));
            float height = Mathf.Min(YanorraMap.WorldSize, width * map.height / map.width);
            return new Rect(Mathf.Clamp(_viewCenter.x - width * .5f, 0f, YanorraMap.WorldSize - width),
                Mathf.Clamp(_viewCenter.y - height * .5f, 0f, YanorraMap.WorldSize - height), width, height);
        }

        public void Draw(Vector3 player, float heading, MissionManager missions = null)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (_label == null)
            {
                _label = new GUIStyle(GUI.skin.label) { fontSize = 13 };
                _label.normal.textColor = new Color(.87f, .92f, .89f);
                _title = new GUIStyle(_label) { fontSize = 21, fontStyle = FontStyle.Bold };
                _centered = new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter };
            }

            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0, 0, 0, .87f));
            Rect map = MapRect();
            if (map.width <= 0 || map.height <= 0) return;
            Fill(new Rect(map.x - 16, map.y - 42, map.width + 32, map.height + 88), Panel);
            Fill(new Rect(map.x - 1, map.y - 1, map.width + 2, map.height + 2), Border);
            Fill(map, Panel);
            Vector2 playerPosition = _stream.ToMapPosition(player);
            Rect world = GetView(map);
            _relief.Draw(map, world);
            _stream.DrawMapRoutes(map, world);
            GUI.Label(new Rect(map.x, map.y - 40, map.width, 35), "YANORRA", _title);
            string span = world.width >= 1000f ? $"{world.width / 1000f:0.##} km" : $"{world.width:0.#} m";
            GUI.Label(new Rect(map.xMax - 104, map.y - 36, 104, 24), span + " wide", _label);
            GUI.Label(new Rect(map.xMax - 32, map.y + 8, 24, 20), "N ↑", _centered);

            foreach (var (position, isCabin) in _mapSites)
            {
                if (!Contains(world, position)) continue;
                Vector2 point = Project(position, map, world);
                if (isCabin)
                {
                    if (!_house) _house = Minimap.CreateHouseIcon();
                    Minimap.DrawIcon(_house, point, 16f, 0f, Minimap.CabinColor);
                }
                else
                    DrawNode(point);
            }
            foreach (var node in _sceneNodes)
            {
                if (!node || node.gameObject.scene != _stream.gameObject.scene || _stream.IsSpawnedMapSite(node)) continue;
                Vector2 position = _stream.ToMapPosition(node.transform.position);
                if (Contains(world, position)) DrawNode(Project(position, map, world));
            }

            _stream.DrawMapWaterBodies(map, world);
            bool showOutline = showSpawnedTileOutline && WidthKm <= spawnedTileOutlineMaxWidthKm;
            bool showGrid = showSpawnedTileGrid && WidthKm <= spawnedTileGridMaxWidthKm;
            if (showOutline || showGrid)
            {
                HighlightSpawnedTiles(_stream, map, world, showOutline, showGrid);
            }

            foreach (var marker in trackedMarkers)
            {
                if (!marker || !marker.CanDraw) continue;
                Vector2 position = _stream.ToMapPosition(marker.Position);
                if (Contains(world, position)) marker.Draw(Project(position, map, world));
            }
            missions?.DrawMapObjectives(map, world, false);
            if (!_playerArrow)
            {
                _playerArrow = Minimap.CreateIcon("World map player arrow", true);
            }
            if (Contains(world, playerPosition))
                Minimap.DrawIcon(_playerArrow, Project(playerPosition, map, world), 18f, heading, PlayerColor);

            DrawNode(new Vector2(map.x + 6, map.yMax + 23));
            GUI.Label(new Rect(map.x + 16, map.yMax + 10, 144, 26), "Horizon Chain node", _label);
            if (map.width >= 300)
            {
                Minimap.DrawIcon(_playerArrow, new Vector2(map.x + 160, map.yMax + 23), 12f, 0f, PlayerColor);
                GUI.Label(new Rect(map.x + 168, map.yMax + 10, 75, 26), "You", _label);
            }
            if (map.width >= 520)
                GUI.Label(new Rect(map.xMax - 245, map.yMax + 10, 165, 26), "Drag to pan · Scroll to zoom", _label);
            GUI.Label(new Rect(map.xMax - 78, map.yMax + 10, 78, 26), "M / Esc close", _label);
        }

        private void HighlightSpawnedTiles(TerrainStream stream, Rect map, Rect world, bool showOutline, bool showGrid)
        {
            stream.CollectLoadedTiles(_loadedTiles);
            const int size = YanorraMap.TileSize;
            foreach (var tile in _loadedTiles)
            {
                var sw = new Vector2(tile.x * size, tile.y * size);
                var ne = sw + Vector2.one * size;
                var nw = new Vector2(sw.x, ne.y);
                var se = new Vector2(ne.x, sw.y);
                bool eastLoaded = _loadedTiles.Contains(tile + Vector2Int.right);
                bool northLoaded = _loadedTiles.Contains(tile + Vector2Int.up);
                if (showGrid)
                {
                    if (eastLoaded) DrawTileEdge(se, ne, map, world, TileGrid, 1f);
                    if (northLoaded) DrawTileEdge(nw, ne, map, world, TileGrid, 1f);
                }
                if (showOutline)
                {
                    if (!_loadedTiles.Contains(tile + Vector2Int.left)) DrawTileEdge(sw, nw, map, world, TileOutline, 2f);
                    if (!eastLoaded) DrawTileEdge(se, ne, map, world, TileOutline, 2f);
                    if (!_loadedTiles.Contains(tile + Vector2Int.down)) DrawTileEdge(sw, se, map, world, TileOutline, 2f);
                    if (!northLoaded) DrawTileEdge(nw, ne, map, world, TileOutline, 2f);
                }
            }
        }

        private static void DrawTileEdge(Vector2 start, Vector2 end, Rect map, Rect world, Color color, float width)
        {
            if (end.x < world.xMin || start.x > world.xMax ||
                end.y < world.yMin || start.y > world.yMax) return;

            Vector2 a = Project(start, map, world);
            Vector2 b = Project(end, map, world);
            if (start.x == end.x && a.y > b.y)
            {
                float x = Mathf.Clamp(a.x - width * .5f, map.xMin, map.xMax - width);
                Fill(new Rect(x, b.y, width, a.y - b.y), color);
            }
            else if (start.y == end.y && b.x > a.x)
            {
                float y = Mathf.Clamp(a.y - width * .5f, map.yMin, map.yMax - width);
                Fill(new Rect(a.x, y, b.x - a.x, width), color);
            }
        }

        private static bool Contains(Rect world, Vector2 point) =>
            point.x >= world.xMin && point.x <= world.xMax && point.y >= world.yMin && point.y <= world.yMax;

        private static Vector2 Project(Vector2 position, Rect map, Rect world)
        {
            float east = Mathf.Clamp01((position.x - world.xMin) / world.width);
            float north = Mathf.Clamp01((position.y - world.yMin) / world.height);
            return new Vector2(map.x + east * map.width, map.yMax - north * map.height);
        }

        private static void DrawNode(Vector2 position)
        {
            Matrix4x4 original = GUI.matrix;
            GUIUtility.RotateAroundPivot(45f, position);
            Fill(new Rect(position.x - 4.5f, position.y - 4.5f, 9, 9), Panel);
            Fill(new Rect(position.x - 3f, position.y - 3f, 6, 6), NodeColor);
            GUI.matrix = original;
        }

        private static void Fill(Rect rect, Color color, float radius = 0f) =>
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, 0f, radius);

#if UNITY_EDITOR
        private static Color32[] BuildTerrainPixels(YanorraMap.Elevation elevation, Rect world, int resolution,
            WoodlandBiomes woodland, CancellationToken token)
        {
            var heights = new float[resolution * resolution];
            float step = world.width / resolution;
            for (int z = 0; z < resolution; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < resolution; x++)
                    heights[z * resolution + x] = elevation.Sample(world.xMin + (x + .5) * step, world.yMin + (z + .5) * step);
            }

            var pixels = new Color32[heights.Length];
            var lowland = new Color(.21f, .38f, .31f);
            var upland = new Color(.60f, .59f, .37f);
            var peaks = new Color(.87f, .80f, .66f);
            var light = new Vector3(-.55f, .73f, .40f).normalized;
            var range = Mathf.Max(1, elevation.Max - elevation.Min);
            for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++)
            {
                int i = z * resolution + x;
                double mapX = world.xMin + (x + .5) * step;
                double mapZ = world.yMin + (z + .5) * step;
                if (mapX < 0 || mapX > YanorraMap.WorldSize || mapZ < 0 || mapZ > YanorraMap.WorldSize)
                {
                    pixels[i] = new Color32(20, 33, 31, 255);
                    continue;
                }
                float height = Mathf.Clamp01((heights[i] - elevation.Min) / range);
                float east = heights[z * resolution + Mathf.Min(x + 1, resolution - 1)] -
                    heights[z * resolution + Mathf.Max(x - 1, 0)];
                float north = heights[Mathf.Min(z + 1, resolution - 1) * resolution + x] -
                    heights[Mathf.Max(z - 1, 0) * resolution + x];
                var normal = new Vector3(-east * 18f, 2f * step, -north * 18f).normalized;
                float shade = .68f + .39f * Mathf.Clamp01(Vector3.Dot(normal, light));
                Color color = height < .55f ? Color.Lerp(lowland, upland, height / .55f)
                    : Color.Lerp(upland, peaks, (height - .55f) / .45f);
                pixels[i] = new Color(color.r * shade, color.g * shade, color.b * shade);
            }

            woodland?.ShadeMap(pixels, resolution, world);
            return pixels;
        }

        public static void BakeMinimapArchive(TextAsset controlPoints, TextAsset fallback, TextAsset biomes, TextAsset bake, string output)
        {
            var elevation = controlPoints ? new YanorraMap.Elevation(controlPoints, fallback, bake) : new YanorraMap.Elevation(fallback);
            var woodland = biomes ? new WoodlandBiomes(biomes, 0) : null;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));
            string draft = output + ".tmp";
            var offsets = new long[BakedMinimap.TileCount];
            try
            {
                using (var file = System.IO.File.Create(draft))
                using (var writer = new System.IO.BinaryWriter(file))
                {
                    writer.Write(BakedMinimap.Magic);
                    writer.Write(BakedMinimap.TileCount);
                    file.Position += offsets.Length * sizeof(long);
                    for (int level = 0; level < BakedMinimap.Sides.Length; level++)
                    {
                        int side = BakedMinimap.Sides[level], resolution = BakedMinimap.Resolutions[level];
                        for (int z = 0; z < side; z++)
                        {
                            int row = z, currentLevel = level;
                            var data = new byte[side][];
                            Parallel.For(0, side, x =>
                            {
                                Rect tile = BakedMinimap.TileBounds(currentLevel, x, row);
                                float gutter = tile.width / resolution;
                                Rect padded = Rect.MinMaxRect(tile.xMin - gutter, tile.yMin - gutter,
                                    tile.xMax + gutter, tile.yMax + gutter);
                                var colors = BuildTerrainPixels(elevation, padded, resolution + 2, woodland, CancellationToken.None);
                                using var buffer = new System.IO.MemoryStream();
                                using (var zip = new System.IO.Compression.DeflateStream(buffer,
                                    System.IO.Compression.CompressionLevel.Fastest, true))
                                {
                                    var rgb = new byte[colors.Length * 3];
                                    for (int i = 0; i < colors.Length; i++)
                                    {
                                        rgb[3 * i] = colors[i].r;
                                        rgb[3 * i + 1] = colors[i].g;
                                        rgb[3 * i + 2] = colors[i].b;
                                    }
                                    zip.Write(rgb, 0, rgb.Length);
                                }
                                data[x] = buffer.ToArray();
                            });
                            for (int x = 0; x < side; x++)
                            {
                                offsets[BakedMinimap.TileId(level, x, z)] = file.Position;
                                writer.Write(data[x].Length);
                                writer.Write(data[x]);
                            }
                        }
                    }
                    file.Position = 8;
                    foreach (long offset in offsets) writer.Write(offset);
                }
                BakedMinimap.ReadTile(draft, 0, BakedMinimap.Resolutions[0] + 2);
                BakedMinimap.ReadTile(draft, BakedMinimap.TileCount - 1, BakedMinimap.Resolutions[2] + 2);
                if (System.IO.File.Exists(output)) System.IO.File.Replace(draft, output, null);
                else System.IO.File.Move(draft, output);
            }
            finally
            {
                if (System.IO.File.Exists(draft)) System.IO.File.Delete(draft);
            }
        }
#endif

        private void OnDestroy()
        {
            _relief?.Dispose();
            if (_zoomSource) Object.Destroy(_zoomSource);
            if (_zoomTick) Object.Destroy(_zoomTick);
            if (_playerArrow) Object.Destroy(_playerArrow);
            if (_house) Object.Destroy(_house);
        }
    }
}
