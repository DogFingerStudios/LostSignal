using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;

namespace KeepDriving
{
    /// <summary>
    /// Reads biome and site-clearing polygons from GeoJSON and checks where they overlap terrain.
    /// Uses biome density to generate repeatable tree placements and grass patches,
    /// and rasterizes the polygons for terrain painting and map shading.
    /// </summary>
    internal sealed class WoodlandBiomes
    {
        private const int CellsPerTile = 110;
        private readonly List<Woodland> _areas = new();
        private readonly int _prefabCount;

        private sealed class Woodland
        {
            public readonly List<Vector2[]> Rings = new();
            public Rect Bounds;
            public float Chance;

            public bool Contains(Vector2 point)
            {
                if (!Bounds.Contains(point)) return false;
                bool inside = false;
                foreach (var ring in Rings)
                for (int i = 0, previous = ring.Length - 1; i < ring.Length; previous = i++)
                {
                    Vector2 a = ring[previous], b = ring[i];
                    if ((a.y > point.y) != (b.y > point.y) &&
                        point.x < a.x + (b.x - a.x) * ((point.y - a.y) / (b.y - a.y)))
                        inside = !inside;
                }
                return inside;
            }
        }

        private WoodlandBiomes(int prefabCount) => _prefabCount = prefabCount;

        public WoodlandBiomes(TextAsset asset, int prefabCount, string biomeType = "woodland")
            : this(prefabCount)
        {
            ReadPolygons(asset, properties =>
            {
                if (!string.Equals((string)properties?.Element("biome_type"), biomeType, StringComparison.OrdinalIgnoreCase))
                    return null;

                string raw = (string)properties.Element("vegetation_density");
                return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                    && float.IsFinite(value) ? Mathf.Clamp01(value) : 1f;
            });
        }

        public static WoodlandBiomes ReadSiteClearings(TextAsset asset)
        {
            var clearings = new WoodlandBiomes(0);
            clearings.ReadPolygons(asset, properties =>
                string.IsNullOrWhiteSpace((string)properties?.Element("site_id")) ? null : 1f);
            return clearings;
        }

        public bool Contains(Vector2 point) => _areas.Exists(area => area.Contains(point));

