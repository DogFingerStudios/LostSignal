using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Terrain), typeof(TerrainCollider))]
    public sealed class TerrainStream : MonoBehaviour
    {
        [SerializeField] private TextAsset spawnGeoJson;
        [SerializeField] private TextAsset sitesGeoJson;
        [SerializeField] private TextAsset elevation;
        [SerializeField] private TextAsset elevationControlPoints;
        [SerializeField] private Node satelliteDish;
        [SerializeField] private GameObject cabinPrefab;
        [SerializeField] private TextAsset roadsGeoJson;
        [SerializeField] private Material dirtRoadMaterial;
        [SerializeField] private Material serviceTrackMaterial;
        [SerializeField] private Material footpathMaterial;
        [SerializeField] private TextAsset waterwaysGeoJson;
        [SerializeField] private TextAsset waterBodiesGeoJson;

        [Header("Woodland")]
        [SerializeField] private TextAsset biomesGeoJson;
        [SerializeField, Tooltip("Tree prefabs used inside Woodland polygons.")]
        private GameObject[] woodlandTreePrefabs = Array.Empty<GameObject>();

        [Header("Grassland")]
        [SerializeField, Tooltip("Optional grass mesh prefabs used as instanced terrain details.")]
        private GameObject[] grasslandGrassPrefabs = Array.Empty<GameObject>();
        [SerializeField, Tooltip("Grass clump textures used as terrain billboards.")]
        private Texture2D[] grasslandGrassTextures = Array.Empty<Texture2D>();

        [SerializeField, Min(1), Tooltip("Tiles per side, including the player's tile. Even values round up so the grid stays centered.")]
        private int streamingGridSize = 5;

        [Header("Biome Ground")]
        [SerializeField] private Texture2D grassAndWoodlandGround;
        [SerializeField] private Texture2D scrubAndBarrenGround;

        private const int BiomePaintResolution = 128;
        private const byte WetlandMask = 4;
        private const float WetlandOpacity = .42f;
        private readonly List<(WoodlandBiomes Area, byte Surface)> _groundBiomes = new();
        private TerrainLayer[] _biomeLayers;
        private Texture2D _wetlandTint;

        private int WindowRadius => Mathf.Max(1, streamingGridSize) / 2;
        private const float OriginShiftDistance = 1600f;
        private const float RiverDepth = 10f, StreamDepth = 5f, SeasonalStreamDepth = 1f;
        private const float RoadsideTreeBuffer = .5f;
        private const float WorkTruckTreeBuffer = 6f;
        private const int TileSize = YanorraMap.TileSize;

        private readonly Dictionary<Vector2Int, Terrain> _tiles = new();
        private readonly Dictionary<string, GameObject> _siteObjects = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Terrain, List<MeshFilter>> _routeMeshes = new();
        private readonly List<(RouteSurface Surface, Material Material, string Name, Color MapColor, float MapWidth)> _waterways = new();
        private readonly List<(RouteSurface Surface, Material Material, string Name, Color MapColor, float MapWidth)> _landRoutes = new();
        private readonly List<WaterBody> _waterBodies = new();
        private readonly List<Rect> _waterMapMarkers = new();
        private readonly List<GameObject> _roots = new();
        private readonly List<Vector2Int> _expired = new();
        private readonly CancellationTokenSource _shutdown = new();

        private Terrain _source, _startingTerrain;
        private TerrainCollider _startingCollider;
        private TerrainCollider _sourceCollider;
        private TerrainData _sourceData;
        private Vector3 _origin;
        private Vector2Int _originTile;
        private YanorraMap.Point _spawn;
        private YanorraMap.Elevation _elevation;
        private Dictionary<Vector2Int, List<YanorraMap.Point>> _sites;
        private List<YanorraMap.Point> _workTruckSites;
        private readonly List<Vector2> _cabinClearings = new();
        private float _cabinClearingRadius;
        private float[,] _sourceHeights;
        private float _datumOffset, _baseY, _heightRange, _sourceHeightSize;
        private GameObject _sitesRoot;
        private GameObject _startingTreeColliders;
        private static readonly ProfilerMarker PrepareTileMarker = new("TerrainStream.PrepareTile");
        private static readonly ProfilerMarker InstallTileMarker = new("TerrainStream.InstallTile");
        private static readonly ProfilerMarker UnloadTilesMarker = new("TerrainStream.UnloadTiles");
        private static readonly ProfilerMarker AttachRoutesMarker = new("TerrainStream.AttachRoutes");
        private static readonly ProfilerMarker CarveWaterMarker = new("TerrainStream.CarveWater");
        // Use a coarser grid to reduce startup work while retaining the demo clump sizes.
        private const int GrassDetailResolution = 256;
        private WoodlandBiomes _grassland;
        private DetailPrototype[] _grassPrototypes;
        private bool _hasPrimaryGrassTexture;
        private WoodlandBiomes _woodland;
        private TreePrototype[] _woodlandPrototypes;
        private Task<(float[,] Ground, float[,] Carved, TreeInstance[] Trees, List<int[,]> Grass, byte[,] Paint)> _pendingHeights;
        private Vector2Int _pendingKey;
        private float _retryAfter;

        public bool HasSource => isActiveAndEnabled && _sourceData && _elevation != null;
        public bool InitialWindowReady { get; private set; }
        public float SpawnHeading => _spawn.Heading;
        internal IReadOnlyList<YanorraMap.Point> WorkTruckSites => _workTruckSites;
        public float RecoveryHeight => _baseY - 20f;

        private void Awake()
        {
            _source = GetComponent<Terrain>();
            _sourceCollider = GetComponent<TerrainCollider>();
            _startingTerrain = _source;
            _startingCollider = _sourceCollider;
            _sourceData = _source.terrainData;
            if (!_sourceData) return;

            try
            {
                if (_sourceData.size.x != TileSize || _sourceData.size.z != TileSize)
                    throw new InvalidOperationException("The authored starting terrain must be 500 m × 500 m.");

                _spawn = YanorraMap.ReadSpawn(spawnGeoJson);
                _sites = YanorraMap.ReadSites(sitesGeoJson);
                _workTruckSites = YanorraMap.ReadWorkTruckSites(sitesGeoJson);
                foreach (var points in _sites.Values)
                foreach (var point in points)
                {
                    if (point.IsCabin ? !cabinPrefab : !satelliteDish)
                        throw new InvalidOperationException($"Assign a prefab for site {point.Name} ({point.Id}).");
                }
                _elevation = elevationControlPoints
                    ? new YanorraMap.Elevation(elevationControlPoints, elevation)
                    : new YanorraMap.Elevation(elevation);
            }
            catch (Exception error)
            {
                Debug.LogError($"Could not load the Yanorra map: {error.Message}", this);
                return;
            }

            _origin = _source.GetPosition();
            _originTile = _spawn.Tile;
            _sourceHeightSize = _sourceData.size.y;
            int resolution = _sourceData.heightmapResolution;
            _sourceHeights = _sourceData.GetHeights(0, 0, resolution, resolution);
            // Keep the authored scene in place and align its local vertical datum at the spawn.
            _datumOffset = GetSpawnPosition(Vector2.zero, 0f).y - _elevation.Sample(_spawn.East, _spawn.North);
            _baseY = Mathf.Min(_origin.y, _elevation.Min + _datumOffset) - RiverDepth;
            _heightRange = Mathf.Max(_origin.y + _sourceData.size.y, _elevation.Max + _datumOffset) - _baseY;
            _source.allowAutoConnect = false;
            if (roadsGeoJson)
            {
                AddLandRoute("dirt road", 5f, .15f, dirtRoadMaterial, new Color(.91f, .72f, .48f), 2f);
                AddLandRoute("service track", 3f, .10f, serviceTrackMaterial, new Color(.82f, .78f, .65f), 1.7f);
                AddLandRoute("footpath", 1.2f, .05f, footpathMaterial, new Color(.94f, .66f, .40f), 1.3f);
            }

            if (waterwaysGeoJson || waterBodiesGeoJson)
            {
                var shader = Resources.Load<Shader>("ProceduralWater");
                if (shader) LoadWaterBodies(shader);
                if (shader && waterwaysGeoJson)
                {
                    AddWaterway(shader, "river", 30f, RiverDepth, new Color(.82f, 1f, 1.12f), 1f, 1f, new Color(.32f, .74f, 1f), 2.7f);
                    AddWaterway(shader, "stream", 8f, StreamDepth, new Color(.95f, 1.15f, 1.03f), 1.15f, 1.35f, new Color(.36f, .9f, .87f), 2.1f);
                    AddWaterway(shader, "seasonal stream", 3f, SeasonalStreamDepth, new Color(1.38f, 1.1f, .72f), .62f, .7f, new Color(.66f, .84f, .94f), 1.5f);
                }
                if (!shader)
                    Debug.LogWarning("The procedural water shader is missing.", this);
            }
            PrepareCabinClearings();
            LoadWoodland();
            LoadGrassland();
            LoadBiomeGround();
            var startingTrees = PrepareWoodland(_spawn.Tile, CancellationToken.None);
            var startingGrass = PrepareGrassland(_spawn.Tile,
                _sourceData.detailResolution > 0 ? _sourceData.detailResolution : GrassDetailResolution, CancellationToken.None);
            var startingPaint = PrepareBiomePaint(_spawn.Tile, _sourceData.alphamapResolution);
            TreeInstance[] authoredTrees = _sourceData.treeInstances;
            var retainedTrees = Array.FindAll(authoredTrees, tree =>
            {
                Vector2 position = TreeMapPosition(_spawn.Tile, tree);
                return !NearWorkTruck(position) && !NearCabin(position);
            });
            bool clearSiteTrees = retainedTrees.Length < authoredTrees.Length;
            Vector2 tileOrigin = new Vector2(_spawn.Tile.x * TileSize, _spawn.Tile.y * TileSize);
            bool clearCabinDetails = _sourceData.detailPrototypes.Length > 0 &&
                _cabinClearings.Exists(center =>
                    (center - new Vector2(Mathf.Clamp(center.x, tileOrigin.x, tileOrigin.x + TileSize),
                        Mathf.Clamp(center.y, tileOrigin.y, tileOrigin.y + TileSize))).sqrMagnitude
                    <= _cabinClearingRadius * _cabinClearingRadius);
            if (HasWater(_spawn.Tile) || startingTrees is { Length: > 0 } || startingGrass != null || startingPaint != null || clearSiteTrees || clearCabinDetails)
                CreateStartingTerrain();
            if (clearSiteTrees)
                _startingTerrain.terrainData.SetTreeInstances(retainedTrees, true);
            if (clearCabinDetails)
                ClearCabinDetails(_startingTerrain.terrainData, tileOrigin);
            ApplyBiomePaint(_startingTerrain.terrainData, startingPaint);
            _tiles.Add(_spawn.Tile, _startingTerrain);
            AttachRoutes(_spawn.Tile, _startingTerrain, carveStartingTerrain: true);
            InstallWoodland(_startingTerrain, startingTrees);
            InstallGrassland(_startingTerrain, startingGrass);
            foreach (var key in _sites.Keys)
            {
                _tiles.TryGetValue(key, out var terrain);
                InstallSites(key, terrain);
            }
        }

        public Vector3 SpawnPosition => GetSpawnPosition(Vector2.zero, 1f);

        internal Vector3 PlayerSpawnWithOffset(Vector2 offset) => GetSpawnPosition(offset, 1f);

        // Supplies a provisional position for an off-window marker, then the exact
        // terrain height once the stream installs that tile.
        internal bool GetVehicleSpawn(YanorraMap.Point point, out Vector3 position)
        {
            Vector2Int key = point.Tile;
            float x = (float)(point.East - key.x * TileSize);
            float z = (float)(point.North - key.y * TileSize);
            if (_tiles.TryGetValue(key, out var terrain))
            {
                float height = terrain.terrainData.GetInterpolatedHeight(x / TileSize, z / TileSize);
                position = terrain.GetPosition() + new Vector3(x, height + .75f, z);
                return true;
            }

            position = _origin + TileOffset(key - _originTile);
            position += new Vector3(x, SampleGround(point.East, point.North) - _origin.y + .75f, z);
            return false;
        }

        private Vector3 GetSpawnPosition(Vector2 offset, float heightOffset)
        {
            Vector2Int key = _spawn.Tile;
            float x = Mathf.Clamp((float)(_spawn.East - key.x * TileSize) + offset.x, 0, TileSize);
            float z = Mathf.Clamp((float)(_spawn.North - key.y * TileSize) + offset.y, 0, TileSize);
            float height = _startingTerrain.GetPosition().y - _origin.y + _startingTerrain.terrainData.GetInterpolatedHeight(x / TileSize, z / TileSize);
            return _origin + TileOffset(key - _originTile) + new Vector3(x, height + heightOffset, z);
        }

        private static Vector3 TileOffset(Vector2Int tile) => new Vector3(tile.x * TileSize, 0, tile.y * TileSize);

        public Vector2Int? GetTile(Vector3 point) => HasSource ? WorldTile(point) : null;

        internal bool HasTerrainAt(Vector3 point) => _tiles.ContainsKey(WorldTile(point));

        internal void DrawMapRoutes(Rect map, Rect world)
        {
            foreach (var route in _landRoutes)
                route.Surface.DrawMap(map, world, route.MapColor, route.MapWidth);
            foreach (var water in _waterways)
                water.Surface.DrawMap(map, world, water.MapColor, water.MapWidth);
        }

        internal void DrawMapWaterBodies(Rect map, Rect world)
        {
            _waterMapMarkers.Clear();
            foreach (var body in _waterBodies) body.DrawMap(map, world, _waterMapMarkers);
        }

        internal YanorraMap.Elevation MapElevation => _elevation;
        internal WoodlandBiomes MapWoodland => _woodland;

        internal void CollectLoadedTiles(HashSet<Vector2Int> tiles)
        {
            tiles.Clear();
            tiles.UnionWith(_tiles.Keys);
        }

        internal bool IsOnLandRoute(Vector3 position) => LandRouteHeightOffset(position) > 0f;

        internal float LandRouteHeightOffset(Vector3 position)
        {
            if (!HasSource) return 0f;
            Vector2Int key = WorldTile(position);
            Vector2 point = ToMapPosition(position);
            float heightOffset = 0f;
            foreach (var route in _landRoutes)
                if (route.Surface.HeightOffset > heightOffset && route.Surface.ContainsRoute(key, point))
                    heightOffset = route.Surface.HeightOffset;
            return heightOffset;
        }

        internal Vector2 ToMapPosition(Vector3 position) => new Vector2(
            _originTile.x * TileSize + (position.x - _origin.x),
            _originTile.y * TileSize + (position.z - _origin.z));

        internal void CollectWorldMapSites(List<(Vector2 Position, bool IsCabin)> positions)
        {
            positions.Clear();
            if (!HasSource) return;
            foreach (var sites in _sites.Values)
            foreach (var site in sites)
                positions.Add((new Vector2((float)site.East, (float)site.North), site.IsCabin));
        }

        internal void CollectMapSitePositions(List<(Vector3 Position, bool IsCabin)> positions)
        {
            positions.Clear();
            if (!HasSource) return;
            foreach (var sites in _sites.Values)
            foreach (var site in sites)
                positions.Add((new Vector3(
                    _origin.x + (float)(site.East - _originTile.x * TileSize),
                    0f,
                    _origin.z + (float)(site.North - _originTile.y * TileSize)), site.IsCabin));
        }

        internal bool IsSpawnedMapSite(Node node) =>
            HasSource && _sitesRoot && node.transform.IsChildOf(_sitesRoot.transform);

        private Vector2Int WorldTile(Vector3 point)
        {
            double east = _originTile.x * TileSize + (double)point.x - _origin.x;
            double north = _originTile.y * TileSize + (double)point.z - _origin.z;
            return new Vector2Int(YanorraMap.TileIndex(east), YanorraMap.TileIndex(north));
        }

        public bool ShiftOriginIfNeeded(Vector3 focus)
        {
            if (!HasSource || (Mathf.Abs(focus.x) <= OriginShiftDistance && Mathf.Abs(focus.z) <= OriginShiftDistance))
                return false;
            Vector2Int center = WorldTile(focus);
            Vector3 shift = TileOffset(center - _originTile);
            if (shift == Vector3.zero) return false;

            gameObject.scene.GetRootGameObjects(_roots);
            foreach (GameObject root in _roots)
                root.transform.position -= shift;

            _originTile = center;
            Physics.SyncTransforms();
            return true;
        }

        public void Pump(Vector3 focus)
        {
            if (!HasSource) return;
            Vector2Int center = WorldTile(focus);
            Vector2Int buffer = Vector2Int.one * WindowRadius;
            var min = Vector2Int.Max(Vector2Int.zero, center - buffer);
            var max = Vector2Int.Min(Vector2Int.one * (YanorraMap.TileCount - 1), center + buffer);

            _expired.Clear();
            foreach (var entry in _tiles)
                if (!Contains(entry.Key, min, max))
                    _expired.Add(entry.Key);
            if (_expired.Count > 0)
            {
                using var sample = UnloadTilesMarker.Auto();
                foreach (var key in _expired) UnloadTile(key);
                RefreshNeighbors();
            }

            if (_pendingHeights?.IsCompleted == true)
            {
                var completed = _pendingHeights;
                _pendingHeights = null;
                if (completed.IsFaulted)
                {
                    Debug.LogException(completed.Exception, this);
                    _retryAfter = Time.unscaledTime + 1f;
                }
                else if (!completed.IsCanceled && Contains(_pendingKey, min, max))
                {
                    using var sample = InstallTileMarker.Auto();
                    var (ground, carved, trees, grass, paint) = completed.Result;
                    Terrain terrain = CreateTile(_pendingKey, ground, paint);
                    _tiles.Add(_pendingKey, terrain);

                    AttachRoutes(_pendingKey, terrain, carved);
                    InstallWoodland(terrain, trees);
                    InstallGrassland(terrain, grass);
                    InstallSites(_pendingKey, terrain);
                    RefreshNeighbors();
                }
            }

            Vector2Int? next = null;
            int distance = int.MaxValue;
            for (int z = min.y; z <= max.y; z++)
            for (int x = min.x; x <= max.x; x++)
            {
                var key = new Vector2Int(x, z);
                if (_tiles.ContainsKey(key)) continue;
                int priority = (key - center).sqrMagnitude;
                if (priority < distance)
                {
                    next = key;
                    distance = priority;
                }
            }

            if (next == null)
            {
                InitialWindowReady = true;
                return;
            }
            if (_pendingHeights != null || Time.unscaledTime < _retryAfter) return;
            Vector2Int requested = next.Value;
            if (requested == _spawn.Tile)
            {
                RestoreSourceTile();
                return;
            }

            _pendingKey = requested;
            CancellationToken token = _shutdown.Token;
            _pendingHeights = Task.Run(() => PrepareTile(requested, token), token);
        }

        public void RestoreSourceTile()
        {
            if (!HasSource || _tiles.ContainsKey(_spawn.Tile)) return;
            SetSourceTileLoaded(true);
            _tiles.Add(_spawn.Tile, _startingTerrain);
            RefreshNeighbors();
        }

        private static bool Contains(Vector2Int key, Vector2Int min, Vector2Int max) =>
            key.x >= min.x && key.x <= max.x && key.y >= min.y && key.y <= max.y;

        private void UnloadTile(Vector2Int key)
        {
            var terrain = _tiles[key];
            _tiles.Remove(key);
            if (terrain == _startingTerrain)
            {
                _startingTerrain.SetNeighbors(null, null, null, null);
                SetSourceTileLoaded(false);
            }
            else
            {
                DestroyTile(terrain);
            }
        }

        private void SetSourceTileLoaded(bool loaded)
        {
            // Keep the scene GameObject and any authored children alive.
            _startingTerrain.enabled = loaded;
            _startingCollider.enabled = loaded;
            if (_startingTreeColliders) _startingTreeColliders.SetActive(loaded);
            if (_routeMeshes.TryGetValue(_startingTerrain, out var routes))
                foreach (var route in routes) route.gameObject.SetActive(loaded);
        }

        private void RefreshNeighbors()
        {
            foreach (var entry in _tiles)
            {
                var key = entry.Key;
                entry.Value.SetNeighbors(Find(key + Vector2Int.left), Find(key + Vector2Int.up),
                    Find(key + Vector2Int.right), Find(key + Vector2Int.down));
            }
            Physics.SyncTransforms();
        }

        private Terrain Find(Vector2Int key) => _tiles.TryGetValue(key, out var terrain) ? terrain : null;

        private (float[,] Ground, float[,] Carved, TreeInstance[] Trees, List<int[,]> Grass, byte[,] Paint) PrepareTile(Vector2Int key, CancellationToken token)
        {
            using var sample = PrepareTileMarker.Auto();
            var ground = SampleTile(key, token);
            token.ThrowIfCancellationRequested();
            var trees = PrepareWoodland(key, token);
            var grass = PrepareGrassland(key, GrassDetailResolution, token);
            var paint = PrepareBiomePaint(key, BiomePaintResolution);
            if (!HasWater(key)) return (ground, null, trees, grass, paint);

            foreach (var water in _waterways)
            {
                if (!water.Surface.HasChannel(key)) continue;
                var carved = (float[,])ground.Clone();
                CarveWater(key, _baseY, _heightRange, carved);
                return (ground, carved, trees, grass, paint);
            }

            // Lake meshes have their own waterline and need no original terrain upload.
            CarveWater(key, _baseY, _heightRange, ground);
            return (ground, null, trees, grass, paint);
        }

        private float[,] SampleTile(Vector2Int key, CancellationToken token)
        {
            int resolution = _sourceHeights.GetLength(0);
            var heights = new float[resolution, resolution];
            for (int z = 0; z < resolution; z++)
            {
                token.ThrowIfCancellationRequested();
                double v = z / (resolution - 1.0);
                for (int x = 0; x < resolution; x++)
                {
                    double u = x / (resolution - 1.0);
                    float height = SampleGround((key.x + u) * TileSize, (key.y + v) * TileSize);
                    heights[z, x] = Mathf.Clamp01((height - _baseY) / _heightRange);
                }
            }
            return heights;
        }

        private float SampleGround(double east, double north)
        {
            float localX = (float)(east / TileSize - _spawn.Tile.x);
            float localZ = (float)(north / TileSize - _spawn.Tile.y);
            float edgeX = Mathf.Clamp01(localX), edgeZ = Mathf.Clamp01(localZ);
            float distance = Mathf.Max(Mathf.Abs(localX - edgeX), Mathf.Abs(localZ - edgeZ));
            if (distance == 0f) return SampleSourceEdge(edgeX, edgeZ);

            float height = _elevation.Sample(east, north) + _datumOffset;
            if (distance >= 1f) return height;
            return Mathf.Lerp(SampleSourceEdge(edgeX, edgeZ), height, Mathf.SmoothStep(0, 1, distance));
        }

        private float SampleSourceEdge(float u, float v)
        {
            int last = _sourceHeights.GetLength(0) - 1;
            float x = u * last, z = v * last;
            int x0 = (int)x, z0 = (int)z;
            int x1 = Mathf.Min(x0 + 1, last), z1 = Mathf.Min(z0 + 1, last);
            float a = Mathf.Lerp(_sourceHeights[z0, x0], _sourceHeights[z0, x1], x - x0);
            float b = Mathf.Lerp(_sourceHeights[z1, x0], _sourceHeights[z1, x1], x - x0);
            return _origin.y + Mathf.Lerp(a, b, z - z0) * _sourceHeightSize;
        }

        private Terrain CreateTile(Vector2Int key, float[,] heights, byte[,] biomePaint)
        {
            var layers = _sourceData.terrainLayers;
            var data = new TerrainData
            {
                heightmapResolution = heights.GetLength(0),
                size = new Vector3(TileSize, _heightRange, TileSize),
                terrainLayers = layers
            };
            data.SetHeights(0, 0, heights);
            if (layers.Length > 0)
            {
                data.alphamapResolution = biomePaint?.GetLength(0) ?? 16;
                int resolution = data.alphamapResolution;
                var paint = new float[resolution, resolution, layers.Length];
                for (int z = 0; z < resolution; z++)
                for (int x = 0; x < resolution; x++)
                    paint[z, x, 0] = 1;
                data.SetAlphamaps(0, 0, paint);
            }

            ApplyBiomePaint(data, biomePaint);

            GameObject tile = Terrain.CreateTerrainGameObject(data);
            SceneManager.MoveGameObjectToScene(tile, gameObject.scene);
            tile.name = $"Terrain ({key.x}, {key.y})";
            tile.layer = _source.gameObject.layer;
            Vector3 position = _origin + TileOffset(key - _originTile);
            position.y = _baseY;
            tile.transform.position = position;
            var terrain = tile.GetComponent<Terrain>();
            ConfigureTerrain(terrain);
            return terrain;
        }

        private bool HasWater(Vector2Int key)
        {
            foreach (var body in _waterBodies)
                if (body.OverlapsTile(key)) return true;
            foreach (var water in _waterways)
                if (water.Surface.HasChannel(key)) return true;
            return false;
        }

        private void CarveWater(Vector2Int key, float tileY, float range, float[,] heights)
        {
            using var sample = CarveWaterMarker.Auto();
            int resolution = heights.GetLength(0);
            var cuts = new float[resolution, resolution];
            foreach (var water in _waterways)
                water.Surface.AccumulateDepth(key, cuts);

            foreach (var body in _waterBodies)
                body.AccumulateCut(key, tileY, range, heights, cuts);

            for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++)
                heights[z, x] = Mathf.Clamp01(heights[z, x] - cuts[z, x] / range);
        }

        private void CreateStartingTerrain()
        {
            // A child terrain reserves space beneath zero while the scene's authored objects stay in place.
            var data = Instantiate(_sourceData);
            data.name = _sourceData.name + " (Runtime water)";
            data.size = new Vector3(TileSize, _sourceHeightSize + RiverDepth, TileSize);
            int resolution = _sourceData.heightmapResolution;
            var heights = new float[resolution, resolution];
            for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++)
                heights[z, x] = (_sourceHeights[z, x] * _sourceHeightSize + RiverDepth) / data.size.y;
            data.SetHeights(0, 0, heights);

            GameObject tile = Terrain.CreateTerrainGameObject(data);
            SceneManager.MoveGameObjectToScene(tile, gameObject.scene);
            tile.name = "Starting terrain (Runtime water)";
            tile.layer = _source.gameObject.layer;
            tile.transform.SetParent(_source.transform, false);
            tile.transform.localPosition = Vector3.down * RiverDepth;
            _startingTerrain = tile.GetComponent<Terrain>();
            _startingCollider = tile.GetComponent<TerrainCollider>();
            ConfigureTerrain(_startingTerrain);
            _startingTerrain.drawTreesAndFoliage = _source.drawTreesAndFoliage;
            _source.enabled = false;
            _sourceCollider.enabled = false;
        }

        private void ConfigureTerrain(Terrain terrain)
        {
            terrain.allowAutoConnect = false;
            terrain.drawInstanced = _source.drawInstanced;
            terrain.heightmapPixelError = _source.heightmapPixelError;
            terrain.materialTemplate = _source.materialTemplate;
            terrain.detailObjectDistance = _source.detailObjectDistance;
            terrain.detailObjectDensity = _source.detailObjectDensity;
        }

        private void InstallSites(Vector2Int key, Terrain terrain)
        {
            if (!_sites.TryGetValue(key, out var points)) return;
            foreach (var point in points)
            {
                float x = (float)(point.East - key.x * TileSize), z = (float)(point.North - key.y * TileSize);
                Vector3 position = terrain
                    ? terrain.GetPosition() + new Vector3(x, terrain.terrainData.GetInterpolatedHeight(x / TileSize, z / TileSize), z)
                    : _origin + TileOffset(key - _originTile) + new Vector3(x, SampleGround(point.East, point.North) - _origin.y, z);

                // Sites already exist when their terrain tiles stream in. Settle them on the finished terrain.
                if (_siteObjects.TryGetValue(point.Id, out var existing))
                {
                    if (existing && terrain)
                        existing.transform.position = position;
                    continue;
                }

                if (!_sitesRoot)
                {
                    _sitesRoot = new GameObject("Authored map sites");
                    SceneManager.MoveGameObjectToScene(_sitesRoot, gameObject.scene);
                }

                Quaternion rotation = Quaternion.Euler(0, point.Heading, 0);
                GameObject instance;
                if (point.IsCabin)
                    instance = Instantiate(cabinPrefab, position, rotation, _sitesRoot.transform);
                else
                {
                    Node dish = Instantiate(satelliteDish, position, rotation, _sitesRoot.transform);
                    dish.NodeName = point.Name;
                    instance = dish.gameObject;
                }
                instance.name = point.Name;
                _siteObjects.Add(point.Id, instance);
            }
        }

        private void LoadBiomeGround()
        {
            if (!biomesGeoJson || !grassAndWoodlandGround || !scrubAndBarrenGround) return;
            try
            {
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "grassland"), 1));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "woodland"), 1));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "scrubland"), 2));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "barren ground"), 2));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "wetland"), WetlandMask));
                _wetlandTint = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "Wetland blue tint" };
                _wetlandTint.SetPixel(0, 0, new Color(.18f, .48f, .61f));
                _wetlandTint.Apply(false, true);
                _biomeLayers = new[]
                {
                    CreateBiomeLayer("Grassland and Woodland", grassAndWoodlandGround),
                    CreateBiomeLayer("Scrubland and Barren Ground", scrubAndBarrenGround),
                    CreateBiomeLayer("Wetland Tint", _wetlandTint)
                };
            }
            catch (Exception error)
            {
                _groundBiomes.Clear();
                Debug.LogWarning($"Could not load biome ground textures: {error.Message}", this);
            }
        }

        private static TerrainLayer CreateBiomeLayer(string name, Texture2D texture) =>
            new TerrainLayer { name = name, diffuseTexture = texture, tileSize = new Vector2(8f, 8f) };

        private byte[,] PrepareBiomePaint(Vector2Int key, int resolution)
        {
            byte[,] mask = null;
            var bounds = new Rect(key.x * TileSize, key.y * TileSize, TileSize, TileSize);
            foreach (var biome in _groundBiomes)
                biome.Area.Rasterize(resolution, bounds, (row, column) =>
                {
                    mask ??= new byte[resolution, resolution];
                    if (biome.Surface == WetlandMask) mask[row, column] |= WetlandMask;
                    else mask[row, column] = biome.Surface;
                });
            return mask;
        }

        private void ApplyBiomePaint(TerrainData data, byte[,] mask)
        {
            if (mask == null) return;
            int resolution = mask.GetLength(0);
            if (data.alphamapResolution != resolution) data.alphamapResolution = resolution;
            var existing = data.terrainLayers;
            float[,,] original = existing.Length > 0 ? data.GetAlphamaps(0, 0, resolution, resolution) : null;
            int baseCount = existing.Length;
            var layers = new List<TerrainLayer>(existing);
            layers.AddRange(_biomeLayers);
            var paint = new float[resolution, resolution, layers.Count];
            for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++)
            {
                int surface = mask[z, x] & (WetlandMask - 1);
                bool wetland = (mask[z, x] & WetlandMask) != 0;
                float dryWeight = wetland ? 1f - WetlandOpacity : 1f;
                if (surface > 0 || original == null)
                    paint[z, x, baseCount + Mathf.Max(0, surface - 1)] = dryWeight;
                else
                    for (int i = 0; i < baseCount; i++) paint[z, x, i] = original[z, x, i] * dryWeight;
                if (wetland) paint[z, x, baseCount + 2] = WetlandOpacity;
            }
            data.terrainLayers = layers.ToArray();
            data.SetAlphamaps(0, 0, paint);
        }

        private void LoadWoodland()
        {
            if (!biomesGeoJson) return;
            var prototypes = new List<TreePrototype>();
            foreach (GameObject prefab in woodlandTreePrefabs ?? Array.Empty<GameObject>())
                if (prefab && !prefab.scene.IsValid()) prototypes.Add(new TreePrototype { prefab = prefab });

            try
            {
                _woodland = new WoodlandBiomes(biomesGeoJson, prototypes.Count);
                _woodlandPrototypes = prototypes.ToArray();
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load woodland biomes: {error.Message}", this);
            }
        }

        private TreeInstance[] PrepareWoodland(Vector2Int key, CancellationToken token)
        {
            if (_woodland == null || _woodlandPrototypes.Length == 0 || !_woodland.OverlapsTile(key)) return null;
            return _woodland.GenerateTile(key, point => ExcludeVegetation(key, point), token);
        }

        private bool ExcludeVegetation(Vector2Int key, Vector2 point)
        {
            var spawn = new Vector2((float)_spawn.East, (float)_spawn.North);
            if ((point - spawn).sqrMagnitude < 12f * 12f || NearWorkTruck(point) || NearCabin(point)) return true;
            foreach (var route in _landRoutes)
                if (route.Surface.ContainsRoute(key, point, includeBuffer: true)) return true;
            foreach (var water in _waterways)
                if (water.Surface.ContainsChannel(key, point)) return true;
            foreach (var body in _waterBodies)
                if (body.ContainsPoint(point)) return true;
            return false;
        }

        private void PrepareCabinClearings()
        {
            foreach (var (key, points) in _sites)
            {
                points.RemoveAll(point =>
                {
                    if (!point.IsCabin) return false;
                    var position = new Vector2((float)point.East, (float)point.North);
                    if (_waterBodies.Exists(body => body.ContainsPoint(position)) ||
                        _waterways.Exists(water => water.Surface.ContainsChannel(key, position)))
                    {
                        Debug.LogError($"Cannot spawn cabin {point.Name} ({point.Id}) in water.", this);
                        return true;
                    }

                    _cabinClearings.Add(position);
                    return false;
                });
            }
            if (_cabinClearings.Count == 0) return;

            // Cover the entire prefab at any heading, then leave room beyond its walls.
            Transform root = cabinPrefab.transform;
            Matrix4x4 toRoot = Matrix4x4.Scale(root.localScale) * root.worldToLocalMatrix;
            float radius = 0f;
            foreach (var renderer in cabinPrefab.GetComponentsInChildren<Renderer>())
            {
                Bounds bounds = renderer.localBounds;
                Matrix4x4 toCabin = toRoot * renderer.transform.localToWorldMatrix;
                for (int corner = 0; corner < 8; corner++)
                {
                    var local = bounds.center + Vector3.Scale(bounds.extents, new Vector3(
                        (corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));
                    Vector3 point = toCabin.MultiplyPoint3x4(local);
                    radius = Mathf.Max(radius, new Vector2(point.x, point.z).magnitude);
                }
            }
            _cabinClearingRadius = radius + 2f;
        }

        private bool NearCabin(Vector2 point)
        {
            float radiusSquared = _cabinClearingRadius * _cabinClearingRadius;
            foreach (Vector2 center in _cabinClearings)
                if ((point - center).sqrMagnitude <= radiusSquared) return true;
            return false;
        }

        private void ClearCabinDetails(TerrainData data, Vector2 tileOrigin)
        {
            int width = data.detailWidth, height = data.detailHeight;
            if (width == 0 || height == 0) return;
            float cellWidth = (float)TileSize / width, cellHeight = (float)TileSize / height;
            for (int layer = 0; layer < data.detailPrototypes.Length; layer++)
            {
                var cells = data.GetDetailLayer(0, 0, width, height, layer);
                for (int z = 0; z < height; z++)
                for (int x = 0; x < width; x++)
                    if (NearCabin(tileOrigin + new Vector2((x + .5f) * cellWidth, (z + .5f) * cellHeight)))
                        cells[z, x] = 0;
                data.SetDetailLayer(0, 0, layer, cells);
            }
        }

        private bool NearWorkTruck(Vector2 point)
        {
            foreach (var site in _workTruckSites)
            {
                double east = point.x - site.East;
                double north = point.y - site.North;
                if (east * east + north * north <= WorkTruckTreeBuffer * WorkTruckTreeBuffer) return true;
            }
            return false;
        }

        private static Vector2 TreeMapPosition(Vector2Int key, TreeInstance tree) =>
            new Vector2((key.x + tree.position.x) * TileSize, (key.y + tree.position.z) * TileSize);

        private void LoadGrassland()
        {
            if (!biomesGeoJson) return;
            var prototypes = new List<DetailPrototype>();
            foreach (Texture2D texture in grasslandGrassTextures ?? Array.Empty<Texture2D>())
            {
                if (!texture) continue;
                // The demo paints mostly the broad green grass, with occasional accent clumps.
                bool primary = prototypes.Count == 0;
                prototypes.Add(new DetailPrototype
                {
                    prototypeTexture = texture,
                    renderMode = DetailRenderMode.GrassBillboard,
                    minWidth = .5f,
                    maxWidth = primary ? 4.16f : 2.14f,
                    minHeight = primary ? .51f : .5f,
                    maxHeight = primary ? 2.22f : 2.82f,
                    noiseSpread = primary ? 5f : .5f,
                    positionJitter = .33f,
                    healthyColor = primary ? new Color(.263f, .537f, 0f) : new Color(.599f, .324f, 1f),
                    dryColor = primary ? new Color(.041f, .206f, 0f) : Color.black,
                    noiseSeed = 17 + prototypes.Count
                });
            }
            _hasPrimaryGrassTexture = prototypes.Count > 0;
            foreach (GameObject prefab in grasslandGrassPrefabs ?? Array.Empty<GameObject>())
                if (prefab && !prefab.scene.IsValid())
                    prototypes.Add(new DetailPrototype { prototype = prefab, usePrototypeMesh = true,
                        renderMode = DetailRenderMode.VertexLit, useInstancing = true, noiseSeed = 17 + prototypes.Count });
            if (prototypes.Count == 0) return;
            try
            {
                _grassland = new WoodlandBiomes(biomesGeoJson, prototypes.Count, "grassland", .75f);
                _grassPrototypes = prototypes.ToArray();
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load grassland biomes: {error.Message}", this);
            }
        }

        private List<int[,]> PrepareGrassland(Vector2Int key, int resolution, CancellationToken token) =>
            _grassland?.GenerateGrass(key, resolution, _hasPrimaryGrassTexture,
                point => ExcludeVegetation(key, point), token);

        private void InstallGrassland(Terrain terrain, List<int[,]> layers)
        {
            if (layers == null) return;
            TerrainData data = terrain.terrainData;
            int resolution = layers[0].GetLength(0);
            var existing = data.detailPrototypes;
            var previousLayers = new List<int[,]>(existing.Length);
            if (data.detailResolution > 0)
                for (int i = 0; i < existing.Length; i++)
                    previousLayers.Add(data.GetDetailLayer(0, 0, resolution, resolution, i));
            else
                data.SetDetailResolution(resolution, 16);

            if (existing.Length == 0)
            {
                data.SetDetailScatterMode(DetailScatterMode.InstanceCountMode);
                data.wavingGrassStrength = .2f;
                data.wavingGrassAmount = .3f;
                data.wavingGrassSpeed = .25f;
                data.wavingGrassTint = new Color(.7f, .6f, .5f);
            }

            var prototypes = new List<DetailPrototype>(existing);
            prototypes.AddRange(_grassPrototypes);
            data.detailPrototypes = prototypes.ToArray();
            for (int i = 0; i < previousLayers.Count; i++)
                data.SetDetailLayer(0, 0, i, previousLayers[i]);
            for (int i = 0; i < layers.Count; i++)
                data.SetDetailLayer(0, 0, existing.Length + i, layers[i]);
        }

        private void InstallWoodland(Terrain terrain, TreeInstance[] trees)
        {
            if (trees == null || trees.Length == 0) return;
            TerrainData data = terrain.terrainData;
            var existingPrototypes = data.treePrototypes;
            var prototypes = new List<TreePrototype>(existingPrototypes);
            var indices = new int[_woodlandPrototypes.Length];
            for (int i = 0; i < _woodlandPrototypes.Length; i++)
            {
                TreePrototype prototype = _woodlandPrototypes[i];
                int index = prototypes.FindIndex(item => item.prefab == prototype.prefab);
                if (index < 0)
                {
                    index = prototypes.Count;
                    prototypes.Add(prototype);
                }
                indices[i] = index;
            }

            var instances = new List<TreeInstance>(data.treeInstances);
            foreach (var generated in trees)
            {
                var instance = generated;
                instance.prototypeIndex = indices[generated.prototypeIndex];
                instances.Add(instance);
            }
            data.treePrototypes = prototypes.ToArray();
            data.SetTreeInstances(instances.ToArray(), true);
            InstallTreeColliders(terrain, trees);
        }

        private void InstallTreeColliders(Terrain terrain, TreeInstance[] trees)
        {
            var root = new GameObject("Woodland trunk colliders");
            root.layer = LayerMask.NameToLayer("Tree Trunks");
            root.transform.SetParent(terrain.transform, false);
            if (terrain == _startingTerrain) _startingTreeColliders = root;

            TerrainData data = terrain.terrainData;
            Vector3 size = data.size;
            var trunks = new CapsuleCollider[_woodlandPrototypes.Length];
            for (int i = 0; i < trunks.Length; i++)
                trunks[i] = _woodlandPrototypes[i].prefab.GetComponent<CapsuleCollider>();

            foreach (var tree in trees)
            {
                var trunk = trunks[tree.prototypeIndex];
                float radius = (trunk ? trunk.radius : .2f) * tree.widthScale;
                float height = (trunk ? trunk.height : 2.5f) * tree.heightScale;
                float centerY = (trunk ? trunk.center.y : 1.15f) * tree.heightScale;
                Vector3 point = tree.position;
                var collider = root.AddComponent<CapsuleCollider>();
                collider.center = new Vector3(point.x * size.x,
                    data.GetInterpolatedHeight(point.x, point.z) + centerY, point.z * size.z);
                collider.radius = radius;
                collider.height = Mathf.Max(height, radius * 2f);
            }

        }

        private void AddLandRoute(string type, float width, float heightOffset, Material material, Color mapColor, float mapWidth)
        {
            try
            {
                var surface = new RouteSurface(roadsGeoJson, "route_type", type, width, 4f, heightOffset, treeBuffer: RoadsideTreeBuffer);
                if (!material)
                    Debug.LogWarning($"Assign a material for {type} surfaces.", this);
                _landRoutes.Add((surface, material, type, mapColor, mapWidth));
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load {type} features: {error.Message}", this);
            }
        }

        private void LoadWaterBodies(Shader shader)
        {
            if (!waterBodiesGeoJson) return;
            try
            {
                foreach (var body in WaterBody.Read(waterBodiesGeoJson, shader, point => SampleGround(point.x, point.y)))
                    _waterBodies.Add(body);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load water bodies: {error.Message}", this);
            }
        }

        private void AddWaterway(Shader shader, string type, float width, float depth, Color tint, float ripples, float speed, Color mapColor, float mapWidth)
        {
            try
            {
                var surface = new RouteSurface(waterwaysGeoJson, "waterway_type", type, width, 2f, .14f, depth);
                var material = new Material(shader) { name = type };
                material.SetColor("_WaterTint", tint);
                material.SetFloat("_RippleStrength", ripples);
                material.SetFloat("_RippleSpeed", speed);
                _waterways.Add((surface, material, type, mapColor, mapWidth));
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load {type} features: {error.Message}", this);
            }
        }

        private void AttachRoutes(Vector2Int key, Terrain terrain, float[,] carved = null, bool carveStartingTerrain = false)
        {
            using var sample = AttachRoutesMarker.Auto();
            foreach (var body in _waterBodies)
                AttachSurface(body.BuildTile(key, terrain.GetPosition().y), body.Material, body.Name, terrain);
            foreach (var water in _waterways)
                AttachSurface(water.Surface.BuildTile(key, terrain.terrainData), water.Material, water.Name, terrain);
            // Sample the water surface on the original ground, then lower the bed beneath it.
            var data = terrain.terrainData;
            if (carveStartingTerrain && HasWater(key))
            {
                int resolution = data.heightmapResolution;
                carved = data.GetHeights(0, 0, resolution, resolution);
                CarveWater(key, terrain.GetPosition().y, data.size.y, carved);
            }
            if (carved != null) data.SetHeights(0, 0, carved);
            if (terrain == _startingTerrain && terrain != _source && terrain.terrainData.treeInstanceCount > 0)
                terrain.terrainData.SetTreeInstances(terrain.terrainData.treeInstances, true);
            foreach (var route in _landRoutes)
                if (route.Material)
                    AttachSurface(route.Surface.BuildTile(key, terrain.terrainData, textured: true), route.Material, route.Name, terrain);
        }

        private void AttachSurface(Mesh mesh, Material material, string name, Terrain terrain)
        {
            if (!mesh) return;
            var surface = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            surface.transform.SetParent(terrain.transform, false);
            surface.layer = terrain.gameObject.layer;
            var filter = surface.GetComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = surface.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (!_routeMeshes.TryGetValue(terrain, out var routes))
                _routeMeshes.Add(terrain, routes = new List<MeshFilter>());
            routes.Add(filter);
        }

        private void RemoveRoutes(Terrain terrain)
        {
            if (!_routeMeshes.Remove(terrain, out var routes)) return;
            foreach (var route in routes)
            {
                if (!route) continue;
                Destroy(route.sharedMesh);
                Destroy(route.gameObject);
            }
        }

        private void DestroyTile(Terrain terrain)
        {
            if (!terrain) return;
            RemoveRoutes(terrain);
            terrain.gameObject.SetActive(false);
            Destroy(terrain.terrainData);
            Destroy(terrain.gameObject);
        }

        private void OnDestroy()
        {
            _shutdown.Cancel();
            _shutdown.Dispose();
            if (_startingTerrain) _startingTerrain.SetNeighbors(null, null, null, null);
            foreach (var terrain in _tiles.Values)
                if (terrain != _startingTerrain) DestroyTile(terrain);
            if (_startingTerrain && _startingTerrain != _source) DestroyTile(_startingTerrain);
            else if (_source) RemoveRoutes(_source);
            if (_source && _sourceCollider && gameObject.scene.isLoaded)
            {
                _source.enabled = true;
                _sourceCollider.enabled = true;
            }
            foreach (var water in _waterways) Destroy(water.Material);
            foreach (var body in _waterBodies) body.Dispose();
            if (_biomeLayers != null)
                foreach (var layer in _biomeLayers) Destroy(layer);
            if (_wetlandTint) Destroy(_wetlandTint);
            if (_sitesRoot) Destroy(_sitesRoot);
        }
    }
}
