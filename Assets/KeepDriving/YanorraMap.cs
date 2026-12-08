using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;

namespace KeepDriving
{
    internal static class YanorraMap
    {
        public const int TileSize = 500;
        public const int TileCount = 400;
        public const int WorldSize = TileSize * TileCount;
        public const int RasterSize = 2000;
        private const int CellSize = 100;

        [Serializable]
        internal sealed class FeatureCollection
        {
            public string type;
            public Feature[] features;
        }

        [Serializable]
        internal sealed class Feature
        {
            public Properties properties;
            public Geometry geometry;
        }

        [Serializable]
        internal sealed class Properties
        {
            public string id;
            public string name;
            public string site_type;
            public string entity_type;
            public float heading_deg;
        }

        [Serializable]
        internal sealed class Geometry
        {
            public string type;
            public double[] coordinates;
        }

        internal sealed class Values
        {
            private readonly string rawValue;

            public Values(string rawValue)
            {
                this.rawValue = rawValue;
            }

            public double? GetNumber()
            {
                if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
                    && !double.IsNaN(result) && !double.IsInfinity(result))
                {
                    return result;
                }

                return null;
            }

            public string GetText()
            {
                return rawValue;
            }
        }

        private static readonly IReadOnlyDictionary<string, Values> EmptySettings =
            new Dictionary<string, Values>();

        internal readonly struct Point
        {
            public readonly double East;
            public readonly double North;
            public readonly string Id;
            public readonly string Name;
            public readonly float Heading;
            public readonly bool IsCabin;
            public readonly string EntityType;
            public readonly bool Carryable;
            public readonly IReadOnlyDictionary<string, Values> Settings;

            public Point(Feature feature, IReadOnlyDictionary<string, Values> settings = null, bool carryable = true)
            {
                if (!HasMapPoint(feature))
                    throw new FormatException("Expected a Point in Yanorra grid meters within the world boundary.");
                var coordinates = feature.geometry.coordinates;

                East = coordinates[0];
                North = coordinates[1];
                Id = feature.properties?.id;
                Name = feature.properties?.name;
                Heading = feature.properties?.heading_deg ?? 0f;
                IsCabin = feature.properties?.site_type == "Cabin";
                EntityType = feature.properties?.entity_type;
                Carryable = carryable;
                Settings = settings ?? EmptySettings;
            }

            public Vector2Int Tile => new Vector2Int(TileIndex(East), TileIndex(North));
        }

        private static Dictionary<string, Dictionary<string, Values>> ReadSettingsById(string json, Dictionary<string, bool> carryableById = null)
        {
            var result = new Dictionary<string, Dictionary<string, Values>>(StringComparer.Ordinal);
            var collection = ReadJsonObject(json);
            var features = collection.Element("features");
            if (features == null)
            {
                return result;
            }

            foreach (var feature in features.Elements("item"))
            {
                var site = feature.Element("properties");
                string id = (string)site?.Element("id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                if (carryableById != null)
                {
                    switch ((string)site.Element("carryable"))
                    {
                        case "true":
                        case "1":
                            carryableById[id] = true;
                            break;
                        case "false":
                        case "0":
                            carryableById[id] = false;
                            break;
                    }
                }

                var settings = ReadPlacementSettings(site);
                if (settings != null)
                {
                    result[id] = settings;
                }
            }

            return result;
        }

        private static XElement ReadJsonObject(string json)
        {
            using var reader = JsonReaderWriterFactory.CreateJsonReader(
                Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max);
            return XElement.Load(reader);
        }

        private static Dictionary<string, Values> ReadPlacementSettings(XElement site)
        {
            var settings = site.Element("settings_json");
            string type = (string)settings?.Attribute("type");
            if (settings == null || type == "null")
            {
                return null;
            }

            try
            {
                if (type == "string")
                {
                    if (string.IsNullOrWhiteSpace(settings.Value))
                    {
                        return null;
                    }

                    settings = ReadJsonObject(settings.Value);
                }

                if ((string)settings.Attribute("type") != "object")
                {
                    throw new FormatException("Expected a JSON object.");
                }

                var values = new Dictionary<string, Values>(StringComparer.Ordinal);
                foreach (var entry in settings.Elements())
                {
                    string key = (string)entry.Attribute("item") ?? entry.Name.LocalName;
                    values[key] = new Values(ReadRawValue(entry));
                }

                return values;
            }
            catch (Exception error) when (error is XmlException || error is FormatException)
            {
                Debug.LogWarning($"Invalid settings_json for map placement '{(string)site.Element("name")}' ({(string)site.Element("id")}). Using default settings. {error.Message}");
                return null;
            }
        }

        private static string ReadRawValue(XElement entry)
        {
            switch ((string)entry.Attribute("type"))
            {
                case "null":
                    return null;
                case "array":
                case "object":
                    using (var buffer = new MemoryStream())
                    {
                        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(buffer, Encoding.UTF8, false))
                        {
                            // The JSON writer expects its outer element to be named root.
                            var root = new XElement("root", entry.Attribute("type"), entry.Nodes());
                            root.WriteTo(writer);
                        }

                        return Encoding.UTF8.GetString(buffer.ToArray());
                    }
                default:
                    return entry.Value;
            }
        }

