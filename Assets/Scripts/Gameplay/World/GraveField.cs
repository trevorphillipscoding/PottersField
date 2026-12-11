using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Lays out one district of graves from a seed. The host picks the seed; it reaches every player through a
    /// NetworkVariable (late joiners included), and each machine builds the same field locally, so no grave is
    /// sent over the network. Graves are rows of plots grouped into sections, split by aisles, with gaps, leaning
    /// markers and a mix of headstones, crosses and stakes.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GraveField : NetworkBehaviour
    {
        [Serializable]
        private struct Variant
        {
            public Grave Prefab;
            [Min(0f)] public float Weight;
        }

        [Serializable]
        private struct Clearing
        {
            [Tooltip("World position kept free of graves (the spawn area, a structure).")]
            public Vector3 Center;
            [Min(0f)] public float Radius;
        }

        [Header("Seed")]
        [Tooltip("0 picks a new seed every run. Set a number to get the same graveyard every time while testing.")]
        [SerializeField] private int m_FixedSeed;

        [Header("Graves")]
        [SerializeField] private Variant[] m_Variants;

        [Header("Layout (local space; rows run along X, head ends face +Z)")]
        [SerializeField] private Vector2 m_Size = new(44f, 30f);
        [SerializeField, Min(0.5f)] private float m_ColumnSpacing = 1.8f;
        [SerializeField, Min(0.5f)] private float m_RowSpacing = 3.2f;
        [Tooltip("Graves per section, side by side, before an aisle.")]
        [SerializeField, Min(1)] private int m_SectionColumns = 6;
        [SerializeField, Min(0f)] private float m_AisleWidth = 2.4f;

        [Header("Disorder")]
        [Tooltip("Chance that a plot in a row is left empty.")]
        [SerializeField, Range(0f, 1f)] private float m_GapChance = 0.14f;
        [Tooltip("Chance that a whole row of a section is missing.")]
        [SerializeField, Range(0f, 1f)] private float m_MissingRowChance = 0.06f;
        [Tooltip("How far a section's row can slide sideways, in plots.")]
        [SerializeField, Range(0f, 0.5f)] private float m_RowShift = 0.35f;
        [SerializeField, Min(0f)] private float m_PositionJitter = 0.18f;
        [SerializeField, Range(0f, 30f)] private float m_YawJitter = 7f;
        [SerializeField, Range(0f, 1f)] private float m_LeanChance = 0.35f;
        [SerializeField, Range(0f, 30f)] private float m_MaxLean = 11f;

        [Header("Keep clear")]
        [SerializeField] private Clearing[] m_Clearings;

        private readonly NetworkVariable<int> m_Seed = new();
        private readonly List<Grave> m_Graves = new();
        private Transform m_Root;
        private int m_BuiltSeed;

        /// <summary>The run's seed, or 0 before the host has picked one.</summary>
        public int Seed => m_Seed.Value;

        /// <summary>Every grave, indexed by <see cref="Grave.Id"/>. Empty until the field is built.</summary>
        public IReadOnlyList<Grave> Graves => m_Graves;

        public bool IsBuilt => m_BuiltSeed != 0;

        /// <summary>Raised on every machine once the field has been built (or rebuilt for a new seed).</summary>
        public event Action Built;

        public override void OnNetworkSpawn()
        {
            if (IsServer && m_Seed.Value == 0)
            {
                m_Seed.Value = m_FixedSeed != 0 ? m_FixedSeed : PickSeed();
            }
            m_Seed.OnValueChanged += OnSeedChanged;
            Build(m_Seed.Value);
        }

        public override void OnNetworkDespawn()
        {
            m_Seed.OnValueChanged -= OnSeedChanged;
        }

        private void OnSeedChanged(int previous, int current) => Build(current);

        private static int PickSeed()
        {
            // Any non-zero int. Drawn from the OS so two runs started together still differ.
            var bytes = Guid.NewGuid().ToByteArray();
            var seed = BitConverter.ToInt32(bytes, 0) & int.MaxValue;
            return seed == 0 ? 1 : seed;
        }

        private void Build(int seed)
        {
            if (seed == 0 || seed == m_BuiltSeed)
            {
                return;
            }

            Clear();
            m_Root = new GameObject("Graves").transform;
            m_Root.SetParent(transform, false);

            var totalWeight = 0f;
            foreach (var variant in m_Variants)
            {
                if (variant.Prefab != null)
                {
                    totalWeight += variant.Weight;
                }
            }
            if (totalWeight <= 0f)
            {
                Debug.LogWarning("[GraveField] No grave variants with weight; nothing built.", this);
                return;
            }

            var rng = new SeededRandom(seed);
            var sectionWidth = m_SectionColumns * m_ColumnSpacing;
            var sections = Mathf.Max(1, Mathf.FloorToInt((m_Size.x + m_AisleWidth) / (sectionWidth + m_AisleWidth)));
            var rows = Mathf.Max(1, Mathf.FloorToInt(m_Size.y / m_RowSpacing));
            var usedWidth = sections * sectionWidth + (sections - 1) * m_AisleWidth;
            var startX = -usedWidth * 0.5f;
            var startZ = -rows * m_RowSpacing * 0.5f;

            for (var row = 0; row < rows; row++)
            {
                var z = startZ + (row + 0.5f) * m_RowSpacing;
                for (var section = 0; section < sections; section++)
                {
                    var sectionX = startX + section * (sectionWidth + m_AisleWidth);
                    // Rolled for every section-row, used or not, so the stream stays in step everywhere.
                    var shift = rng.Range(-m_RowShift, m_RowShift) * m_ColumnSpacing;
                    var rowMissing = rng.Chance(m_MissingRowChance);

                    for (var column = 0; column < m_SectionColumns; column++)
                    {
                        var x = sectionX + (column + 0.5f) * m_ColumnSpacing + shift;
                        var offset = new Vector3(rng.Range(-1f, 1f), 0f, rng.Range(-1f, 1f)) * m_PositionJitter;
                        var yaw = rng.Range(-m_YawJitter, m_YawJitter);
                        var leans = rng.Chance(m_LeanChance);
                        var lean = new Vector3(rng.Range(-m_MaxLean, m_MaxLean), 0f, rng.Range(-m_MaxLean, m_MaxLean) * 0.5f);
                        var gap = rng.Chance(m_GapChance);
                        var pick = rng.Value * totalWeight;

                        if (rowMissing || gap)
                        {
                            continue;
                        }

                        var position = transform.TransformPoint(new Vector3(x, 0f, z) + offset);
                        if (InClearing(position))
                        {
                            continue;
                        }

                        var prefab = PickVariant(pick);
                        var rotation = transform.rotation * Quaternion.Euler(0f, yaw, 0f);
                        var grave = Instantiate(prefab, position, rotation, m_Root);
                        grave.name = $"Grave_{m_Graves.Count:000}";
                        grave.Init(m_Graves.Count);
                        if (leans && grave.Marker != null)
                        {
                            grave.Marker.localRotation = Quaternion.Euler(lean) * grave.Marker.localRotation;
                        }
                        m_Graves.Add(grave);
                    }
                }
            }

            m_BuiltSeed = seed;
            Built?.Invoke();
        }

        private Grave PickVariant(float pick)
        {
            Grave last = null;
            foreach (var variant in m_Variants)
            {
                if (variant.Prefab == null)
                {
                    continue;
                }
                last = variant.Prefab;
                if (pick < variant.Weight)
                {
                    return variant.Prefab;
                }
                pick -= variant.Weight;
            }
            return last;
        }

        private bool InClearing(Vector3 position)
        {
            foreach (var clearing in m_Clearings)
            {
                var d = new Vector2(position.x - clearing.Center.x, position.z - clearing.Center.z);
                if (d.sqrMagnitude < clearing.Radius * clearing.Radius)
                {
                    return true;
                }
            }
            return false;
        }

        private void Clear()
        {
            m_Graves.Clear();
            m_BuiltSeed = 0;
            if (m_Root != null)
            {
                Destroy(m_Root.gameObject);
                m_Root = null;
            }
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.79f, 0.6f, 0.24f, 0.8f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(m_Size.x, 0.1f, m_Size.y));
            Gizmos.matrix = Matrix4x4.identity;
            if (m_Clearings == null)
            {
                return;
            }
            Gizmos.color = new Color(0.71f, 0.33f, 0.25f, 0.8f);
            foreach (var clearing in m_Clearings)
            {
                Gizmos.DrawWireSphere(clearing.Center, clearing.Radius);
            }
        }
    }
}
