using System.Collections.Generic;
using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    public sealed class Minimap : MonoBehaviour
    {
        [SerializeField] private TerrainStream terrainStream;

        [Header("Screen Width")]
        [SerializeField, Range(.05f, 1f)] private float widthFractionOfScreenHeight = .29f;
        [SerializeField, Min(1f)] private float minimumScreenWidth = 120f;
        [SerializeField, Min(1f)] private float maximumScreenWidth = 220f;

        [Header("Screen Height")]
        [SerializeField, Range(.05f, 1f)] private float heightFractionOfScreenHeight = .29f;
        [SerializeField, Min(1f)] private float minimumScreenHeight = 120f;
        [SerializeField, Min(1f)] private float maximumScreenHeight = 220f;

        [Header("Screen Position")]
        [SerializeField, Min(0f)] private float rightInset = 24f;
        [SerializeField, Min(0f)] private float bottomInset = 42f;

        [Header("World Coverage")]
        [SerializeField, Min(1f), Tooltip("Initial minimap width in meters.")]
        private float startingWidth = 300f;
        [SerializeField, Min(1f), Tooltip("Minimum minimap width in meters.")]
        private float minimumWidth = 10f;
        [SerializeField, Min(1f), Tooltip("Maximum minimap width in meters.")]
        private float maximumWidth = 50000f;

        [SerializeField] private List<MapMarker> trackedMarkers = new();

        internal void TrackMarker(MapMarker marker) => trackedMarkers.Add(marker);

        private const float PanStep = 16f;

        static readonly Color Frame = new(.05f, .09f, .085f, .96f);
        static readonly Color Rule = new(.32f, .43f, .38f);
        static readonly Color Text = new(.75f, .83f, .79f);
        static readonly Color Amber = new(1f, .71f, .31f);
        internal static readonly Color CabinColor = new(.64f, .83f, 1f);
        static readonly Color Mint = new(.64f, 1f, .8f);
        static readonly Color Unmapped = new(.08f, .13f, .12f);

        Texture2D arrow, diamond, house;
        BakedMinimap relief;
        bool spawnPrefetched;
        GUIStyle left, right;
        readonly List<(Vector3 Position, bool IsCabin)> mapSites = new();
        Node[] nodes = System.Array.Empty<Node>();
        Vector2 center;
        float range;
        float nextNodeScan;

        private void Awake()
        {
            if (!terrainStream) terrainStream = GetComponent<TerrainStream>();
            range = ClampWidth(startingWidth);
            relief = new BakedMinimap();
        }

        private void Update()
        {
            relief.Pump();
            if (!spawnPrefetched && terrainStream && terrainStream.HasSource)
            {
                Rect map = MapRect(new Rect(0, 0, Screen.width, Screen.height));
                float extent = range * Mathf.Max(1f, map.height / map.width);
                spawnPrefetched = relief.Prefetch(terrainStream.ToMapPosition(terrainStream.SpawnPosition), extent);
            }
        }

        private float ClampWidth(float width)
        {
            float min = Mathf.Max(1f, minimumWidth);
            return Mathf.Clamp(width, min, Mathf.Max(min, maximumWidth));
        }

        public void Zoom(int direction)
        {
            if (!isActiveAndEnabled || direction == 0) return;
            float nextRange = ClampWidth(direction > 0 ? range * .5f : range * 2f);
            if (nextRange == range) return;
            range = nextRange;
        }

        public void Draw(Vector3 position, float heading, MissionManager missions = null)
        {
            if (!isActiveAndEnabled || Event.current.type != EventType.Repaint) return;
            if (!arrow) Initialize();
            if (Time.unscaledTime >= nextNodeScan)
            {
                nodes = Object.FindObjectsByType<Node>(FindObjectsSortMode.None);
                nextNodeScan = Time.unscaledTime + 1f;
            }

            Rect map = MapRect(new Rect(0, 0, Screen.width, Screen.height));
            float worldHeight = range * map.height / map.width;
            float panStep = Mathf.Min(PanStep, Mathf.Min(range, worldHeight) / 20f);
            center = new Vector2(Mathf.Round(position.x / panStep), Mathf.Round(position.z / panStep)) * panStep;
            bool hasMap = terrainStream && terrainStream.HasSource;
            Rect world = default;
            if (hasMap)
            {
                Vector2 mapCenter = terrainStream.ToMapPosition(new Vector3(center.x, 0, center.y));
                world = new Rect(mapCenter.x - range * .5f, mapCenter.y - worldHeight * .5f, range, worldHeight);
            }

            DrawFrame(map);
            if (hasMap) relief.Draw(map, world);

            DrawGrid(map);
            if (hasMap)
            {
                terrainStream.DrawMapWaterBodies(map, world);
                terrainStream.DrawMapRoutes(map, world);
            }
            DrawNodes(map);
            foreach (var marker in trackedMarkers)
            {
                if (!marker || !marker.CanDraw) continue;
                Vector2 delta = Project(marker.Position, map) - map.center;
                delta /= Mathf.Max(1f, EdgeRatio(delta, map, marker.Size * .5f + 2f));
                marker.Draw(map.center + delta);
            }
            if (hasMap)
            {
                missions?.DrawMapObjectives(map, world, true);
            }
            DrawIcon(arrow, Project(position, map), 18, heading, Mint);

            DrawIcon(diamond, new Vector2(map.x + 5, map.yMax + 13), 9, 0, Amber);
            DrawLegend(map, range);
            FieldPagerManager.Instance?.UI.DrawUnread(map);
        }

        Rect MapRect(Rect viewport)
        {
            float width = Mathf.Clamp(viewport.height * widthFractionOfScreenHeight, minimumScreenWidth,
                Mathf.Max(minimumScreenWidth, maximumScreenWidth));
            float height = Mathf.Clamp(viewport.height * heightFractionOfScreenHeight, minimumScreenHeight,
                Mathf.Max(minimumScreenHeight, maximumScreenHeight));
            return new Rect(viewport.xMax - width - rightInset, viewport.yMax - height - bottomInset, width, height);
        }

        void DrawFrame(Rect map)
        {
            var frame = Rect.MinMaxRect(map.xMin - 8, map.yMin - 26, map.xMax + 8, map.yMax + 28);
            Fill(frame, Rule);
            Fill(new Rect(frame.x + 1, frame.y + 1, frame.width - 2, frame.height - 2), Frame);
            GUI.Label(new Rect(map.x, map.y - 23, map.width, 19), "LOCAL TERRAIN", left);
            GUI.Label(new Rect(map.x, map.y - 23, map.width, 19), "N ↑", right);
            Fill(map, Unmapped);
        }

        void DrawLegend(Rect map, float width)
        {
            GUI.Label(new Rect(map.x + 14, map.yMax + 4, map.width - 14, 18), "SATELLITE NODE", left);
            GUI.Label(new Rect(map.x, map.yMax + 4, map.width, 18),
                width >= 1000f ? $"{width / 1000f:0.#} km" : $"{width:0.#} m", right);
        }

#if UNITY_EDITOR
        public void DrawScenePreview(Rect viewport)
        {
            if (!isActiveAndEnabled || Event.current.type != EventType.Repaint) return;
            if (left == null) InitializeLabels();
            Rect map = MapRect(viewport);
            DrawFrame(map);
            DrawGrid(map);
            GUI.Label(new Rect(map.center.x - 6, map.center.y - 9, 16, 18), "▲", left);
            GUI.Label(new Rect(map.x, map.yMax + 4, 14, 18), "◆", left);
            DrawLegend(map, ClampWidth(startingWidth));
        }
#endif

        void DrawGrid(Rect map)
        {
            var grid = new Color(.66f, .8f, .72f, .17f);
            for (int i = 1; i < 4; i++)
            {
                Fill(new Rect(map.x + i * map.width / 4, map.y, 1, map.height), grid);
                Fill(new Rect(map.x, map.y + i * map.height / 4, map.width, 1), grid);
            }
        }

        void DrawNodes(Rect map)
        {
            if (terrainStream)
            {
                terrainStream.CollectMapSitePositions(mapSites);
                foreach (var (position, isCabin) in mapSites)
                {
                    if (isCabin)
                    {
                        Vector2 point = Project(position, map);
                        if (EdgeRatio(point - map.center, map, 8f) <= 1f)
                            DrawIcon(house, point, 16, 0, CabinColor);
                    }
                    else
                        DrawNode(position, map);
                }
            }

            foreach (Node node in nodes)
            {
                if (!node || !node.gameObject.activeInHierarchy || node.gameObject.scene != gameObject.scene) continue;
                if (terrainStream && terrainStream.IsSpawnedMapSite(node)) continue;
                DrawNode(node.transform.position, map);
            }
        }

        void DrawNode(Vector3 position, Rect map)
        {
            Vector2 delta = Project(position, map) - map.center;
            float edge = EdgeRatio(delta, map, 8f);
            if (edge > 1f)
            {
                float angle = Mathf.Atan2(delta.x, -delta.y) * Mathf.Rad2Deg;
                DrawIcon(arrow, map.center + delta / edge, 12, angle, Amber);
            }
            else
            {
                DrawIcon(diamond, map.center + delta, 14, 0, Amber);
            }
        }

        static float EdgeRatio(Vector2 delta, Rect map, float padding) =>
            Mathf.Max(Mathf.Abs(delta.x) / Mathf.Max(.001f, map.width * .5f - padding),
                Mathf.Abs(delta.y) / Mathf.Max(.001f, map.height * .5f - padding));

        Vector2 Project(Vector3 point, Rect map)
        {
            float scale = map.width / range;
            return map.center + new Vector2(point.x - center.x, center.y - point.z) * scale;
        }

        void Initialize()
        {
            arrow = CreateIcon("Minimap arrow", true);
            diamond = CreateIcon("Minimap node", false);
            house = CreateHouseIcon();
            if (left == null) InitializeLabels();
        }

        void InitializeLabels()
        {
            left = new GUIStyle(GUI.skin.label) { fontSize = 10, fontStyle = FontStyle.Bold };
            left.normal.textColor = Text;
            right = new GUIStyle(left) { alignment = TextAnchor.MiddleRight };
        }

        internal static Texture2D CreateIcon(string name, bool isArrow) =>
            CreateIcon(name, (x, y) =>
            {
                float horizontal = Mathf.Abs(x - 15.5f);
                return isArrow
                    ? Mathf.Max(horizontal - (29 - y) * .53f, 5 + (12 - horizontal) * .54f - y)
                    : horizontal + Mathf.Abs(y - 15.5f) - 13;
            });

        internal static Texture2D CreateHouseIcon() =>
            CreateIcon("Cabin map icon", (x, y) =>
            {
                float horizontal = Mathf.Abs(x - 15.5f);
                float roof = Mathf.Max(15 - y, horizontal + y - 29);
                float walls = Mathf.Max(horizontal - 10, Mathf.Max(4 - y, y - 17));
                return Mathf.Min(roof, walls);
            });

        private static Texture2D CreateIcon(string name, System.Func<int, int, float> distanceAt)
        {
            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float distance = distanceAt(x, y);
                texture.SetPixel(x, y, distance <= -3 ? Color.white
                    : distance <= 0 ? Color.black : Color.clear);
            }
            texture.Apply(false, true);
            return texture;
        }

        internal static void DrawIcon(Texture2D texture, Vector2 point, float size, float angle, Color tint)
        {
            var matrix = GUI.matrix;
            var color = GUI.color;
            GUIUtility.RotateAroundPivot(angle, point);
            GUI.color = tint;
            GUI.DrawTexture(new Rect(point.x - size / 2, point.y - size / 2, size, size), texture);
            GUI.matrix = matrix;
            GUI.color = color;
        }

        static void Fill(Rect rect, Color tint)
        {
            var previous = GUI.color;
            GUI.color = tint;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private void OnDestroy()
        {
            relief?.Dispose();
            if (arrow) Object.Destroy(arrow);
            if (diamond) Object.Destroy(diamond);
            if (house) Object.Destroy(house);
        }
    }
}