        public static int TileIndex(double value) => value == WorldSize ? TileCount - 1 : (int)Math.Floor(value / TileSize);

        private static bool WithinMap(double value) => value >= 0 && value <= WorldSize;

        private static bool HasMapPoint(Feature feature)
        {
            var geometry = feature?.geometry;
            var coordinates = geometry?.coordinates;
            return geometry?.type == "Point" && coordinates != null && coordinates.Length >= 2
                && WithinMap(coordinates[0]) && WithinMap(coordinates[1]);
        }

        private static Feature[] ReadFeatures(TextAsset asset)
        {
            if (!asset) throw new InvalidOperationException("A Yanorra GeoJSON asset is missing.");
            var collection = JsonUtility.FromJson<FeatureCollection>(asset.text);
            if (collection?.type != "FeatureCollection" || collection.features == null)
                throw new FormatException($"Expected a GeoJSON FeatureCollection in {asset.name}.");
            return collection.features;
        }

        public static Point ReadSpawn(TextAsset asset)
        {
            var features = ReadFeatures(asset);
            if (features.Length != 1) throw new FormatException("spawn_point.geojson must contain exactly one point.");
            return new Point(features[0]);
        }

        public static List<Point> ReadEntities(TextAsset asset)
        {
            var points = new List<Point>();
            if (!asset)
            {
                return points;
            }

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var carryableById = new Dictionary<string, bool>(StringComparer.Ordinal);
            var settingsById = ReadSettingsById(asset.text, carryableById);
            foreach (var feature in ReadFeatures(asset))
            {
                string type = feature?.properties?.entity_type;
                if (type is not ("Battery" or "WorkTruck1"))
                {
                    Debug.LogWarning($"Skipping unsupported entity type '{type}' in {asset.name}.");
                    continue;
                }

                string id = feature.properties.id;
                if (!HasMapPoint(feature) || string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                {
                    Debug.LogWarning($"Skipping {type} entity '{id}' in {asset.name}. It needs a valid point and a unique ID.");
                    continue;
                }

                bool carryable = carryableById.TryGetValue(id, out bool authoredValue) ? authoredValue : type == "Battery";
                points.Add(CreatePlacementPoint(feature, settingsById, carryable));
            }

            return points;
        }

        public static List<Point> ReadWorkTruckSites(TextAsset asset)
        {
            var points = new List<Point>();
            var features = ReadFeatures(asset);
            var settingsById = ReadSettingsById(asset.text);
            foreach (var feature in features)
            {
                if (feature?.properties?.site_type != "WorkTruck") continue;
                if (!HasMapPoint(feature))
                {
                    var label = feature.properties.name ?? feature.properties.id ?? "(unnamed)";
                    Debug.LogWarning($"Skipping WorkTruck site '{label}' in {asset.name}. It needs a point within the Yanorra grid.");
                    continue;
                }
                points.Add(CreatePlacementPoint(feature, settingsById));
            }
            return points;
        }

        public static Dictionary<Vector2Int, List<Point>> ReadSites(TextAsset asset)
        {
            var result = new Dictionary<Vector2Int, List<Point>>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var features = ReadFeatures(asset);
            var settingsById = ReadSettingsById(asset.text);
            foreach (var feature in features)
            {
                if (feature?.properties?.site_type is not ("Horizon Chain node" or "Cabin"))
                {
                    continue;
                }

                var point = CreatePlacementPoint(feature, settingsById);
                if (string.IsNullOrWhiteSpace(point.Id) || string.IsNullOrWhiteSpace(point.Name) || !ids.Add(point.Id))
                    throw new FormatException("Each Horizon Chain node and cabin needs a unique id and a name.");
                if (!result.TryGetValue(point.Tile, out var points))
                    result.Add(point.Tile, points = new List<Point>());
                points.Add(point);
            }
            return result;
        }

        private static Point CreatePlacementPoint(Feature feature, Dictionary<string, Dictionary<string, Values>> settingsById, bool carryable = true)
        {
            string id = feature.properties.id;
            if (id != null && settingsById.TryGetValue(id, out var settings))
            {
                return new Point(feature, settings, carryable);
            }

            return new Point(feature, carryable: carryable);
        }

        internal sealed class Elevation
        {
            private readonly float[] _pixels;
            private readonly ControlPointSurface _surface;
            public readonly float Min;
            public readonly float Max;

            public Elevation(TextAsset asset)
            {
                _pixels = new float[RasterSize * RasterSize];
                var bytes = asset ? asset.bytes : null;
                if (bytes == null || bytes.Length != _pixels.Length * sizeof(float) || !BitConverter.IsLittleEndian)
                    throw new FormatException("Expected the Yanorra 2000 x 2000 little-endian Float32 elevation asset.");
                Buffer.BlockCopy(bytes, 0, _pixels, 0, bytes.Length);
                Min = float.PositiveInfinity;
                Max = float.NegativeInfinity;
                foreach (float value in _pixels)
                {
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        throw new FormatException("The Yanorra elevation asset contains missing or invalid heights.");
                    Min = Math.Min(Min, value);
                    Max = Math.Max(Max, value);
                }
            }

            public Elevation(TextAsset controlPoints, TextAsset fallback, TextAsset bake = null)
            {
                _surface = ControlPointSurface.Load(controlPoints, fallback, bake);
                Min = _surface.Min;
                Max = _surface.Max;
            }

            public float Sample(double east, double north)
            {
                if (_surface != null) return _surface.SampleHeight(east, north);
                // GeoTIFF rows run from north to south. Values are stored at pixel centers.
                double x = Math.Max(0, Math.Min(RasterSize - 1, east / CellSize - 0.5));
                double z = Math.Max(0, Math.Min(RasterSize - 1, (WorldSize - north) / CellSize - 0.5));
                int x0 = (int)x, z0 = (int)z;
                int x1 = Math.Min(x0 + 1, RasterSize - 1), z1 = Math.Min(z0 + 1, RasterSize - 1);
                float a = Mathf.Lerp(_pixels[z0 * RasterSize + x0], _pixels[z0 * RasterSize + x1], (float)(x - x0));
                float b = Mathf.Lerp(_pixels[z1 * RasterSize + x0], _pixels[z1 * RasterSize + x1], (float)(x - x0));
                return Mathf.Lerp(a, b, (float)(z - z0));
            }
        }
    }
}
