using System;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The map pinned up in the shed (Milestone 2 task 12), so a massive graveyard is readable: districts,
    /// paths, landmarks, the safe buildings, and every grave the team has dug (and the radar's empty stakes).
    /// Everything on it comes from the seeded layout and the synced grave states, so each machine draws its own.
    /// Interact on the board raises <see cref="MapRequested"/>; the game overlay shows it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ShedMap : MonoBehaviour, IInteractable
    {
        [SerializeField] private GraveField m_Field;
        [SerializeField] private Finders m_Finders;
        [SerializeField] private Material m_BoardMaterial;
        [SerializeField] private Material m_PaperMaterial;
        [Tooltip("Pixels along each side of the map texture.")]
        [SerializeField, Range(128, 1024)] private int m_Resolution = 512;
        [Tooltip("Furthest a player can stand to read it.")]
        [SerializeField, Min(0.5f)] private float m_Reach = 4f;

        [Header("Colours")]
        [SerializeField] private Color m_Outside = new(0.05f, 0.05f, 0.06f);
        [SerializeField] private Color m_Woods = new(0.17f, 0.25f, 0.15f);
        [SerializeField] private Color m_Rich = new(0.27f, 0.29f, 0.34f);
        [SerializeField] private Color m_Trenches = new(0.36f, 0.27f, 0.18f);
        [SerializeField] private Color m_Path = new(0.55f, 0.5f, 0.4f);
        [SerializeField] private Color m_Dug = new(0.98f, 0.82f, 0.42f);
        [SerializeField] private Color m_MarkedEmpty = new(0.85f, 0.2f, 0.15f);

        private Texture2D m_Texture;
        private Color32[] m_Base;
        private bool m_Dirty;
        private int m_Seed = int.MinValue;
        private MeshRenderer m_Paper;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => MapRequested = null;

        /// <summary>The local player opened the map.</summary>
        public static event Action<ShedMap> MapRequested;

        public GraveField Field => m_Field;

        public Color WoodsColour => m_Woods;
        public Color RichColour => m_Rich;
        public Color TrenchesColour => m_Trenches;
        public Color DugColour => m_Dug;
        public Color MarkedEmptyColour => m_MarkedEmpty;

        /// <summary>The map picture (null until the graveyard is built). Call <see cref="Refresh"/> while it's shown.</summary>
        public Texture2D Texture
        {
            get
            {
                EnsureTexture();
                return m_Texture;
            }
        }

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = m_Field != null && m_Field.IsBuilt;
            return available ? "Read the map" : "The map (the graveyard isn't laid out yet)";
        }

        public void Interact(PlayerController player)
        {
            if (m_Field != null && m_Field.IsBuilt)
            {
                MapRequested?.Invoke(this);
            }
        }

        public bool InReach(Vector3 position, float slack = 0f)
        {
            var offset = position - transform.position;
            offset.y = 0f;
            return offset.magnitude <= m_Reach + slack;
        }

        /// <summary>Where a world position falls on the map, 0..1 from the top-left corner.</summary>
        public Vector2 ToMap(Vector3 world)
        {
            var bounds = m_Field != null && m_Field.Layout != null ? m_Field.Layout.Bounds : new Bounds(Vector3.zero, Vector3.one);
            var x = Mathf.InverseLerp(bounds.min.x, bounds.max.x, world.x);
            var z = Mathf.InverseLerp(bounds.min.z, bounds.max.z, world.z);
            return new Vector2(x, 1f - z);
        }

        private void Awake()
        {
            // The board on the wall: a dark frame and a paper face; players aim at the frame's collider.
            var frame = GameObject.CreatePrimitive(PrimitiveType.Cube);
            frame.name = "Map board";
            frame.transform.SetParent(transform, false);
            frame.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            frame.transform.localScale = new Vector3(1.5f, 1.2f, 0.06f);
            if (m_BoardMaterial != null)
            {
                frame.GetComponent<MeshRenderer>().sharedMaterial = m_BoardMaterial;
            }
            var paper = GameObject.CreatePrimitive(PrimitiveType.Quad);
            paper.name = "Map paper";
            Destroy(paper.GetComponent<Collider>());
            paper.transform.SetParent(transform, false);
            paper.transform.localPosition = new Vector3(0f, 1.6f, 0.035f);
            paper.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            paper.transform.localScale = new Vector3(1.3f, 1.0f, 1f);
            m_Paper = paper.GetComponent<MeshRenderer>();
            if (m_PaperMaterial != null)
            {
                m_Paper.sharedMaterial = m_PaperMaterial;
            }
        }

        private void OnEnable()
        {
            if (m_Field != null)
            {
                m_Field.GraveChanged += OnGraveChanged;
                m_Field.Built += OnBuilt;
            }
            if (m_Finders != null)
            {
                m_Finders.MarksChanged += MarkDirty;
            }
        }

        // Draw it on the board as soon as the graveyard exists.
        private void OnBuilt() => EnsureTexture();

        private void Update()
        {
            // The board in the shed shows the same picture; redraw it now and then if graves opened.
            if (m_Dirty && m_Texture != null && Time.frameCount % 30 == 0)
            {
                Refresh();
            }
        }

        private void OnDisable()
        {
            if (m_Field != null)
            {
                m_Field.GraveChanged -= OnGraveChanged;
                m_Field.Built -= OnBuilt;
            }
            if (m_Finders != null)
            {
                m_Finders.MarksChanged -= MarkDirty;
            }
        }

        private void OnDestroy()
        {
            if (m_Texture != null)
            {
                Destroy(m_Texture);
            }
        }

        private void OnGraveChanged(int graveId) => m_Dirty = true;

        /// <summary>Redraws dug graves and radar stakes if anything changed; cheap when nothing did.</summary>
        public void Refresh(bool force = false)
        {
            EnsureTexture();
            if (m_Texture == null || (!m_Dirty && !force))
            {
                return;
            }
            m_Dirty = false;
            var pixels = (Color32[])m_Base.Clone();
            var dug = (Color32)m_Dug;
            var marked = (Color32)m_MarkedEmpty;
            for (var i = 0; i < m_Field.GraveCount; i++)
            {
                if (m_Field.IsOpen(i))
                {
                    Dot(pixels, m_Field.GetPosition(i), dug, 1);
                }
                else if (m_Finders != null && m_Finders.IsMarkedEmpty(i))
                {
                    Dot(pixels, m_Field.GetPosition(i), marked, 1);
                }
            }
            m_Texture.SetPixels32(pixels);
            m_Texture.Apply(false);
        }

        /// <summary>Marks the picture for a redraw (the radar staked graves, say).</summary>
        public void MarkDirty() => m_Dirty = true;

        private void EnsureTexture()
        {
            if (m_Field == null || !m_Field.IsBuilt || m_Field.Layout == null)
            {
                return;
            }
            if (m_Texture != null && m_Seed == m_Field.Seed)
            {
                return;
            }
            m_Seed = m_Field.Seed;
            var size = m_Resolution;
            if (m_Texture == null)
            {
                m_Texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Shed map", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            }
            var layout = m_Field.Layout;
            var bounds = layout.Bounds;
            var half = layout.HalfSize;
            m_Base = new Color32[size * size];
            // Ground: district or path, dark outside the fence. Row 0 of the texture is the bottom (south).
            for (var y = 0; y < size; y++)
            {
                var z = Mathf.Lerp(bounds.min.z, bounds.max.z, (y + 0.5f) / size);
                for (var x = 0; x < size; x++)
                {
                    var wx = Mathf.Lerp(bounds.min.x, bounds.max.x, (x + 0.5f) / size);
                    var p = new Vector3(wx, 0f, z);
                    Color c;
                    if (Mathf.Abs(wx) > half * 0.97f || Mathf.Abs(z) > half * 0.97f)
                    {
                        c = m_Outside;
                    }
                    else if (layout.OnPath(p))
                    {
                        c = m_Path;
                    }
                    else
                    {
                        c = DistrictColour(layout.DistrictAt(p));
                    }
                    m_Base[y * size + x] = c;
                }
            }
            // Every grave, faintly, so the rows show.
            for (var i = 0; i < m_Field.GraveCount; i++)
            {
                var ground = DistrictColour(m_Field.GetDistrict(i));
                Dot(m_Base, m_Field.GetPosition(i), Color.Lerp(ground, Color.black, 0.45f), 0);
            }
            if (m_Paper != null)
            {
                // Its own copy, so the shared material keeps no runtime texture.
                var material = m_Paper.material;
                material.mainTexture = m_Texture;
                if (material.HasProperty("_BaseMap"))
                {
                    material.SetTexture("_BaseMap", m_Texture);
                }
            }
            m_Dirty = true;
            Refresh();
        }

        private Color DistrictColour(District district) => district switch
        {
            District.RichRow => m_Rich,
            District.MassTrenches => m_Trenches,
            _ => m_Woods,
        };

        private void Dot(Color32[] pixels, Vector3 world, Color32 colour, int radius)
        {
            var size = m_Resolution;
            var uv = ToMap(world);
            var cx = Mathf.Clamp(Mathf.FloorToInt(uv.x * size), 0, size - 1);
            var cy = Mathf.Clamp(Mathf.FloorToInt((1f - uv.y) * size), 0, size - 1);
            for (var y = cy - radius; y <= cy + radius; y++)
            {
                for (var x = cx - radius; x <= cx + radius; x++)
                {
                    if (x >= 0 && y >= 0 && x < size && y < size)
                    {
                        pixels[y * size + x] = colour;
                    }
                }
            }
        }
    }
}