        // Detail instances can scatter anywhere within a cell. Clear the whole cell
        // when its enclosing circle reaches a clearing, including narrow polygons.
        public bool IntersectsDetailCell(Vector2 center, float cellWidth, float cellHeight)
        {
            float radiusSquared = (cellWidth * cellWidth + cellHeight * cellHeight) * .25f;
            float radius = Mathf.Sqrt(radiusSquared);
            foreach (var area in _areas)
            {
                if (center.x < area.Bounds.xMin - radius || center.x > area.Bounds.xMax + radius ||
                    center.y < area.Bounds.yMin - radius || center.y > area.Bounds.yMax + radius)
                {
                    continue;
                }

                if (area.Contains(center))
                {
                    return true;
                }

                foreach (var ring in area.Rings)
                {
                    for (int i = 1; i < ring.Length; i++)
                    {
                        Vector2 edge = ring[i] - ring[i - 1];
                        float lengthSquared = edge.sqrMagnitude;
                        Vector2 offset = center - ring[i - 1];
                        float along = lengthSquared > 0f ? Mathf.Clamp01(Vector2.Dot(offset, edge) / lengthSquared) : 0f;
                        if ((offset - edge * along).sqrMagnitude <= radiusSquared)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private void ReadPolygons(TextAsset asset, Func<XElement, float?> getChance)
        {
            using var reader = JsonReaderWriterFactory.CreateJsonReader(asset.bytes, XmlDictionaryReaderQuotas.Max);
            var collection = XElement.Load(reader);
            if ((string)collection.Element("type") != "FeatureCollection" || collection.Element("features") == null)
                throw new FormatException("Expected a GeoJSON FeatureCollection for vegetation polygons.");

            foreach (var feature in collection.Element("features").Elements("item"))
            {
                if (getChance(feature.Element("properties")) is not float chance) continue;
                var geometry = feature.Element("geometry");
                var coordinates = geometry?.Element("coordinates");
                if (coordinates == null) continue;
                if ((string)geometry.Element("type") == "Polygon") AddPolygon(coordinates, chance);
                else if ((string)geometry.Element("type") == "MultiPolygon")
                    foreach (var polygon in coordinates.Elements("item")) AddPolygon(polygon, chance);
            }
        }

        private void AddPolygon(XElement polygon, float chance)
        {
            var area = new Woodland { Chance = chance };
            foreach (var ring in polygon.Elements("item"))
            {
                var points = new List<Vector2>();
                foreach (var coordinate in ring.Elements("item"))
                {
                    using var values = coordinate.Elements("item").GetEnumerator();
                    if (!values.MoveNext()) return;
                    float x = (float)values.Current;
                    if (!values.MoveNext()) return;
                    float z = (float)values.Current;
                    if (!float.IsFinite(x) || !float.IsFinite(z)) return;
                    points.Add(new Vector2(x, z));
                }
                if (points.Count < 4 || !points[0].Equals(points[points.Count - 1])) return;
                area.Rings.Add(points.ToArray());
            }
            if (area.Rings.Count == 0) return;

            Vector2 min = area.Rings[0][0], max = min;
            foreach (var point in area.Rings[0])
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            area.Bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            _areas.Add(area);
        }

        private static Rect TileBounds(Vector2Int tile) => new(
            tile.x * YanorraMap.TileSize, tile.y * YanorraMap.TileSize, YanorraMap.TileSize, YanorraMap.TileSize);

        public bool OverlapsTile(Vector2Int tile)
        {
            Rect bounds = TileBounds(tile);
            foreach (var area in _areas)
                if (area.Chance > 0f && area.Bounds.Overlaps(bounds)) return true;
            return false;
        }

        public TreeInstance[] GenerateTile(Vector2Int tile, Func<Vector2, bool> excluded, CancellationToken token)
        {
            Rect bounds = TileBounds(tile);
            var candidates = new List<Woodland>();
            foreach (var area in _areas)
                if (area.Chance > 0f && area.Bounds.Overlaps(bounds)) candidates.Add(area);
            if (candidates.Count == 0) return Array.Empty<TreeInstance>();

            var trees = new List<TreeInstance>();
            for (int z = 0; z < CellsPerTile; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < CellsPerTile; x++)
                {
                    int east = tile.x * CellsPerTile + x, north = tile.y * CellsPerTile + z;
                    float u = (x + Mathf.Lerp(.15f, .85f, Random01(east, north, 1))) / CellsPerTile;
                    float v = (z + Mathf.Lerp(.15f, .85f, Random01(east, north, 2))) / CellsPerTile;
                    Vector2 point = bounds.min + new Vector2(u * bounds.width, v * bounds.height);
                    float roll = Random01(east, north, 3);
                    bool plant = false;
                    foreach (var area in candidates)
                    {
                        if (roll >= area.Chance || !area.Contains(point)) continue;
                        plant = true;
                        break;
                    }
                    if (!plant || excluded(point)) continue;

                    float scale = Mathf.Lerp(.8f, 1.25f, Random01(east, north, 4));
                    trees.Add(new TreeInstance
                    {
                        position = new Vector3(u, 0f, v),
                        prototypeIndex = (int)(Random01(east, north, 5) * _prefabCount),
                        widthScale = scale,
                        heightScale = scale,
                        rotation = Random01(east, north, 6) * 2f * Mathf.PI,
                        color = Color.white,
                        lightmapColor = Color.white
                    });
                }
            }
            return trees.ToArray();
        }

        public List<int[,]> GenerateGrass(Vector2Int tile, int resolution, RectInt patch, float[] variantWeights,
            Func<Vector2, bool> excluded, CancellationToken token)
        {
            Rect bounds = TileBounds(tile);
            float cellSize = YanorraMap.TileSize / (float)resolution;
            var patchBounds = new Rect(bounds.xMin + patch.x * cellSize, bounds.yMin + patch.y * cellSize,
                patch.width * cellSize, patch.height * cellSize);
            var candidates = new List<Woodland>();
            foreach (var area in _areas)
                if (area.Chance > 0f && area.Bounds.Overlaps(patchBounds)) candidates.Add(area);
            if (candidates.Count == 0 || _prefabCount == 0) return null;

            float totalWeight = 0f;
            foreach (float weight in variantWeights)
                totalWeight += weight;

            const float ClumpsPerSquareMeter = 10.0f;
            float clumpsPerCell = ClumpsPerSquareMeter * cellSize * cellSize;
            List<int[,]> layers = null;
            for (int z = patch.yMin; z < patch.yMax; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = patch.xMin; x < patch.xMax; x++)
                {
                    float east = bounds.xMin + (x + .5f) * bounds.width / resolution;
                    float north = bounds.yMin + (z + .5f) * bounds.height / resolution;
                    var point = new Vector2(east, north);
                    float coverage = 0;
                    foreach (var area in candidates)
                        if (area.Chance > coverage && area.Contains(point)) coverage = area.Chance;
                    if (coverage == 0) continue;

                    int cellX = tile.x * resolution + x, cellZ = tile.y * resolution + z;
                    float variation = Mathf.Lerp(.65f, 1.35f, Random01(cellX, cellZ, 11));
                    int count = Mathf.Min(16, Mathf.FloorToInt(
                        coverage * clumpsPerCell * variation + Random01(cellX, cellZ, 13)));
                    if (count == 0 || excluded(point)) continue;
                    if (layers == null)
                    {
                        layers = new List<int[,]>(_prefabCount);
                        for (int i = 0; i < _prefabCount; i++) layers.Add(new int[patch.height, patch.width]);
                    }
                    for (int clump = 0; clump < count; clump++)
                    {
                        float roll = Random01(cellX, cellZ, 12u + (uint)clump * 3u) * totalWeight;
                        int variant = 0;
                        while (variant < variantWeights.Length - 1 && roll >= variantWeights[variant])
                            roll -= variantWeights[variant++];
                        layers[variant][z - patch.y, x - patch.x]++;
                    }
                }
            }
            return layers;
        }

        public void ShadeMap(Color32[] pixels, int resolution, Rect view)
        {
            bool[] shaded = null;
            var tint = new Color(.07f, .29f, .14f);
            Rasterize(resolution, view, (row, column) =>
            {
                shaded ??= new bool[pixels.Length];
                int index = row * resolution + column;
                if (shaded[index]) return;
                shaded[index] = true;
                pixels[index] = Color.Lerp(pixels[index], tint, .56f);
            });
        }

        public void Rasterize(int resolution, Rect view, Action<int, int> visit)
        {
            var crossings = new List<float>();
            float step = view.width / resolution;
            foreach (var area in _areas)
            {
                if (!area.Bounds.Overlaps(view)) continue;
                int firstRow = Mathf.Max(0, Mathf.CeilToInt((area.Bounds.yMin - view.yMin) / step - .5f));
                int lastRow = Mathf.Min(resolution, Mathf.CeilToInt((area.Bounds.yMax - view.yMin) / step - .5f));
                for (int row = firstRow; row < lastRow; row++)
                {
                    float north = view.yMin + (row + .5f) * step;
                    if (north < 0 || north >= YanorraMap.WorldSize) continue;
                    crossings.Clear();
                    foreach (var ring in area.Rings)
                    for (int i = 1; i < ring.Length; i++)
                    {
                        Vector2 a = ring[i - 1], b = ring[i];
                        if ((a.y > north) != (b.y > north))
                            crossings.Add(a.x + (b.x - a.x) * ((north - a.y) / (b.y - a.y)));
                    }
                    crossings.Sort();
                    for (int i = 0; i + 1 < crossings.Count; i += 2)
                    {
                        float west = Mathf.Max(0, crossings[i]);
                        float east = Mathf.Min(YanorraMap.WorldSize, crossings[i + 1]);
                        int first = Mathf.Max(0, Mathf.CeilToInt((west - view.xMin) / step - .5f));
                        int last = Mathf.Min(resolution, Mathf.CeilToInt((east - view.xMin) / step - .5f));
                        for (int column = first; column < last; column++) visit(row, column);
                    }
                }
            }
        }

        private static float Random01(int x, int z, uint salt)
        {
            unchecked
            {
                uint hash = (uint)x * 0x9e3779b9u ^ (uint)z * 0x85ebca6bu ^ salt * 0xc2b2ae35u;
                hash = (hash ^ (hash >> 16)) * 0x7feb352du;
                hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
                return ((hash ^ (hash >> 16)) >> 8) / 16777216f;
            }
        }
    }
}
