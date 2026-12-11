using UnityEngine;
using UnityEngine.Rendering;

namespace KeepDriving
{
    internal sealed class MissionWorldMarker
    {
        private const int RingSegments = 64;
        private const int OrbitBlockCount = 10;
        private const float OrbitDegreesPerSecond = 32f;
        private readonly GameObject root;
        private readonly Transform arrow;
        private readonly LineRenderer ring;
        private readonly Transform[] orbitBlocks = new Transform[OrbitBlockCount];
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

            for (int index = 0; index < orbitBlocks.Length; index++)
            {
                var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                block.name = "Orbiting arrival block";
                block.transform.SetParent(root.transform, false);
                var collider = block.GetComponent<BoxCollider>();
                collider.enabled = false;
                Object.Destroy(collider);
                var renderer = block.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                orbitBlocks[index] = block.transform;
            }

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

            if (root.activeSelf)
            {
                UpdateOrbit(terrain, destination, radius);
            }

            arrow.localPosition = Vector3.up * (3.2f + Mathf.Sin(Time.time * 2.6f) * .38f);
            arrow.localRotation = Quaternion.Euler(0f, Time.time * 36f, 0f);
        }

        private void UpdateOrbit(TerrainStream terrain, Vector2 destination, float radius)
        {
            float phase = (Time.time * OrbitDegreesPerSecond % 360f) * Mathf.Deg2Rad;
            float scale = Mathf.Min(radius, 3.5f);
            var dimensions = new Vector3(scale * .10f, scale * .005f, scale * .20f);
            for (int index = 0; index < orbitBlocks.Length; index++)
            {
                Transform block = orbitBlocks[index];
                float angle = phase + index * (2f * Mathf.PI / OrbitBlockCount);
                var offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (radius * .82f);
                Vector3 ground = default;
                bool visible = ring.enabled && terrain.TryGetMissionGround(destination + offset, out ground);
                if (block.gameObject.activeSelf != visible)
                {
                    block.gameObject.SetActive(visible);
                }

                if (visible)
                {
                    block.position = ground + Vector3.up * (.22f + dimensions.y * .5f);
                    block.localRotation = Quaternion.Euler(0f, -angle * Mathf.Rad2Deg, 0f);
                    block.localScale = dimensions;
                }
            }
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
