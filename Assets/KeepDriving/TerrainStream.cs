using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KeepDriving
{
    /// <summary>
    /// Streams Yanorra terrain tiles around the player, starting from the authored spawn terrain.
    /// Uses map data to build terrain heights, roads, water, and biome textures, place sites,
    /// and manage vegetation and nearby tree colliders as tiles load and unload.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Terrain), typeof(TerrainCollider))]
    public sealed class TerrainStream : MonoBehaviour
    {
        [SerializeField] private TextAsset spawnGeoJson;
        [SerializeField] private TextAsset sitesGeoJson;
        [SerializeField] private TextAsset entitiesGeoJson;
        [SerializeField] private TextAsset siteClearingsGeoJson;
        private WoodlandBiomes _siteClearings;
        [SerializeField] private TextAsset elevation;
        [SerializeField] private TextAsset elevationControlPoints;
        [SerializeField] private TextAsset bakedElevationSurface;
        [SerializeField, Range(0f, 80f), Tooltip("Distance in meters used to round generated ridges.")]
        private float terrainSmoothingRadius = 35f;
        [SerializeField, Range(0f, 1f), Tooltip("Blend between raw and smoothed generated elevation.")]
        private float terrainSmoothingStrength = .75f;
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

        [SerializeField, Min(1f), Tooltip("Distance ahead of the player or truck to prepare tree collisions, in meters.")]
        private float treeColliderRadius = 80f;
        [SerializeField, Min(.1f), Tooltip("Main-thread time budget for activating tree colliders per frame, in milliseconds.")]
        private float treeColliderBudgetMs = 1.5f;

        [Header("Grassland")]
        [SerializeField, Tooltip("Optional grass mesh prefabs used as instanced terrain details.")]
        private GameObject[] grasslandGrassPrefabs = Array.Empty<GameObject>();
        [SerializeField, Tooltip("Grass clump textures used as terrain billboards.")]
        private Texture2D[] grasslandGrassTextures = Array.Empty<Texture2D>();

        [SerializeField, Min(1), Tooltip("Tiles per side, including the player's tile. Even values round up so the grid stays centered.")]
        private int streamingGridSize = 5;

        [Header("Biome Ground")]
        [SerializeField] private Texture2D grassAndWoodlandGround;
        [SerializeField] private Texture2D grasslandGround, grasslandGroundNormal, grasslandGroundMask;
        [SerializeField] private Texture2D scrubAndBarrenGround;

        private const int BiomePaintResolution = 128;
        private const byte GrasslandSurface = 4;
        private const float NewGrasslandGroundShare = .45f;
        private const byte WetlandMask = 8;
        private const float WetlandOpacity = .42f;
        private readonly List<(WoodlandBiomes Area, byte Surface)> _groundBiomes = new();
        private TerrainLayer[] _biomeLayers;
        private Texture2D _wetlandTint;

        private int WindowRadius => Mathf.Max(1, streamingGridSize) / 2;
        private const float OriginShiftDistance = 1600f;
        private const float RiverDepth = 10f, StreamDepth = 5f, SeasonalStreamDepth = 1f;
        private const float RoadsideTreeBuffer = .5f;
        private const int TileSize = YanorraMap.TileSize;

        private readonly Dictionary<Vector2Int, Terrain> _tiles = new();
        private readonly Dictionary<string, GameObject> _siteObjects = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Terrain, List<MeshFilter>> _routeMeshes = new();
        private readonly List<(RouteSurface Surface, Material Material, string Name, Color MapColor, float MapWidth)> _waterways = new();
        private readonly List<(RouteSurface Surface, Material Material, string Name, Color MapColor, float MapWidth, Vector2 MapPattern)> _landRoutes = new();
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
        private List<YanorraMap.Point> _batteryEntities;
        private float[,] _sourceHeights;
        private float _datumOffset, _baseY, _heightRange, _sourceHeightSize;
        private GameObject _sitesRoot;
        private const int ColliderBucketSize = 25;
        private const int ColliderBucketsPerTile = TileSize / ColliderBucketSize;
        private const float ColliderSearchStep = 8f;
        private const int MaxTreeCollidersPerFrame = 32;
        private readonly Dictionary<Terrain, (TreeInstance[] Trees, List<int>[] Buckets)> _woodlandColliderTiles = new();
        private readonly Dictionary<(Terrain Terrain, int Index), CapsuleCollider> _activeTreeColliders = new();
        private readonly Stack<CapsuleCollider> _treeColliderPool = new();
        private readonly List<((Terrain Terrain, int Index) Key, float DistanceSquared)> _nearbyTreeColliders = new();
        private readonly List<(Terrain Terrain, int Index)> _expiredTreeColliders = new();
        private GameObject _treeColliderRoot;
        private CapsuleCollider[] _woodlandTrunks;
        private Vector2 _lastColliderSearch;
        private int _nextTreeCollider;
        private bool _treeColliderSearchDirty = true;
        private static readonly ProfilerMarker UpdateTreeCollidersMarker = new("TerrainStream.UpdateTreeColliders");
        private static readonly ProfilerMarker PrepareTileMarker = new("TerrainStream.PrepareTile");
        private static readonly ProfilerMarker InstallTileMarker = new("TerrainStream.InstallTile");
        private static readonly ProfilerMarker UnloadTilesMarker = new("TerrainStream.UnloadTiles");
        private static readonly ProfilerMarker AttachRoutesMarker = new("TerrainStream.AttachRoutes");
        private static readonly ProfilerMarker CarveWaterMarker = new("TerrainStream.CarveWater");
        private static readonly ProfilerMarker InstallGrasslandMarker = new("TerrainStream.InstallGrassland");
        private const int GrassDetailResolution = 128;
        [SerializeField, Min(0f)] private float grasslandDrawDistance = 120f;
        private const int GrassPatchesPerAxis = 16;

        private sealed class GrassTile
        {
            public readonly int Resolution;
            public readonly int PatchSize;
            public readonly HashSet<Vector2Int> Completed = new();
            public int FirstGrassLayer = -1;
            public float GrassWindStrength;
            public float GrassWindSpeed;

            public GrassTile(int resolution)
            {
                Resolution = resolution;
                PatchSize = (resolution + GrassPatchesPerAxis - 1) / GrassPatchesPerAxis;
            }
        }

        private readonly Dictionary<Terrain, GrassTile> _grassTiles = new();
        private Task<List<int[,]>> _pendingGrass;
        private Vector2Int _pendingGrassKey;
        private Terrain _pendingGrassTerrain;
        private RectInt _pendingGrassPatch;
        private WoodlandBiomes _grassland;
        private DetailPrototype[] _grassPrototypes;
        private float[] _grassVariantWeights;
        private WoodlandBiomes _woodland;
        private TreePrototype[] _woodlandPrototypes;
        private Task<(float[,] Ground, float[,] Carved, TreeInstance[] Trees, byte[,] Paint)> _pendingHeights;
        private Vector2Int _pendingKey;
        private float _retryAfter;

        public bool HasSource => isActiveAndEnabled && _sourceData && _elevation != null;
        public bool InitialWindowReady { get; private set; }
        public int InitialTilesLoaded { get; private set; }
        public int InitialTilesRequired { get; private set; }
        public float SpawnHeading => _spawn.Heading;
        internal IReadOnlyList<YanorraMap.Point> WorkTruckSites => _workTruckSites;
        internal IReadOnlyList<YanorraMap.Point> BatteryEntities => _batteryEntities;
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
                var entities = YanorraMap.ReadEntities(entitiesGeoJson);
                _workTruckSites = entitiesGeoJson
                    ? entities.FindAll(point => point.EntityType == "WorkTruck1")
                    : YanorraMap.ReadWorkTruckSites(sitesGeoJson);
                _batteryEntities = entities.FindAll(point => point.EntityType == "Battery");
                foreach (var points in _sites.Values)
                foreach (var point in points)
                {
                    if (point.IsCabin ? !cabinPrefab : !satelliteDish)
                        throw new InvalidOperationException($"Assign a prefab for site {point.Name} ({point.Id}).");
                }
                _elevation = elevationControlPoints
                    ? new YanorraMap.Elevation(elevationControlPoints, elevation, bakedElevationSurface)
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
                AddLandRoute("dirt road", 5f, .15f, dirtRoadMaterial, new Color(.96f, .74f, .44f), 2.6f);
                AddLandRoute("service track", 3f, .10f, serviceTrackMaterial, new Color(.96f, .64f, .49f), 1.4f, new Vector2(6f, 4f));
                AddLandRoute("footpath", 1.2f, .05f, footpathMaterial, new Color(.84f, .88f, .79f), 1.8f, new Vector2(2f, 3f));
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
            RejectCabinsInWater();
            LoadSiteClearings();
            LoadWoodland();
            LoadGrassland();
            LoadBiomeGround();
            var startingTrees = PrepareWoodland(_spawn.Tile, CancellationToken.None);
            bool hasStartingGrass = _grassland?.OverlapsTile(_spawn.Tile) == true;
            var startingPaint = PrepareBiomePaint(_spawn.Tile, _sourceData.alphamapResolution);
            bool hasStartingClearings = _siteClearings != null && _siteClearings.OverlapsTile(_spawn.Tile);
            if (HasWater(_spawn.Tile) || startingTrees is { Length: > 0 } || hasStartingGrass || startingPaint != null || hasStartingClearings)
                CreateStartingTerrain();
            if (hasStartingClearings)
                ClearAuthoredVegetation(_startingTerrain.terrainData, _spawn.Tile);
            ApplyBiomePaint(_startingTerrain.terrainData, startingPaint);
            _tiles.Add(_spawn.Tile, _startingTerrain);
            AttachRoutes(_spawn.Tile, _startingTerrain, carveStartingTerrain: true);
            InstallWoodland(_startingTerrain, startingTrees);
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
            if (GetEntitySpawn(point, .75f, out position))
            {
                return true;
            }

            Vector2Int key = point.Tile;
            position = _origin + TileOffset(key - _originTile);
            position += new Vector3((float)(point.East - key.x * TileSize),
                SampleGround(point.East, point.North) - _origin.y + .75f,
                (float)(point.North - key.y * TileSize));
            return false;
        }

        internal bool GetEntitySpawn(YanorraMap.Point point, float heightOffset, out Vector3 position)
        {
            Vector2Int key = point.Tile;
            float x = (float)(point.East - key.x * TileSize);
            float z = (float)(point.North - key.y * TileSize);
            if (_tiles.TryGetValue(key, out var terrain))
            {
                float height = terrain.terrainData.GetInterpolatedHeight(x / TileSize, z / TileSize);
                position = terrain.GetPosition() + new Vector3(x, height + heightOffset, z);
                return true;
            }

            position = default;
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
                route.Surface.DrawMap(map, world, route.MapColor, route.MapWidth, route.MapPattern);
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

        internal bool TryGetMissionSite(string id, out Vector2 position)
        {
            if (_sites != null)
            {
                foreach (var points in _sites.Values)
                {
                    foreach (var point in points)
                    {
                        if (string.Equals(point.Id, id, StringComparison.OrdinalIgnoreCase))
                        {
                            position = new Vector2((float)point.East, (float)point.North);
                            return true;
                        }
                    }
                }
            }

            position = default;
            return false;
        }

        internal bool TryGetMissionGround(Vector2 mapPosition, out Vector3 position)
        {
            position = default;
            if (mapPosition.x < 0f || mapPosition.y < 0f ||
                mapPosition.x > YanorraMap.WorldSize || mapPosition.y > YanorraMap.WorldSize)
            {
                return false;
            }

            var key = new Vector2Int(YanorraMap.TileIndex(mapPosition.x), YanorraMap.TileIndex(mapPosition.y));
            if (!_tiles.TryGetValue(key, out var terrain))
            {
                return false;
            }

            float x = mapPosition.x - key.x * TileSize;
            float z = mapPosition.y - key.y * TileSize;
            float height = terrain.terrainData.GetInterpolatedHeight(x / TileSize, z / TileSize);
            position = terrain.GetPosition() + new Vector3(x, height, z);
            return true;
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
                    var (ground, carved, trees, paint) = completed.Result;
                    Terrain terrain = CreateTile(_pendingKey, ground, paint);
                    _tiles.Add(_pendingKey, terrain);

                    AttachRoutes(_pendingKey, terrain, carved);
                    InstallWoodland(terrain, trees);
                    InstallSites(_pendingKey, terrain);
                    RefreshNeighbors();
                }
            }

            UpdateTreeColliders(focus);

            if (!InitialWindowReady)
            {
                InitialTilesRequired = (max.x - min.x + 1) * (max.y - min.y + 1);
                InitialTilesLoaded = _tiles.Count;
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

            if (InitialWindowReady)
            {
                PumpGrassland(focus);
            }
            if (next == null)
            {
                if (!InitialWindowReady && _nextTreeCollider == _nearbyTreeColliders.Count)
                {
                    InitialWindowReady = true;
                }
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
            _treeColliderSearchDirty = true;
            RefreshNeighbors();
        }

        private static bool Contains(Vector2Int key, Vector2Int min, Vector2Int max) =>
            key.x >= min.x && key.x <= max.x && key.y >= min.y && key.y <= max.y;

        private void UnloadTile(Vector2Int key)
        {
            var terrain = _tiles[key];
            _tiles.Remove(key);
            _treeColliderSearchDirty = true;
            if (terrain == _startingTerrain)
            {
                _startingTerrain.SetNeighbors(null, null, null, null);
                SetSourceTileLoaded(false);
            }
            else
            {
                _woodlandColliderTiles.Remove(terrain);
                _grassTiles.Remove(terrain);
                DestroyTile(terrain);
            }
        }

        private void SetSourceTileLoaded(bool loaded)
        {
            // Keep the scene GameObject and any authored children alive.
            _startingTerrain.enabled = loaded;
            _startingCollider.enabled = loaded;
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

        private (float[,] Ground, float[,] Carved, TreeInstance[] Trees, byte[,] Paint) PrepareTile(Vector2Int key, CancellationToken token)
        {
            using var sample = PrepareTileMarker.Auto();
            var ground = SampleTile(key, token);
            token.ThrowIfCancellationRequested();
            var trees = PrepareWoodland(key, token);
            var paint = PrepareBiomePaint(key, BiomePaintResolution);
            if (!HasWater(key)) return (ground, null, trees, paint);

            foreach (var water in _waterways)
            {
                if (!water.Surface.HasChannel(key)) continue;
                var carved = (float[,])ground.Clone();
                CarveWater(key, _baseY, _heightRange, carved);
                return (ground, carved, trees, paint);
            }

            // Lake meshes have their own waterline and need no original terrain upload.
            CarveWater(key, _baseY, _heightRange, ground);
            return (ground, null, trees, paint);
        }

        private float[,] SampleTile(Vector2Int key, CancellationToken token)
        {
            int resolution = _sourceHeights.GetLength(0);
            var heights = new float[resolution, resolution];
            int cells = resolution - 1;
            double spacing = (double)TileSize / cells;
            int stride = SmoothingStride(spacing);
            int width = resolution + 2 * stride;
            var raw = new float[width, width];
            int startX = key.x * cells, startZ = key.y * cells;

            // Include samples beyond the tile edge so adjacent tiles use the same filter inputs.
            for (int z = 0; z < width; z++)
            {
                token.ThrowIfCancellationRequested();
                double north = (startZ + z - stride) * spacing;
                for (int x = 0; x < width; x++)
                    raw[z, x] = _elevation.Sample((startX + x - stride) * spacing, north);
            }

            for (int z = 0; z < resolution; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < resolution; x++)
                {
                    int row = z + stride, column = x + stride;
                    float center = raw[row, column];
                    float smoothed = stride == 0 ? center : BlendElevation(center,
                        raw[row, column - stride], raw[row, column + stride],
                        raw[row - stride, column], raw[row + stride, column]);
                    float height = BlendSourceEdge((startX + x) * spacing, (startZ + z) * spacing, smoothed);
                    heights[z, x] = Mathf.Clamp01((height - _baseY) / _heightRange);
                }
            }
            return heights;
        }

        private int SmoothingStride(double spacing) => terrainSmoothingStrength <= 0f
            ? 0 : (int)Math.Round(Math.Clamp(terrainSmoothingRadius, 0f, 80f) / spacing);

        private float BlendElevation(float center, float west, float east, float south, float north)
        {
            float average = (4f * center + west + east + south + north) * .125f;
            return Mathf.Lerp(center, average, terrainSmoothingStrength);
        }

        private float SampleGround(double east, double north)
        {
            double spacing = (double)TileSize / (_sourceHeights.GetLength(0) - 1);
            double radius = SmoothingStride(spacing) * spacing;
            float center = _elevation.Sample(east, north);
            float height = radius == 0d ? center : BlendElevation(center,
                _elevation.Sample(east - radius, north), _elevation.Sample(east + radius, north),
                _elevation.Sample(east, north - radius), _elevation.Sample(east, north + radius));
            return BlendSourceEdge(east, north, height);
        }

        private float BlendSourceEdge(double east, double north, float elevation)
        {
            float localX = (float)(east / TileSize - _spawn.Tile.x);
            float localZ = (float)(north / TileSize - _spawn.Tile.y);
            float edgeX = Mathf.Clamp01(localX), edgeZ = Mathf.Clamp01(localZ);
            float distance = Mathf.Max(Mathf.Abs(localX - edgeX), Mathf.Abs(localZ - edgeZ));
            if (distance == 0f) return SampleSourceEdge(edgeX, edgeZ);

            float height = elevation + _datumOffset;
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
                    if (point.Settings.TryGetValue("startingChargePercent", out var charge))
                    {
                        double? percent = charge.GetNumber();
                        if (percent is >= 0d and <= 100d)
                        {
                            dish.StartingChargePercent = percent;
                        }
                        else
                        {
                            Debug.LogWarning($"Invalid startingChargePercent for site '{point.Name}' ({point.Id}). Expected a number from 0 to 100. Using default starting charge.", this);
                        }
                    }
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
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "grassland"), GrasslandSurface));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "woodland"), 1));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "scrubland"), 2));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "barren ground"), 2));
                _groundBiomes.Add((new WoodlandBiomes(biomesGeoJson, 0, "wetland"), WetlandMask));
                _wetlandTint = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "Wetland blue tint" };
                _wetlandTint.SetPixel(0, 0, new Color(.18f, .48f, .61f));
                _wetlandTint.Apply(false, true);
                var meadow = CreateBiomeLayer("Grassland", grasslandGround ? grasslandGround : grassAndWoodlandGround);
                meadow.normalMapTexture = grasslandGroundNormal;
                meadow.maskMapTexture = grasslandGroundMask;
                meadow.normalScale = .75f;
                _biomeLayers = new[]
                {
                    CreateBiomeLayer("Woodland", grassAndWoodlandGround),
                    CreateBiomeLayer("Scrubland and Barren Ground", scrubAndBarrenGround),
                    CreateBiomeLayer("Wetland Tint", _wetlandTint),
                    meadow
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
                if (surface == GrasslandSurface)
                {
                    paint[z, x, baseCount] = dryWeight * (1f - NewGrasslandGroundShare);
                    paint[z, x, baseCount + GrasslandSurface - 1] = dryWeight * NewGrasslandGroundShare;
                }
                else if (surface > 0 || original == null)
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
                _woodlandTrunks = Array.ConvertAll(_woodlandPrototypes,
                    prototype => prototype.prefab.GetComponent<CapsuleCollider>());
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

        private void LoadSiteClearings()
        {
            if (!siteClearingsGeoJson) return;
            try
            {
                _siteClearings = WoodlandBiomes.ReadSiteClearings(siteClearingsGeoJson);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load site clearings: {error.Message}", this);
            }
        }

        private void ClearAuthoredVegetation(TerrainData data, Vector2Int key)
        {
            var origin = new Vector2(key.x * TileSize, key.y * TileSize);
            var trees = data.treeInstances;
            var retained = Array.FindAll(trees, tree =>
                !_siteClearings.Contains(origin + new Vector2(tree.position.x, tree.position.z) * TileSize));
            if (retained.Length != trees.Length)
                data.SetTreeInstances(retained, true);

            int width = data.detailWidth, height = data.detailHeight;
            if (width == 0 || height == 0) return;
            var clearedCells = new List<Vector2Int>();
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                Vector2 point = origin + new Vector2((x + .5f) / width, (z + .5f) / height) * TileSize;
                if (_siteClearings.IntersectsDetailCell(point, TileSize / (float)width, TileSize / (float)height))
                {
                    clearedCells.Add(new Vector2Int(x, z));
                }
            }

            if (clearedCells.Count == 0) return;
            for (int layer = 0; layer < data.detailPrototypes.Length; layer++)
            {
                var cells = data.GetDetailLayer(0, 0, width, height, layer);
                foreach (var cell in clearedCells)
                    cells[cell.y, cell.x] = 0;
                data.SetDetailLayer(0, 0, layer, cells);
            }
        }

        private bool ExcludeVegetation(Vector2Int key, Vector2 point, float detailCellSize = 0f)
        {
            if (_siteClearings != null && (detailCellSize > 0f
                ? _siteClearings.IntersectsDetailCell(point, detailCellSize, detailCellSize)
                : _siteClearings.Contains(point)))
            {
                return true;
            }
            var spawn = new Vector2((float)_spawn.East, (float)_spawn.North);
            if ((point - spawn).sqrMagnitude < 12f * 12f) return true;
            foreach (var route in _landRoutes)
                if (route.Surface.ContainsRoute(key, point, includeBuffer: true)) return true;
            foreach (var water in _waterways)
                if (water.Surface.ContainsChannel(key, point)) return true;
            foreach (var body in _waterBodies)
                if (body.ContainsPoint(point)) return true;
            return false;
        }

        private void RejectCabinsInWater()
        {
            foreach (var (key, points) in _sites)
            {
                points.RemoveAll(point =>
                {
                    if (!point.IsCabin) return false;
                    var position = new Vector2((float)point.East, (float)point.North);
                    if (!_waterBodies.Exists(body => body.ContainsPoint(position)) &&
                        !_waterways.Exists(water => water.Surface.ContainsChannel(key, position)))
                        return false;

                    Debug.LogError($"Cannot spawn cabin {point.Name} ({point.Id}) in water.", this);
                    return true;
                });
            }
        }

        private void LoadGrassland()
        {
            if (!biomesGeoJson) return;
            var prototypes = new List<DetailPrototype>();
            var weights = new List<float>();
            foreach (Texture2D texture in grasslandGrassTextures ?? Array.Empty<Texture2D>())
            {
                if (!texture) continue;
                bool primary = prototypes.Count == 0;
                weights.Add(primary ? .78f : .02f);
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
                    healthyColor = primary ? new Color(.30f, .36f, .17f) : new Color(.38f, .39f, .24f),
                    dryColor = primary ? new Color(.15f, .18f, .09f) : new Color(.23f, .21f, .12f),
                    noiseSeed = 17 + prototypes.Count
                });
            }
            bool firstMesh = true;
            foreach (GameObject prefab in grasslandGrassPrefabs ?? Array.Empty<GameObject>())
            {
                if (!prefab || prefab.scene.IsValid()) continue;
                weights.Add(firstMesh ? .17f : .03f);
                firstMesh = false;
                prototypes.Add(new DetailPrototype { prototype = prefab, usePrototypeMesh = true,
                    renderMode = DetailRenderMode.VertexLit, useInstancing = true,
                    minWidth = .85f, maxWidth = 1.25f, minHeight = .85f, maxHeight = 1.25f,
                    positionJitter = .33f, noiseSeed = 17 + prototypes.Count });
            }
            if (prototypes.Count == 0) return;
            try
            {
                _grassland = new WoodlandBiomes(biomesGeoJson, prototypes.Count, "grassland");
                _grassPrototypes = prototypes.ToArray();
                _grassVariantWeights = weights.ToArray();
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Could not load grassland biomes: {error.Message}", this);
            }
        }

        private void PumpGrassland(Vector3 focus)
        {
            if (_grassland == null)
            {
                return;
            }

            if (_pendingGrass != null)
            {
                if (!_pendingGrass.IsCompleted)
                {
                    return;
                }

                var finished = _pendingGrass;
                _pendingGrass = null;
                if (finished.IsFaulted)
                {
                    Debug.LogException(finished.Exception, this);
                }

                if (_tiles.TryGetValue(_pendingGrassKey, out var currentTerrain) && currentTerrain == _pendingGrassTerrain)
                {
                    var state = _grassTiles[currentTerrain];
                    state.Completed.Add(_pendingGrassPatch.position);
                    if (finished.Status == TaskStatus.RanToCompletion && finished.Result != null)
                    {
                        InstallGrassPatch(currentTerrain, state, _pendingGrassPatch, finished.Result);
                    }
                }

                _pendingGrassTerrain = null;
            }

            Vector2 mapFocus = ToMapPosition(focus);
            float nearestDistance = float.PositiveInfinity;
            Terrain nearestTerrain = null;
            GrassTile nearestState = null;
            Vector2Int nearestKey = default;
            RectInt nearestPatch = default;
            foreach (var (key, terrain) in _tiles)
            {
                if (!_grassTiles.TryGetValue(terrain, out var state))
                {
                    if (!_grassland.OverlapsTile(key))
                    {
                        continue;
                    }

                    var data = terrain.terrainData;
                    int resolution = data.detailResolution > 0 && data.detailPrototypes.Length > 0
                        ? data.detailResolution : GrassDetailResolution;
                    state = new GrassTile(resolution);
                    _grassTiles.Add(terrain, state);
                }

                float east = key.x * TileSize;
                float north = key.y * TileSize;
                float cellSize = TileSize / (float)state.Resolution;
                float reach = Mathf.Max(terrain.detailObjectDistance, grasslandDrawDistance);
                float reachSquared = reach * reach;
                for (int z = 0; z < state.Resolution; z += state.PatchSize)
                {
                    for (int x = 0; x < state.Resolution; x += state.PatchSize)
                    {
                        int width = Mathf.Min(state.PatchSize, state.Resolution - x);
                        int height = Mathf.Min(state.PatchSize, state.Resolution - z);
                        var closest = new Vector2(
                            Mathf.Clamp(mapFocus.x, east + x * cellSize, east + (x + width) * cellSize),
                            Mathf.Clamp(mapFocus.y, north + z * cellSize, north + (z + height) * cellSize));
                        float distance = (closest - mapFocus).sqrMagnitude;
                        if (distance > reachSquared || distance >= nearestDistance
                            || state.Completed.Contains(new Vector2Int(x, z)))
                        {
                            continue;
                        }

                        nearestDistance = distance;
                        nearestTerrain = terrain;
                        nearestState = state;
                        nearestKey = key;
                        nearestPatch = new RectInt(x, z, width, height);
                    }
                }
            }

            if (!nearestTerrain)
            {
                return;
            }

            _pendingGrassKey = nearestKey;
            _pendingGrassTerrain = nearestTerrain;
            _pendingGrassPatch = nearestPatch;
            int nearestResolution = nearestState.Resolution;
            CancellationToken token = _shutdown.Token;
            float detailCellSize = TileSize / (float)nearestResolution;
            _pendingGrass = Task.Run(() => _grassland.GenerateGrass(nearestKey, nearestResolution, nearestPatch,
                _grassVariantWeights, point => ExcludeVegetation(nearestKey, point, detailCellSize), token), token);
        }

        internal void ApplyGrassWind(float wind)
        {
            foreach (var (terrain, state) in _grassTiles)
            {
                if (terrain && terrain != _source && state.FirstGrassLayer >= 0)
                {
                    SetGrassWind(terrain.terrainData, state, wind);
                }
            }
        }

        private static void SetGrassWind(TerrainData data, GrassTile state, float wind)
        {
            data.wavingGrassStrength = Mathf.Lerp(state.GrassWindStrength, 1f, wind);
            data.wavingGrassSpeed = Mathf.Lerp(state.GrassWindSpeed, 1f, wind);
        }

        private void InstallGrassPatch(Terrain terrain, GrassTile state, RectInt patch, List<int[,]> layers)
        {
            using var sample = InstallGrasslandMarker.Auto();
            TerrainData data = terrain.terrainData;
            if (state.FirstGrassLayer < 0)
            {
                terrain.detailObjectDistance = Mathf.Max(terrain.detailObjectDistance, grasslandDrawDistance);
                state.FirstGrassLayer = InitializeGrassLayers(data, state.Resolution);
                state.GrassWindStrength = data.wavingGrassStrength;
                state.GrassWindSpeed = data.wavingGrassSpeed;
                if (terrain != _source && WeatherController.Instance)
                {
                    SetGrassWind(data, state, WeatherController.Instance.FoliageWind);
                }
            }

            for (int i = 0; i < layers.Count; i++)
            {
                data.SetDetailLayer(patch.x, patch.y, state.FirstGrassLayer + i, layers[i]);
            }
        }

        private int InitializeGrassLayers(TerrainData data, int resolution)
        {
            var existing = data.detailPrototypes;
            var previousLayers = new List<int[,]>(existing.Length);
            if (data.detailResolution > 0)
                for (int i = 0; i < existing.Length; i++)
                    previousLayers.Add(data.GetDetailLayer(0, 0, resolution, resolution, i));

            if (data.detailResolution != resolution)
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
            return existing.Length;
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
            RememberTreeColliders(terrain, trees);
        }

        private void RememberTreeColliders(Terrain terrain, TreeInstance[] trees)
        {
            var buckets = new List<int>[ColliderBucketsPerTile * ColliderBucketsPerTile];
            for (int index = 0; index < trees.Length; index++)
            {
                Vector3 point = trees[index].position * TileSize;
                int bucket = ColliderBucket(point.z) * ColliderBucketsPerTile + ColliderBucket(point.x);
                (buckets[bucket] ??= new List<int>()).Add(index);
            }
            _woodlandColliderTiles.Add(terrain, (trees, buckets));
            _treeColliderSearchDirty = true;
        }

        private static int ColliderBucket(float meters) =>
            Mathf.Clamp((int)(meters / ColliderBucketSize), 0, ColliderBucketsPerTile - 1);

        private void UpdateTreeColliders(Vector3 focus)
        {
            using var sample = UpdateTreeCollidersMarker.Auto();
            Vector2 mapFocus = ToMapPosition(focus);
            bool changed = false;
            if (_treeColliderSearchDirty || (mapFocus - _lastColliderSearch).sqrMagnitude >= ColliderSearchStep * ColliderSearchStep)
                changed = FindNearbyTreeColliders(focus, mapFocus);

            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int count = 0;
            while (_nextTreeCollider < _nearbyTreeColliders.Count && count < MaxTreeCollidersPerFrame)
            {
                var candidate = _nearbyTreeColliders[_nextTreeCollider++];
                ActivateTreeCollider(candidate.Key);
                changed = true;
                count++;
                double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                    System.Diagnostics.Stopwatch.Frequency;
                if (elapsedMs >= treeColliderBudgetMs) break;
            }

            if (changed) Physics.SyncTransforms();
        }

        private bool FindNearbyTreeColliders(Vector3 focus, Vector2 mapFocus)
        {
            _treeColliderSearchDirty = false;
            _lastColliderSearch = mapFocus;
            _nearbyTreeColliders.Clear();
            _expiredTreeColliders.Clear();
            _nextTreeCollider = 0;

            float radius = treeColliderRadius;
            float keepRadius = radius + ColliderSearchStep * 2;
            foreach (var entry in _activeTreeColliders)
            {
                var key = entry.Key;
                Vector3 delta = entry.Value.transform.position - focus;
                if (!key.Terrain || !key.Terrain.enabled ||
                    !_woodlandColliderTiles.ContainsKey(key.Terrain) ||
                    delta.x * delta.x + delta.z * delta.z > keepRadius * keepRadius)
                    _expiredTreeColliders.Add(key);
            }
            foreach (var key in _expiredTreeColliders)
            {
                CapsuleCollider collider = _activeTreeColliders[key];
                _activeTreeColliders.Remove(key);
                collider.gameObject.SetActive(false);
                _treeColliderPool.Push(collider);
            }

            foreach (Terrain terrain in _tiles.Values)
            {
                if (!_woodlandColliderTiles.TryGetValue(terrain, out var woodland)) continue;
                Vector3 local = focus - terrain.GetPosition();
                if (local.x < -radius || local.x > TileSize + radius ||
                    local.z < -radius || local.z > TileSize + radius) continue;

                int minX = ColliderBucket(local.x - radius), maxX = ColliderBucket(local.x + radius);
                int minZ = ColliderBucket(local.z - radius), maxZ = ColliderBucket(local.z + radius);
                for (int z = minZ; z <= maxZ; z++)
                for (int x = minX; x <= maxX; x++)
                {
                    var bucket = woodland.Buckets[z * ColliderBucketsPerTile + x];
                    if (bucket == null) continue;
                    foreach (int index in bucket)
                    {
                        Vector3 point = woodland.Trees[index].position * TileSize;
                        float dx = point.x - local.x, dz = point.z - local.z;
                        float distanceSquared = dx * dx + dz * dz;
                        var key = (terrain, index);
                        if (distanceSquared <= radius * radius && !_activeTreeColliders.ContainsKey(key))
                            _nearbyTreeColliders.Add((key, distanceSquared));
                    }
                }
            }
            _nearbyTreeColliders.Sort((a, b) => a.DistanceSquared.CompareTo(b.DistanceSquared));
            return _expiredTreeColliders.Count > 0;
        }

        private void ActivateTreeCollider((Terrain Terrain, int Index) key)
        {
            Terrain terrain = key.Terrain;
            TreeInstance tree = _woodlandColliderTiles[terrain].Trees[key.Index];
            var trunk = _woodlandTrunks[tree.prototypeIndex];
            float radius = (trunk ? trunk.radius : .2f) * tree.widthScale;
            float height = (trunk ? trunk.height : 2.5f) * tree.heightScale;
            float centerY = (trunk ? trunk.center.y : 1.15f) * tree.heightScale;
            Vector3 point = tree.position;
            TerrainData data = terrain.terrainData;
            Vector3 position = terrain.GetPosition() + new Vector3(point.x * data.size.x,
                data.GetInterpolatedHeight(point.x, point.z), point.z * data.size.z);

            if (!_treeColliderPool.TryPop(out CapsuleCollider collider))
            {
                if (!_treeColliderRoot)
                {
                    _treeColliderRoot = new GameObject("Woodland trunk collider pool");
                    _treeColliderRoot.transform.SetParent(transform, true);
                }
                var trunkObject = new GameObject("Tree trunk");
                trunkObject.SetActive(false);
                trunkObject.layer = LayerMask.NameToLayer("Tree Trunks");
                trunkObject.transform.SetParent(_treeColliderRoot.transform, false);
                collider = trunkObject.AddComponent<CapsuleCollider>();
            }
            collider.transform.position = position;
            collider.center = new Vector3(0f, centerY, 0f);
            collider.radius = radius;
            collider.height = Mathf.Max(height, radius * 2f);
            collider.gameObject.SetActive(true);
            _activeTreeColliders.Add(key, collider);
        }

        private void AddLandRoute(string type, float width, float heightOffset, Material material, Color mapColor, float mapWidth, Vector2 mapPattern = default)
        {
            try
            {
                var surface = new RouteSurface(roadsGeoJson, "route_type", type, width, 4f, heightOffset, treeBuffer: RoadsideTreeBuffer);
                if (!material)
                    Debug.LogWarning($"Assign a material for {type} surfaces.", this);
                _landRoutes.Add((surface, material, type, mapColor, mapWidth, mapPattern));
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
            if (_treeColliderRoot)
            {
                _treeColliderRoot.SetActive(false);
                Destroy(_treeColliderRoot);
            }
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
