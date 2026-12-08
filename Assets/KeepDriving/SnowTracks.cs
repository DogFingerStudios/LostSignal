using System;
using UnityEngine;

namespace KeepDriving
{
    /// <summary>
    /// Rasterizes recent foot and wheel impressions into a small map-space texture shared by roads and terrain.
    /// </summary>
    internal sealed class SnowTracks : IDisposable
    {
        private const int Resolution = 512;
        private const float MapWidth = 32f;
        private const float PixelsPerMeter = Resolution / MapWidth;
        private const float RefreshSeconds = .12f;
        private static readonly int TrackTexture = Shader.PropertyToID("_LostSignalSnowTracks");
        private static readonly int TrackArea = Shader.PropertyToID("_LostSignalSnowTrackArea");
        private readonly Texture2D texture = new(Resolution, Resolution, TextureFormat.R8, false, true)
        {
            name = "Snow impressions",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        private readonly byte[] pixels = new byte[Resolution * Resolution];
        private readonly Mark[] marks = new Mark[2048];
        private int nextMark, count;
        private bool dirty = true;
        private Vector2 mapMin;
        private float nextRefresh, lastBurial;

        private struct Mark
        {
            public Vector2 Center;
            public Vector2 Forward;
            public float HalfLength, HalfWidth, Burial;
            public bool Foot;
        }

        public void Add(Vector2 center, Vector2 forward, float length, float width, float burial, bool foot)
        {
            marks[nextMark] = new Mark
            {
                Center = center,
                Forward = forward,
                HalfLength = length * .5f,
                HalfWidth = width * .5f,
                Burial = burial,
                Foot = foot
            };
            nextMark = (nextMark + 1) % marks.Length;
            count = Mathf.Min(count + 1, marks.Length);
            dirty = true;
        }

        public void Update(Vector3 cameraPosition, Vector2 mapPosition, float burial)
        {
            var wantedMin = new Vector2(Mathf.Floor(mapPosition.x / 2f) * 2f, Mathf.Floor(mapPosition.y / 2f) * 2f)
                - Vector2.one * (MapWidth * .5f);
            if (Time.time >= nextRefresh && (dirty || wantedMin != mapMin || burial - lastBurial >= .012f))
            {
                mapMin = wantedMin;
                lastBurial = burial;
                nextRefresh = Time.time + RefreshSeconds;
                dirty = false;
                Array.Clear(pixels, 0, pixels.Length);
                for (int index = 0; index < count; index++)
                {
                    Rasterize(marks[index], burial);
                }

                texture.SetPixelData(pixels, 0);
                texture.Apply(false, false);
                Shader.SetGlobalTexture(TrackTexture, texture);
            }

            // The map origin moves with the streamer. Recompute the shader's world-space sampling origin.
            Vector2 worldMin = mapMin - mapPosition + new Vector2(cameraPosition.x, cameraPosition.z);
            Shader.SetGlobalVector(TrackArea, new Vector4(worldMin.x, worldMin.y, 1f / MapWidth, 0f));
        }

        private void Rasterize(Mark mark, float burial)
        {
            float opacity = 1f - (burial - mark.Burial);
            if (opacity <= 0f)
            {
                return;
            }

            Vector2 side = new(mark.Forward.y, -mark.Forward.x);
            Vector2 center = (mark.Center - mapMin) * PixelsPerMeter;
            float radius = (mark.HalfLength + mark.HalfWidth) * PixelsPerMeter;
            int minX = Mathf.Max(0, Mathf.FloorToInt(center.x - radius));
            int maxX = Mathf.Min(Resolution - 1, Mathf.CeilToInt(center.x + radius));
            int minY = Mathf.Max(0, Mathf.FloorToInt(center.y - radius));
            int maxY = Mathf.Min(Resolution - 1, Mathf.CeilToInt(center.y + radius));
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var offset = (new Vector2(x + .5f, y + .5f) - center) / PixelsPerMeter;
                    float along = Vector2.Dot(offset, mark.Forward) / mark.HalfLength;
                    float across = Vector2.Dot(offset, side) / mark.HalfWidth;
                    float shape = Mathf.Max(Mathf.Abs(along), Mathf.Abs(across));
                    if (mark.Foot)
                    {
                        float soleWidth = along < -.18f ? .73f : 1f;
                        shape = Mathf.Sqrt(along * along + across * across / (soleWidth * soleWidth));
                    }

                    byte strength = (byte)(255f * opacity * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.65f, 1f, shape))));
                    int pixel = y * Resolution + x;
                    if (strength > pixels[pixel])
                    {
                        pixels[pixel] = strength;
                    }
                }
            }
        }

        public void Dispose()
        {
            Shader.SetGlobalVector(TrackArea, Vector4.zero);
            Shader.SetGlobalTexture(TrackTexture, Texture2D.blackTexture);
            UnityEngine.Object.Destroy(texture);
        }
    }
}
