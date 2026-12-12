using System;
using Unity.AI.Navigation;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Builds everything in the generated cemetery except the graves (those are <see cref="GraveField"/>'s),
    /// locally on every machine from the same <see cref="CemeteryLayout"/>: the ground painted with the district
    /// map and its paths, the boundary wall and treeline, trees, bushes and monuments, the landmarks, and the
    /// safe-zone buildings. All greybox, built from Unity's primitive meshes with the project's greybox
    /// materials, and static-batched once built. Nothing here is networked: it's all derived from the seed.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CemeteryBuilder : MonoBehaviour
    {
        private enum Shape { Cube, Cylinder, Sphere, Capsule }

        private enum Solid { None, Box, Capsule }

        [SerializeField] private GraveField m_Field;
        [Tooltip("The ground box: resized to the map and painted with the district map.")]
        [SerializeField] private Transform m_Ground;

        [Header("Materials")]
        [SerializeField] private Material m_Stone;
        [SerializeField] private Material m_Wood;
        [SerializeField] private Material m_Foliage;
        [SerializeField] private Material m_Birch;
        [SerializeField] private Material m_Iron;
        [Tooltip("Doorways and the bottom of the well.")]
        [SerializeField] private Material m_Dark;
        [SerializeField] private Material m_LampGlass;

        [Header("Ground map")]
        [Tooltip("Pixels across the ground texture (it covers the map plus the margin outside the fence).")]
        [SerializeField, Range(256, 2048)] private int m_MapResolution = 1024;
        [SerializeField] private Color32 m_WoodsColor = new(52, 66, 40, 255);
        [SerializeField] private Color32 m_RichColor = new(92, 104, 74, 255);
        [SerializeField] private Color32 m_TrenchColor = new(88, 66, 46, 255);
        [SerializeField] private Color32 m_PathColor = new(118, 112, 100, 255);
        [SerializeField] private Color32 m_OutsideColor = new(36, 44, 30, 255);
        [SerializeField] private Color32 m_ClearingColor = new(100, 86, 66, 255);
        [SerializeField] private Color32 m_PlazaColor = new(120, 118, 112, 255);

        [Header("Safe zone lamps")]
        [SerializeField] private Color m_LampColor = new(1f, 0.74f, 0.42f);
        [SerializeField, Min(0f)] private float m_LampIntensity = 3f;
        [SerializeField, Min(0f)] private float m_LampRange = 10f;

        private Mesh m_Cube;
        private Mesh m_Cylinder;
        private Mesh m_Sphere;
        private Mesh m_Capsule;
        private Mesh m_GroundMesh;
        private Material m_GroundMaterial;
        private Texture2D m_Map;
        private Transform m_Root;

        /// <summary>Whether the scenery for the current field is built.</summary>
        public bool IsBuilt { get; private set; }

        /// <summary>
        /// The district map painted on the ground: districts, paths, clearings, safe-zone plazas. It covers
        /// <see cref="MapExtent"/> metres square, centred on the world origin. For the shed map later.
        /// </summary>
        public Texture2D MapTexture => m_Map;

        public float MapExtent { get; private set; }

        /// <summary>Raised on every machine once the scenery is built.</summary>
        public event Action Built;

        private void OnEnable()
        {
            if (m_Field == null)
            {
                return;
            }
            m_Field.Built += Build;
            if (m_Field.IsBuilt && !IsBuilt)
            {
                Build();
            }
        }

        private void OnDisable()
        {
            if (m_Field != null)
            {
                m_Field.Built -= Build;
            }
        }

        private void OnDestroy()
        {
            Clear();
            if (m_GroundMesh != null) Destroy(m_GroundMesh);
        }

        private void Build()
        {
            var layout = m_Field.Layout;
            if (layout == null)
            {
                return;
            }
            Clear();
            CacheMeshes();

            m_Root = new GameObject("Cemetery (generated)").transform;
            m_Root.SetParent(transform, false);

            BuildGround(layout);
            BuildFence(layout);
            foreach (var prop in layout.Props)
            {
                BuildProp(prop);
            }
            for (var i = 0; i < layout.Landmarks.Count; i++)
            {
                BuildLandmark(layout.Landmarks[i], layout.Seed, i);
            }
            foreach (var zone in layout.SafeZones)
            {
                BuildSafeZone(zone);
            }

            // Thousands of greybox pieces that never move: merge them into a few big batches.
            StaticBatchingUtility.Combine(m_Root.gameObject);

            IsBuilt = true;
            Built?.Invoke();
        }

        private void Clear()
        {
            IsBuilt = false;
            if (m_Root != null)
            {
                Destroy(m_Root.gameObject);
                m_Root = null;
            }
            if (m_Map != null)
            {
                Destroy(m_Map);
                m_Map = null;
            }
            if (m_GroundMaterial != null)
            {
                Destroy(m_GroundMaterial);
                m_GroundMaterial = null;
            }
        }

        private void CacheMeshes()
        {
            if (m_Cube != null)
            {
                return;
            }
            m_Cube = PrimitiveMesh(PrimitiveType.Cube);
            m_Cylinder = PrimitiveMesh(PrimitiveType.Cylinder);
            m_Sphere = PrimitiveMesh(PrimitiveType.Sphere);
            m_Capsule = PrimitiveMesh(PrimitiveType.Capsule);

            static Mesh PrimitiveMesh(PrimitiveType type)
            {
                var temp = GameObject.CreatePrimitive(type);
                var mesh = temp.GetComponent<MeshFilter>().sharedMesh;
                Destroy(temp);
                return mesh;
            }
        }

        // ------------------------------------------------------------------ ground

        private void BuildGround(CemeteryLayout layout)
        {
            var settings = layout.Settings;
            var extent = settings.Size + 2f * settings.OutsideMargin;
            MapExtent = extent;
            m_Map = PaintMap(layout, extent);

            if (m_Ground == null)
            {
                return;
            }
            // A flat top face with UVs running with world X and Z, so the map lines up with the world;
            // the box collider keeps the ground solid.
            if (m_GroundMesh == null)
            {
                m_GroundMesh = new Mesh { name = "Ground top" };
                m_GroundMesh.SetVertices(new[] { new Vector3(-0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(0.5f, 0.5f, -0.5f) });
                m_GroundMesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) });
                m_GroundMesh.SetNormals(new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
                m_GroundMesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
                m_GroundMesh.RecalculateBounds();
            }
            m_Ground.localPosition = new Vector3(0f, -0.5f, 0f);
            m_Ground.localRotation = Quaternion.identity;
            m_Ground.localScale = new Vector3(extent, 1f, extent);
            if (m_Ground.TryGetComponent<MeshFilter>(out var filter))
            {
                filter.sharedMesh = m_GroundMesh;
            }
            if (m_Ground.TryGetComponent<MeshRenderer>(out var renderer))
            {
                m_GroundMaterial = new Material(renderer.sharedMaterial) { name = "Ground (cemetery map)" };
                m_GroundMaterial.SetTexture("_BaseMap", m_Map);
                m_GroundMaterial.SetColor("_BaseColor", Color.white);
                renderer.sharedMaterial = m_GroundMaterial;
            }
        }

        private Texture2D PaintMap(CemeteryLayout layout, float extent)
        {
            var settings = layout.Settings;
            var res = m_MapResolution;
            var pixels = new Color32[res * res];
            var half = layout.HalfSize;
            var step = extent / res;
            var start = -extent * 0.5f;
            var pathHalf = settings.PathWidth * 0.5f;
            var plazaRadius = settings.SafeZoneClear * 0.75f;

            for (var y = 0; y < res; y++)
            {
                var wz = start + (y + 0.5f) * step;
                for (var x = 0; x < res; x++)
                {
                    var wx = start + (x + 0.5f) * step;
                    Color32 c;
                    if (wx < -half || wx > half || wz < -half || wz > half)
                    {
                        c = m_OutsideColor;
                    }
                    else
                    {
                        var site = layout.NearestSite(new Vector2(wx, wz), out var edge);
                        c = edge < pathHalf ? m_PathColor : layout.Districts[site].Type switch
                        {
                            District.RichRow => m_RichColor,
                            District.MassTrenches => m_TrenchColor,
                            _ => m_WoodsColor,
                        };
                        foreach (var clear in settings.KeepClear)
                        {
                            if (Sq(wx - clear.Center.x, wz - clear.Center.z) < clear.Radius * clear.Radius)
                            {
                                c = m_ClearingColor;
                            }
                        }
                        foreach (var zone in layout.SafeZones)
                        {
                            if (Sq(wx - zone.Position.x, wz - zone.Position.z) < plazaRadius * plazaRadius)
                            {
                                c = m_PlazaColor;
                            }
                        }
                    }
                    // Soft blotches and a little grain, so big areas don't read as flat colour.
                    var shade = 1f + (Mathf.PerlinNoise(wx * 0.045f + 31.7f, wz * 0.045f + 11.3f) - 0.5f) * 0.16f
                                   + (Hash(x, y) - 0.5f) * 0.06f;
                    pixels[y * res + x] = new Color32(Shade(c.r, shade), Shade(c.g, shade), Shade(c.b, shade), 255);
                }
            }

            var map = new Texture2D(res, res, TextureFormat.RGBA32, true, false)
            {
                name = "Cemetery map",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
            };
            map.SetPixels32(pixels);
            map.Apply(true, true);
            return map;

            static float Sq(float dx, float dz) => dx * dx + dz * dz;
            static byte Shade(byte v, float k) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * k), 0, 255);
            static float Hash(int x, int y)
            {
                var h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }

        // ------------------------------------------------------------------ edge

        private void BuildFence(CemeteryLayout layout)
        {
            var root = Group("Boundary wall");
            var half = layout.HalfSize;
            var size = layout.Settings.Size;
            Part(root, Shape.Cube, m_Iron, new Vector3(0f, 1.3f, half + 0.15f), new Vector3(size + 0.6f, 2.6f, 0.3f));
            Part(root, Shape.Cube, m_Iron, new Vector3(0f, 1.3f, -half - 0.15f), new Vector3(size + 0.6f, 2.6f, 0.3f));
            Part(root, Shape.Cube, m_Iron, new Vector3(half + 0.15f, 1.3f, 0f), new Vector3(0.3f, 2.6f, size + 0.6f));
            Part(root, Shape.Cube, m_Iron, new Vector3(-half - 0.15f, 1.3f, 0f), new Vector3(0.3f, 2.6f, size + 0.6f));
            var posts = Mathf.Max(1, Mathf.RoundToInt(size / 25f));
            for (var i = 0; i <= posts; i++)
            {
                var along = -half + i * size / posts;
                var post = new Vector3(0.5f, 3.1f, 0.5f);
                Part(root, Shape.Cube, m_Iron, new Vector3(along, 1.55f, half + 0.15f), post, solid: Solid.None);
                Part(root, Shape.Cube, m_Iron, new Vector3(along, 1.55f, -half - 0.15f), post, solid: Solid.None);
                Part(root, Shape.Cube, m_Iron, new Vector3(half + 0.15f, 1.55f, along), post, solid: Solid.None);
                Part(root, Shape.Cube, m_Iron, new Vector3(-half - 0.15f, 1.55f, along), post, solid: Solid.None);
            }
        }

        // ------------------------------------------------------------------ props

        private void BuildProp(PropSpot prop)
        {
            var t = Group(prop.Kind.ToString(), prop.Position, prop.Yaw, prop.Scale);
            switch (prop.Kind)
            {
                case PropKind.Tree:
                case PropKind.OuterTree:
                    var solid = prop.Kind == PropKind.Tree ? Solid.Capsule : Solid.None;
                    Part(t, Shape.Cylinder, m_Wood, new Vector3(0f, 1.6f, 0f), new Vector3(0.45f, 1.6f, 0.45f), solid: solid);
                    Part(t, Shape.Sphere, m_Foliage, new Vector3(0f, 4.4f, 0f), new Vector3(3.3f, 3.4f, 3.3f), solid: Solid.None);
                    Part(t, Shape.Sphere, m_Foliage, new Vector3(0.5f, 5.8f, 0.3f), new Vector3(2.2f, 2.4f, 2.2f), solid: Solid.None);
                    break;
                case PropKind.Bush:
                    Part(t, Shape.Sphere, m_Foliage, new Vector3(0f, 0.55f, 0f), new Vector3(1.9f, 1.2f, 1.7f));
                    break;
                case PropKind.Mausoleum:
                    BuildMausoleum(t);
                    break;
                case PropKind.Obelisk:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.35f, 0f), new Vector3(1.4f, 0.7f, 1.4f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 3f, 0f), new Vector3(0.7f, 4.6f, 0.7f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 5.45f, 0f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(45f, 0f, 45f), Solid.None);
                    break;
                case PropKind.Angel:
                    BuildAngel(t, 1f);
                    break;
            }
        }

        private void BuildMausoleum(Transform t)
        {
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.2f, 0f), new Vector3(4.4f, 0.4f, 6.4f));
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 1.9f, 0.2f), new Vector3(3.8f, 3f, 5.6f));
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 3.6f, 0.2f), new Vector3(4.3f, 0.4f, 6.1f), solid: Solid.None);
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 3.8f, 0.2f), new Vector3(2.4f, 2.4f, 5.9f), new Vector3(0f, 0f, 45f), Solid.None);
            Part(t, Shape.Cube, m_Dark, new Vector3(0f, 1.5f, -2.62f), new Vector3(1.4f, 2.4f, 0.06f), solid: Solid.None);
            Part(t, Shape.Cylinder, m_Stone, new Vector3(-1.5f, 1.7f, -2.9f), new Vector3(0.35f, 1.5f, 0.35f), solid: Solid.Capsule);
            Part(t, Shape.Cylinder, m_Stone, new Vector3(1.5f, 1.7f, -2.9f), new Vector3(0.35f, 1.5f, 0.35f), solid: Solid.Capsule);
        }

        private void BuildAngel(Transform t, float size)
        {
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.7f, 0f) * size, new Vector3(1.2f, 1.4f, 1.2f) * size);
            Part(t, Shape.Capsule, m_Stone, new Vector3(0f, 2.2f, 0f) * size, new Vector3(0.6f, 0.8f, 0.5f) * size, solid: Solid.None);
            Part(t, Shape.Sphere, m_Stone, new Vector3(0f, 3.1f, -0.12f) * size, Vector3.one * 0.4f * size, solid: Solid.None);
            Part(t, Shape.Cube, m_Stone, new Vector3(-0.42f, 2.5f, 0.25f) * size, new Vector3(0.1f, 1.3f, 0.7f) * size, new Vector3(0f, -20f, 15f), Solid.None);
            Part(t, Shape.Cube, m_Stone, new Vector3(0.42f, 2.5f, 0.25f) * size, new Vector3(0.1f, 1.3f, 0.7f) * size, new Vector3(0f, 20f, -15f), Solid.None);
        }

        // ------------------------------------------------------------------ landmarks

        private void BuildLandmark(LandmarkSite site, int seed, int index)
        {
            var t = Group($"Landmark: {site.Kind}", site.Position, site.Yaw, 1f);
            var rng = new SeededRandom(unchecked(seed * 31 + index * 7919 + 0x51ED));
            switch (site.Kind)
            {
                case LandmarkKind.WeepingAngel:
                    BuildAngel(t, 2.4f);
                    break;

                case LandmarkKind.BirchGrove:
                    for (var i = 0; i < 14; i++)
                    {
                        var p = rng.Range(0f, 1f);
                        var angle = rng.Range(0f, Mathf.PI * 2f);
                        var r = Mathf.Sqrt(p) * (site.Radius - 2.5f);
                        var height = rng.Range(6f, 9.5f);
                        var trunk = new Vector3(Mathf.Cos(angle) * r, 0f, Mathf.Sin(angle) * r);
                        Part(t, Shape.Cylinder, m_Birch, trunk + Vector3.up * height * 0.5f, new Vector3(0.3f, height * 0.5f, 0.3f), solid: Solid.Capsule);
                        Part(t, Shape.Sphere, m_Foliage, trunk + Vector3.up * (height + 0.6f), new Vector3(2.4f, 2.8f, 2.4f), solid: Solid.None);
                    }
                    break;

                case LandmarkKind.ChapelRuin:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.12f, 0f), new Vector3(9f, 0.25f, 13f));
                    for (var k = 0; k < 4; k++)
                    {
                        for (var side = -1; side <= 1; side += 2)
                        {
                            if (rng.Chance(0.25f)) continue;
                            var h = rng.Range(0.8f, 4.8f);
                            Part(t, Shape.Cube, m_Stone, new Vector3(side * 4.2f, h * 0.5f, -4.5f + k * 3f), new Vector3(0.6f, h, 2.9f));
                        }
                    }
                    for (var k = 0; k < 3; k++)
                    {
                        if (rng.Chance(0.2f)) continue;
                        var h = rng.Range(1.5f, 5.5f);
                        Part(t, Shape.Cube, m_Stone, new Vector3(-3f + k * 3f, h * 0.5f, 6.2f), new Vector3(2.9f, h, 0.6f));
                    }
                    Part(t, Shape.Cube, m_Stone, new Vector3(-1.6f, 2.5f, -6.2f), new Vector3(0.8f, 5f, 0.8f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(1.6f, 2.5f, -6.2f), new Vector3(0.8f, 5f, 0.8f));
                    if (rng.Chance(0.6f))
                    {
                        Part(t, Shape.Cube, m_Stone, new Vector3(0f, 5.3f, -6.2f), new Vector3(4f, 0.6f, 0.8f), solid: Solid.None);
                    }
                    break;

                case LandmarkKind.DeadOak:
                    Part(t, Shape.Cylinder, m_Wood, new Vector3(0f, 3.2f, 0f), new Vector3(1.6f, 3.2f, 1.6f), solid: Solid.Capsule);
                    for (var k = 0; k < 6; k++)
                    {
                        var tilt = rng.Range(35f, 70f);
                        var rotation = Quaternion.Euler(0f, k * 60f + rng.Range(-15f, 15f), 0f) * Quaternion.Euler(tilt, 0f, 0f);
                        var length = rng.Range(1.6f, 2.6f);
                        var top = new Vector3(0f, rng.Range(4.8f, 6.2f), 0f);
                        Part(t, Shape.Cylinder, m_Wood, top + rotation * Vector3.up * length, new Vector3(0.35f, length, 0.35f), rotation.eulerAngles, Solid.None);
                    }
                    break;

                case LandmarkKind.Well:
                    Part(t, Shape.Cylinder, m_Stone, new Vector3(0f, 0.45f, 0f), new Vector3(2.4f, 0.45f, 2.4f));
                    Part(t, Shape.Cylinder, m_Dark, new Vector3(0f, 0.91f, 0f), new Vector3(1.9f, 0.01f, 1.9f), solid: Solid.None);
                    Part(t, Shape.Cube, m_Wood, new Vector3(-1.1f, 1.1f, 0f), new Vector3(0.2f, 2.2f, 0.2f));
                    Part(t, Shape.Cube, m_Wood, new Vector3(1.1f, 1.1f, 0f), new Vector3(0.2f, 2.2f, 0.2f));
                    Part(t, Shape.Cube, m_Wood, new Vector3(0f, 2.2f, 0f), new Vector3(2.4f, 0.18f, 0.18f), solid: Solid.None);
                    Part(t, Shape.Cube, m_Wood, new Vector3(0f, 2.5f, 0f), new Vector3(2.8f, 0.12f, 1.6f), solid: Solid.None);
                    break;

                case LandmarkKind.BellTower:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 5.5f, 0f), new Vector3(4f, 11f, 4f));
                    Part(t, Shape.Cube, m_Dark, new Vector3(0f, 1.3f, -2.02f), new Vector3(1.3f, 2.6f, 0.06f), solid: Solid.None);
                    for (var k = 0; k < 4; k++)
                    {
                        var corner = new Vector3(k < 2 ? -1.7f : 1.7f, 12.5f, k % 2 == 0 ? -1.7f : 1.7f);
                        Part(t, Shape.Cube, m_Stone, corner, new Vector3(0.6f, 3f, 0.6f), solid: Solid.None);
                    }
                    Part(t, Shape.Sphere, m_Iron, new Vector3(0f, 12.4f, 0f), new Vector3(1.4f, 1.3f, 1.4f), solid: Solid.None);
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 14.25f, 0f), new Vector3(4.8f, 0.5f, 4.8f), solid: Solid.None);
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 16f, 0f), new Vector3(0.6f, 3f, 0.6f), solid: Solid.None);
                    break;

                case LandmarkKind.GreatObelisk:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.3f, 0f), new Vector3(6f, 0.6f, 6f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.9f, 0f), new Vector3(4.5f, 0.6f, 4.5f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 1.5f, 0f), new Vector3(3f, 0.6f, 3f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 6.8f, 0f), new Vector3(1.6f, 10f, 1.6f));
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, 12.2f, 0f), new Vector3(1f, 1f, 1f), new Vector3(45f, 0f, 45f), Solid.None);
                    break;
            }
        }

        // ------------------------------------------------------------------ safe zones

        private void BuildSafeZone(SafeZoneSite site)
        {
            var t = Group($"Safe zone: {site.Kind}", site.Position, site.Yaw, 1f);
            float width, length, height, doorWidth, doorHeight;
            switch (site.Kind)
            {
                case SafeZoneKind.Crypt:
                    width = 7f; length = 8f; height = 3.2f; doorWidth = 1.6f; doorHeight = 2.4f;
                    break;
                case SafeZoneKind.Ossuary:
                    width = 7f; length = 7f; height = 4f; doorWidth = 1.8f; doorHeight = 2.8f;
                    break;
                default:
                    width = 8f; length = 12f; height = 5f; doorWidth = 2f; doorHeight = 3f;
                    break;
            }
            const float wall = 0.4f;
            var sideWidth = (width - doorWidth) * 0.5f;
            var front = -length * 0.5f + wall * 0.5f;
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, 0.05f, 0f), new Vector3(width, 0.1f, length));
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, height * 0.5f, length * 0.5f - wall * 0.5f), new Vector3(width, height, wall));
            Part(t, Shape.Cube, m_Stone, new Vector3(-(width - wall) * 0.5f, height * 0.5f, 0f), new Vector3(wall, height, length));
            Part(t, Shape.Cube, m_Stone, new Vector3((width - wall) * 0.5f, height * 0.5f, 0f), new Vector3(wall, height, length));
            Part(t, Shape.Cube, m_Stone, new Vector3(-(doorWidth + sideWidth) * 0.5f, height * 0.5f, front), new Vector3(sideWidth, height, wall));
            Part(t, Shape.Cube, m_Stone, new Vector3((doorWidth + sideWidth) * 0.5f, height * 0.5f, front), new Vector3(sideWidth, height, wall));
            Part(t, Shape.Cube, m_Stone, new Vector3(0f, (doorHeight + height) * 0.5f, front), new Vector3(doorWidth, height - doorHeight, wall));

            switch (site.Kind)
            {
                case SafeZoneKind.Chapel:
                    Part(t, Shape.Cube, m_Wood, new Vector3(-width * 0.25f, height + 1.1f, 0f), new Vector3(width * 0.62f, 0.3f, length + 0.6f), new Vector3(0f, 0f, 30f), Solid.None);
                    Part(t, Shape.Cube, m_Wood, new Vector3(width * 0.25f, height + 1.1f, 0f), new Vector3(width * 0.62f, 0.3f, length + 0.6f), new Vector3(0f, 0f, -30f), Solid.None);
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, height + 2.6f, -length * 0.5f + 1f), new Vector3(1.6f, 2.6f, 1.6f), solid: Solid.None);
                    break;
                case SafeZoneKind.Crypt:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, height + 0.25f, 0f), new Vector3(width + 0.8f, 0.5f, length + 0.8f), solid: Solid.None);
                    Part(t, Shape.Cylinder, m_Stone, new Vector3(-1.4f, height * 0.5f, -length * 0.5f - 0.6f), new Vector3(0.5f, height * 0.5f, 0.5f), solid: Solid.Capsule);
                    Part(t, Shape.Cylinder, m_Stone, new Vector3(1.4f, height * 0.5f, -length * 0.5f - 0.6f), new Vector3(0.5f, height * 0.5f, 0.5f), solid: Solid.Capsule);
                    break;
                default:
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, height + 0.2f, 0f), new Vector3(width + 0.6f, 0.4f, length + 0.6f), solid: Solid.None);
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, height + 0.6f, 0f), new Vector3(width * 0.6f, 0.4f, length * 0.6f), new Vector3(0f, 45f, 0f), Solid.None);
                    Part(t, Shape.Cube, m_Stone, new Vector3(0f, height + 1f, 0f), new Vector3(width * 0.3f, 0.4f, length * 0.3f), solid: Solid.None);
                    break;
            }

            // The drop box against the back wall: loot carried in here is banked (TeamBank).
            var box = Part(t, Shape.Cube, m_Wood, new Vector3(width * 0.25f, 0.5f, length * 0.5f - wall - 0.45f), new Vector3(1.1f, 0.9f, 0.7f));
            box.name = "Drop box";
            Part(t, Shape.Cube, m_Dark, new Vector3(width * 0.25f, 0.96f, length * 0.5f - wall - 0.45f), new Vector3(0.6f, 0.03f, 0.12f), solid: Solid.None);

            // A warm lamp inside, so shelter reads as shelter at night.
            var lamp = new GameObject("Lamp").transform;
            lamp.SetParent(t, false);
            lamp.localPosition = new Vector3(0f, height - 0.7f, 0f);
            var light = lamp.gameObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = m_LampColor;
            light.intensity = m_LampIntensity;
            light.range = m_LampRange;
            light.shadows = LightShadows.None;
            if (m_LampGlass != null)
            {
                Part(lamp, Shape.Cube, m_LampGlass, Vector3.zero, new Vector3(0.25f, 0.35f, 0.25f), solid: Solid.None);
            }

            var interior = new Bounds(new Vector3(0f, height * 0.5f, 0f), new Vector3(width - 2f * wall, height, length - 2f * wall));
            t.gameObject.AddComponent<SafeZone>().Init(site.Kind, interior);

            // He can't walk in, or into the doorway.
            var keepOut = t.gameObject.AddComponent<NavMeshModifierVolume>();
            keepOut.center = new Vector3(0f, height * 0.5f, -0.4f);
            keepOut.size = new Vector3(width + 1f, height + 2f, length + 1.8f);
            keepOut.area = 1; // Not Walkable
        }

        // ------------------------------------------------------------------ helpers

        private Transform Group(string name, Vector3 position = default, float yaw = 0f, float scale = 1f)
        {
            var t = new GameObject(name).transform;
            t.SetParent(m_Root, false);
            t.localPosition = position;
            t.localRotation = Quaternion.Euler(0f, yaw, 0f);
            t.localScale = Vector3.one * scale;
            return t;
        }

        private Transform Part(Transform parent, Shape shape, Material material, Vector3 position, Vector3 scale,
            Vector3 euler = default, Solid solid = Solid.Box)
        {
            var mesh = shape switch
            {
                Shape.Cylinder => m_Cylinder,
                Shape.Sphere => m_Sphere,
                Shape.Capsule => m_Capsule,
                _ => m_Cube,
            };
            var go = new GameObject(shape.ToString());
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = position;
            t.localRotation = Quaternion.Euler(euler);
            t.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            switch (solid)
            {
                case Solid.Box:
                    var box = go.AddComponent<BoxCollider>();
                    box.center = mesh.bounds.center;
                    box.size = mesh.bounds.size;
                    break;
                case Solid.Capsule:
                    var capsule = go.AddComponent<CapsuleCollider>();
                    capsule.direction = 1;
                    capsule.radius = 0.5f;
                    capsule.height = 2f;
                    break;
            }
            return t;
        }
    }
}
