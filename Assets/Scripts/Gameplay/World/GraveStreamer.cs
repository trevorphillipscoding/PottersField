using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Builds and draws the field's graves for <see cref="GraveField"/>. The map is cut into square cells. Cells
    /// near an observer (a player, the Groundskeeper, the camera) get real grave objects, taken from a pool, with
    /// the colliders that digging and his line of sight need. Every other grave has no object at all: it is drawn
    /// straight from the layout with GPU instancing, in blocks of cells. Both use the same meshes and the same
    /// pose (dig depth, lean), so a grave doesn't change as it crosses over; only the pit and loot are left out
    /// of the far drawing.
    /// </summary>
    internal sealed class GraveStreamer : IDisposable
    {
        private const int k_MaxPerDraw = 1023;

        [Serializable]
        public struct Settings
        {
            [Tooltip("Side of one streaming cell, in metres.")]
            [Min(4f)] public float CellSize;
            [Tooltip("Cells per side of one far-drawing block (one draw per mesh and material per block).")]
            [Min(1)] public int BlockCells;
            [Tooltip("Graves within this distance of an observer are built as objects.")]
            [Min(5f)] public float BuildRadius;
            [Tooltip("Built graves go back to the pool once every observer is further than this.")]
            [Min(5f)] public float KeepRadius;
            [Tooltip("Most cells built per frame, nearest first, so walking doesn't hitch. Far drawing covers the rest meanwhile.")]
            [Min(1)] public int CellsPerFrame;

            public static Settings Default => new()
            {
                CellSize = 16f,
                BlockCells = 4,
                BuildRadius = 40f,
                KeepRadius = 52f,
                CellsPerFrame = 3,
            };
        }

        private readonly struct PartKey : IEquatable<PartKey>
        {
            public readonly Mesh Mesh;
            public readonly Material Material;
            public readonly int Submesh;
            public readonly ShadowCastingMode Shadows;
            public readonly bool ReceiveShadows;
            public readonly int Layer;
            public readonly uint RenderingLayers;

            public PartKey(Mesh mesh, Material material, int submesh, Renderer renderer)
            {
                Mesh = mesh;
                Material = material;
                Submesh = submesh;
                Shadows = renderer.shadowCastingMode;
                ReceiveShadows = renderer.receiveShadows;
                Layer = renderer.gameObject.layer;
                RenderingLayers = renderer.renderingLayerMask;
            }

            public bool Equals(PartKey other) =>
                Mesh == other.Mesh && Material == other.Material && Submesh == other.Submesh && Shadows == other.Shadows &&
                ReceiveShadows == other.ReceiveShadows && Layer == other.Layer && RenderingLayers == other.RenderingLayers;

            public override bool Equals(object obj) => obj is PartKey other && Equals(other);

            public override int GetHashCode() =>
                HashCode.Combine(Mesh, Material, Submesh, (int)Shadows, ReceiveShadows, Layer, RenderingLayers);
        }

        // One drawn piece of a grave, relative to the grave's root.
        private struct Part
        {
            public int Key;
            public Matrix4x4 Local;
            public bool OnMarker;
            public Bounds MeshBounds;
        }

        private struct TemplatePiece
        {
            public Renderer Renderer;
            public MeshFilter Filter;
            public Transform Transform;
            public bool OnMarker;
        }

        private sealed class Block
        {
            public Bounds Bounds;
            public readonly List<int> Cells = new();
            public List<Matrix4x4>[] Batches = Array.Empty<List<Matrix4x4>>();
            public bool Dirty = true;
        }

        private readonly GraveField m_Field;
        private readonly CemeteryLayout m_Layout;
        private readonly Grave[] m_Prefabs;
        private readonly Settings m_Settings;
        private readonly Transform m_Root;
        private readonly GameObject m_TemplateHolder;
        private readonly Grave[] m_Templates;
        private readonly List<TemplatePiece>[] m_Pieces;
        private readonly List<Part>[] m_RestParts;
        private readonly List<Part> m_Scratch = new();

        private readonly List<PartKey> m_Keys = new();
        private readonly List<RenderParams> m_Params = new();
        private readonly Dictionary<PartKey, int> m_KeyIndex = new();
        private readonly List<Material> m_OwnedMaterials = new();

        private readonly Vector2 m_Origin;
        private readonly int m_Cols;
        private readonly List<int>[] m_CellGraves;
        private readonly bool[] m_Near;
        private readonly int[] m_Seen;
        private readonly Block[] m_Blocks;
        private readonly int[] m_BlockOfCell;
        private readonly List<int> m_NearCells = new();
        private readonly List<(int Cell, float Distance)> m_Candidates = new();
        private int m_Stamp;
        private bool m_Filled;

        private readonly Grave[] m_Objects;
        private readonly Stack<Grave>[] m_Pools;

        /// <summary>Graves built as objects right now.</summary>
        public int BuiltCount { get; private set; }

        /// <summary>Grave objects made so far (built and pooled).</summary>
        public int CreatedCount { get; private set; }

        /// <summary>Graves drawn with instancing in the last frame, and the draw calls it took.</summary>
        public int DrawnCount { get; private set; }
        public int DrawCalls { get; private set; }

        public int NearCellCount => m_NearCells.Count;

        public GraveStreamer(GraveField field, CemeteryLayout layout, Grave[] prefabs, Transform parent, Settings settings)
        {
            m_Field = field;
            m_Layout = layout;
            m_Prefabs = prefabs;
            m_Settings = settings;
            m_Settings.KeepRadius = Mathf.Max(settings.KeepRadius, settings.BuildRadius + settings.CellSize * 0.5f);

            m_Root = new GameObject("Graves").transform;
            m_Root.SetParent(parent, false);

            // Inactive copies of each prefab, posed to read where each piece sits for any dig depth and lean.
            m_TemplateHolder = new GameObject("Grave templates");
            m_TemplateHolder.SetActive(false);
            m_TemplateHolder.transform.SetParent(parent, false);
            m_Templates = new Grave[prefabs.Length];
            m_Pieces = new List<TemplatePiece>[prefabs.Length];
            m_RestParts = new List<Part>[prefabs.Length];
            for (var v = 0; v < prefabs.Length; v++)
            {
                var template = Object.Instantiate(prefabs[v], m_TemplateHolder.transform, false);
                template.name = prefabs[v].name + " (template)";
                template.SetLoot(GraveLoot.Unknown, false);
                m_Templates[v] = template;
                m_Pieces[v] = new List<TemplatePiece>();
                foreach (var renderer in template.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer == template.Pit || !renderer.TryGetComponent<MeshFilter>(out var filter))
                    {
                        continue;
                    }
                    m_Pieces[v].Add(new TemplatePiece
                    {
                        Renderer = renderer,
                        Filter = filter,
                        Transform = renderer.transform,
                        OnMarker = template.Marker != null && renderer.transform.IsChildOf(template.Marker),
                    });
                }
                m_RestParts[v] = new List<Part>();
                Gather(v, 0f, Vector3.zero, m_RestParts[v]);
            }

            // Cells and blocks.
            var size = layout.Settings.Size;
            m_Origin = new Vector2(-size * 0.5f, -size * 0.5f);
            m_Cols = Mathf.Max(1, Mathf.CeilToInt(size / settings.CellSize));
            var cellCount = m_Cols * m_Cols;
            m_CellGraves = new List<int>[cellCount];
            m_Near = new bool[cellCount];
            m_Seen = new int[cellCount];
            m_BlockOfCell = new int[cellCount];
            var blockCols = Mathf.CeilToInt(m_Cols / (float)settings.BlockCells);
            m_Blocks = new Block[blockCols * blockCols];
            var blockSide = settings.BlockCells * settings.CellSize;
            for (var bz = 0; bz < blockCols; bz++)
            {
                for (var bx = 0; bx < blockCols; bx++)
                {
                    var min = m_Origin + new Vector2(bx, bz) * blockSide;
                    m_Blocks[bz * blockCols + bx] = new Block
                    {
                        Bounds = new Bounds(new Vector3(min.x + blockSide * 0.5f, 2f, min.y + blockSide * 0.5f),
                            new Vector3(blockSide + 4f, 7f, blockSide + 4f)),
                    };
                }
            }
            for (var cz = 0; cz < m_Cols; cz++)
            {
                for (var cx = 0; cx < m_Cols; cx++)
                {
                    m_BlockOfCell[cz * m_Cols + cx] = cz / settings.BlockCells * blockCols + cx / settings.BlockCells;
                }
            }

            var graves = layout.Graves;
            m_Objects = new Grave[graves.Count];
            for (var id = 0; id < graves.Count; id++)
            {
                var cell = CellOf(graves[id].Position);
                if (m_CellGraves[cell] == null)
                {
                    m_CellGraves[cell] = new List<int>();
                    m_Blocks[m_BlockOfCell[cell]].Cells.Add(cell);
                }
                m_CellGraves[cell].Add(id);
            }

            m_Pools = new Stack<Grave>[prefabs.Length];
            for (var v = 0; v < prefabs.Length; v++)
            {
                m_Pools[v] = new Stack<Grave>();
            }
        }

        /// <summary>The grave's object, if it's built right now.</summary>
        public bool TryGet(int id, out Grave grave)
        {
            grave = id >= 0 && id < m_Objects.Length ? m_Objects[id] : null;
            return grave != null;
        }

        /// <summary>A grave's state changed: redraws it from afar (the field updates a built object itself).</summary>
        public void MarkChanged(int id)
        {
            if (id >= 0 && id < m_Objects.Length)
            {
                m_Blocks[m_BlockOfCell[CellOf(m_Layout.Graves[id].Position)]].Dirty = true;
            }
        }

        public void MarkAllChanged()
        {
            foreach (var block in m_Blocks)
            {
                block.Dirty = true;
            }
        }

        /// <summary>Builds graves near the observers and pools those no longer near any. Call once a frame.</summary>
        public void Stream(List<Vector3> observers)
        {
            for (var i = m_NearCells.Count - 1; i >= 0; i--)
            {
                var cell = m_NearCells[i];
                if (!AnyWithin(cell, observers, m_Settings.KeepRadius))
                {
                    Release(cell);
                    m_NearCells[i] = m_NearCells[^1];
                    m_NearCells.RemoveAt(m_NearCells.Count - 1);
                }
            }

            m_Stamp++;
            m_Candidates.Clear();
            var radius = m_Settings.BuildRadius;
            foreach (var observer in observers)
            {
                var min = CellCoords(new Vector2(observer.x - radius, observer.z - radius));
                var max = CellCoords(new Vector2(observer.x + radius, observer.z + radius));
                for (var cz = min.y; cz <= max.y; cz++)
                {
                    for (var cx = min.x; cx <= max.x; cx++)
                    {
                        var cell = cz * m_Cols + cx;
                        if (m_Near[cell] || m_CellGraves[cell] == null || m_Seen[cell] == m_Stamp)
                        {
                            continue;
                        }
                        var distance = DistanceToCell(cell, observer);
                        if (distance <= radius)
                        {
                            m_Seen[cell] = m_Stamp;
                            m_Candidates.Add((cell, distance));
                        }
                    }
                }
            }
            if (m_Candidates.Count == 0)
            {
                m_Filled = true;
                return;
            }
            m_Candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            // The first fill after a build happens at once (behind the loading moment); after that, a few a frame.
            var budget = m_Filled ? m_Settings.CellsPerFrame : int.MaxValue;
            for (var i = 0; i < m_Candidates.Count && i < budget; i++)
            {
                Acquire(m_Candidates[i].Cell);
            }
            m_Filled = true;
        }

        /// <summary>Draws every grave that isn't built. Call once a frame.</summary>
        public void Draw()
        {
            var drawn = 0;
            var calls = 0;
            foreach (var block in m_Blocks)
            {
                if (block.Cells.Count == 0)
                {
                    continue;
                }
                if (block.Dirty)
                {
                    Rebuild(block);
                }
                for (var k = 0; k < block.Batches.Length; k++)
                {
                    var matrices = block.Batches[k];
                    if (matrices == null || matrices.Count == 0)
                    {
                        continue;
                    }
                    var key = m_Keys[k];
                    var renderParams = m_Params[k];
                    renderParams.worldBounds = block.Bounds;
                    for (var start = 0; start < matrices.Count; start += k_MaxPerDraw)
                    {
                        var count = Mathf.Min(k_MaxPerDraw, matrices.Count - start);
                        Graphics.RenderMeshInstanced(renderParams, key.Mesh, key.Submesh, matrices, count, start);
                        calls++;
                    }
                    if (key.Submesh == 0)
                    {
                        drawn += matrices.Count;
                    }
                }
            }
            DrawnCount = drawn;
            DrawCalls = calls;
        }

        /// <summary>
        /// A box per grave marker (headstone, cross, stake), from the layout rather than objects, so the NavMesh
        /// keeps the Groundskeeper off every marker whether or not it's built. Mounds are walked over.
        /// </summary>
        public void CollectMarkerObstacles(List<NavMeshBuildSource> into, int area)
        {
            var graves = m_Layout.Graves;
            for (var id = 0; id < graves.Count; id++)
            {
                var root = RootMatrix(id);
                foreach (var part in PartsFor(id))
                {
                    if (!part.OnMarker || m_Keys[part.Key].Submesh != 0)
                    {
                        continue;
                    }
                    var world = root * part.Local;
                    into.Add(new NavMeshBuildSource
                    {
                        shape = NavMeshBuildSourceShape.Box,
                        transform = Matrix4x4.TRS(world.MultiplyPoint3x4(part.MeshBounds.center), world.rotation, Vector3.one),
                        size = Vector3.Scale(part.MeshBounds.size, world.lossyScale),
                        area = area,
                    });
                }
            }
        }

        public void Dispose()
        {
            if (m_Root != null)
            {
                Object.Destroy(m_Root.gameObject);
            }
            if (m_TemplateHolder != null)
            {
                Object.Destroy(m_TemplateHolder);
            }
            foreach (var material in m_OwnedMaterials)
            {
                Object.Destroy(material);
            }
            m_OwnedMaterials.Clear();
        }

        private void Acquire(int cell)
        {
            m_Near[cell] = true;
            m_NearCells.Add(cell);
            var graves = m_Layout.Graves;
            foreach (var id in m_CellGraves[cell])
            {
                var spot = graves[id];
                var variant = Mathf.Min(spot.Variant, m_Prefabs.Length - 1);
                var pool = m_Pools[variant];
                Grave grave;
                if (pool.Count > 0)
                {
                    grave = pool.Pop();
                    grave.gameObject.SetActive(true);
                }
                else
                {
                    grave = Object.Instantiate(m_Prefabs[variant], m_Root);
                    grave.name = m_Prefabs[variant].name;
                    CreatedCount++;
                }
                grave.Place(id, spot.Position, spot.Yaw, spot.Leans ? spot.Lean : Vector3.zero);
                m_Field.ApplyVisuals(grave);
                m_Objects[id] = grave;
                BuiltCount++;
            }
            m_Blocks[m_BlockOfCell[cell]].Dirty = true;
        }

        private void Release(int cell)
        {
            m_Near[cell] = false;
            var graves = m_Layout.Graves;
            foreach (var id in m_CellGraves[cell])
            {
                var grave = m_Objects[id];
                if (grave == null)
                {
                    continue;
                }
                m_Objects[id] = null;
                BuiltCount--;
                grave.gameObject.SetActive(false);
                m_Pools[Mathf.Min(graves[id].Variant, m_Prefabs.Length - 1)].Push(grave);
            }
            m_Blocks[m_BlockOfCell[cell]].Dirty = true;
        }

        private void Rebuild(Block block)
        {
            block.Dirty = false;
            foreach (var batch in block.Batches)
            {
                batch?.Clear();
            }
            foreach (var cell in block.Cells)
            {
                if (m_Near[cell])
                {
                    continue;
                }
                foreach (var id in m_CellGraves[cell])
                {
                    var root = RootMatrix(id);
                    foreach (var part in PartsFor(id))
                    {
                        if (part.Key >= block.Batches.Length)
                        {
                            Array.Resize(ref block.Batches, m_Keys.Count);
                        }
                        (block.Batches[part.Key] ??= new List<Matrix4x4>()).Add(root * part.Local);
                    }
                }
            }
        }

        private Matrix4x4 RootMatrix(int id)
        {
            var spot = m_Layout.Graves[id];
            return Matrix4x4.TRS(spot.Position, Quaternion.Euler(0f, spot.Yaw, 0f), Vector3.one);
        }

        // Most graves are undug and upright, so they share their variant's resting pose.
        private List<Part> PartsFor(int id)
        {
            var spot = m_Layout.Graves[id];
            var variant = Mathf.Min(spot.Variant, m_Prefabs.Length - 1);
            var progress = m_Field.GetDigProgress(id);
            if (progress <= 0f && !spot.Leans)
            {
                return m_RestParts[variant];
            }
            m_Scratch.Clear();
            Gather(variant, progress, spot.Leans ? spot.Lean : Vector3.zero, m_Scratch);
            return m_Scratch;
        }

        private void Gather(int variant, float progress, Vector3 lean, List<Part> into)
        {
            var template = m_Templates[variant];
            template.SetDigProgress(progress);
            template.SetLean(lean);
            var toRoot = template.transform.worldToLocalMatrix;
            foreach (var piece in m_Pieces[variant])
            {
                var mesh = piece.Filter.sharedMesh;
                if (mesh == null || !piece.Renderer.enabled || !ActiveBelow(piece.Transform, template.transform))
                {
                    continue;
                }
                var local = toRoot * piece.Transform.localToWorldMatrix;
                var materials = piece.Renderer.sharedMaterials;
                var submeshes = Mathf.Min(mesh.subMeshCount, materials.Length);
                for (var s = 0; s < submeshes; s++)
                {
                    if (materials[s] == null)
                    {
                        continue;
                    }
                    into.Add(new Part
                    {
                        Key = KeyFor(new PartKey(mesh, materials[s], s, piece.Renderer)),
                        Local = local,
                        OnMarker = piece.OnMarker,
                        MeshBounds = mesh.bounds,
                    });
                }
            }
        }

        private static bool ActiveBelow(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
            {
                if (!t.gameObject.activeSelf)
                {
                    return false;
                }
            }
            return true;
        }

        private int KeyFor(PartKey key)
        {
            if (m_KeyIndex.TryGetValue(key, out var index))
            {
                return index;
            }
            var material = key.Material;
            if (!material.enableInstancing)
            {
                // Instanced drawing needs it; a copy keeps the project's material untouched.
                material = new Material(material) { name = material.name + " (instanced)", enableInstancing = true };
                m_OwnedMaterials.Add(material);
            }
            index = m_Keys.Count;
            m_Keys.Add(key);
            m_Params.Add(new RenderParams(material)
            {
                shadowCastingMode = key.Shadows,
                receiveShadows = key.ReceiveShadows,
                layer = key.Layer,
                renderingLayerMask = key.RenderingLayers,
            });
            m_KeyIndex.Add(key, index);
            return index;
        }

        private int CellOf(Vector3 position)
        {
            var c = CellCoords(new Vector2(position.x, position.z));
            return c.y * m_Cols + c.x;
        }

        private Vector2Int CellCoords(Vector2 p)
        {
            var x = Mathf.Clamp(Mathf.FloorToInt((p.x - m_Origin.x) / m_Settings.CellSize), 0, m_Cols - 1);
            var z = Mathf.Clamp(Mathf.FloorToInt((p.y - m_Origin.y) / m_Settings.CellSize), 0, m_Cols - 1);
            return new Vector2Int(x, z);
        }

        private float DistanceToCell(int cell, Vector3 point)
        {
            var size = m_Settings.CellSize;
            var minX = m_Origin.x + cell % m_Cols * size;
            var minZ = m_Origin.y + cell / m_Cols * size;
            var dx = Mathf.Max(0f, Mathf.Max(minX - point.x, point.x - (minX + size)));
            var dz = Mathf.Max(0f, Mathf.Max(minZ - point.z, point.z - (minZ + size)));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private bool AnyWithin(int cell, List<Vector3> observers, float radius)
        {
            foreach (var observer in observers)
            {
                if (DistanceToCell(cell, observer) <= radius)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
