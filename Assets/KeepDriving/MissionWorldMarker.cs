using UnityEngine;
using UnityEngine.Rendering;

namespace KeepDriving
{
    internal sealed class MissionWorldMarker
    {
        private const int RingSegments = 64;
        private readonly GameObject root;
        private readonly Transform arrow;
        private readonly LineRenderer ring;
        private readonly Vector3[] ringPoints = new Vector3[RingSegments];
        private float nextSample;

        public MissionWorldMarker(Transform parent, Material material)
        {
            root = new GameObject("Mission destination");
            root.transform.SetParent(parent, false);
            ring = CreateLine("Arrival radius", root.transform, material, .14f);
            ring.loop = true;
            ring.positionCount = RingSegments;
            ring.enabled = false;

            arrow = new GameObject("Bobbing arrow").transform;
            arrow.SetParent(root.transform, false);
            Vector3[] outline =
            {
                new(-.20f, 1.12f, 0f), new(.20f, 1.12f, 0f), new(.20f, .53f, 0f),
                new(.55f, .53f, 0f), Vector3.zero, new(-.55f, .53f, 0f), new(-.20f, .53f, 0f)
            };
            LineRenderer face = CreateLine("Arrow face", arrow, material, .12f);
            face.loop = true;
            face.positionCount = outline.Length;
            face.SetPositions(outline);
            LineRenderer side = CreateLine("Arrow side", arrow, material, .12f);
            side.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
            side.loop = true;
            side.positionCount = outline.Length;
            side.SetPositions(outline);
            root.SetActive(false);
        }

        public void Update(TerrainStream terrain, Vector2 destination, float radius)
        {
            if (Time.unscaledTime >= nextSample)
            {
                nextSample = Time.unscaledTime + .25f;
                bool loaded = terrain.TryGetMissionGround(destination, out Vector3 center);
                root.SetActive(loaded);
                if (loaded)
                {
                    root.transform.position = center;
                    ring.enabled = UpdateRing(terrain, destination, center, radius);
                }
            }

            arrow.localPosition = Vector3.up * (3.2f + Mathf.Sin(Time.time * 2.6f) * .38f);
            arrow.localRotation = Quaternion.Euler(0f, Time.time * 36f, 0f);
        }

        private bool UpdateRing(TerrainStream terrain, Vector2 destination, Vector3 center, float radius)
        {
            for (int index = 0; index < ringPoints.Length; index++)
            {
                float angle = index * (2f * Mathf.PI / RingSegments);
                var offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                if (!terrain.TryGetMissionGround(destination + offset, out Vector3 ground))
                {
                    return false;
                }

                ringPoints[index] = ground - center + Vector3.up * .22f;
            }

            ring.SetPositions(ringPoints);
            return true;
        }

        public void Destroy()
        {
            root.SetActive(false);
            Object.Destroy(root);
        }

        private static LineRenderer CreateLine(string name, Transform parent, Material material, float width)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.useWorldSpace = false;
            line.sharedMaterial = material;
            line.widthMultiplier = width;
            line.numCornerVertices = 2;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }
    }
}
