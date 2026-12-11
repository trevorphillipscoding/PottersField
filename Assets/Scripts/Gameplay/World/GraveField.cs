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
    /// It also owns each grave's state (<see cref="GraveState"/>: depth dug, then what it held once open) as one
    /// synced list indexed by grave id, written only by the host. Players ask the host to strike through
    /// <see cref="Digger"/> and to take loot through <see cref="PlayerLoot"/>. Contents are rolled by the host
    /// only when a grave opens, from the run seed, so clients can't know them early and a save needs only the seed.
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

        [Header("Digging")]
        [Tooltip("Depth to open a grave, in shovel work. Each strike digs the team's shovel power (TeamBank): 3 with the starting shovel, so 10 strikes.")]
        [SerializeField, Range(1, 255)] private int m_DepthToOpen = 30;
        [Tooltip("World-space particle system, emitted at a grave on each strike.")]
        [SerializeField] private ParticleSystem m_DirtSpray;
        [SerializeField, Min(1)] private int m_SprayCount = 14;
        [SerializeField, Range(0f, 1f)] private float m_ThunkVolume = 0.8f;

        [Header("Contents (one district for now; tune in playtests)")]
        [SerializeField, Min(0f)] private float m_EmptyWeight = 35f;
        [SerializeField, Min(0f)] private float m_ValuablesWeight = 40f;
        [SerializeField, Min(0f)] private float m_BonesWeight = 25f;
        [Tooltip("Total value of the valuables in one grave (inclusive).")]
        [SerializeField] private Vector2Int m_ValuablesValue = new(5, 30);
        [Tooltip("Bones in one grave (inclusive).")]
        [SerializeField] private Vector2Int m_BonesCount = new(1, 4);

        private readonly NetworkVariable<int> m_Seed = new();
        private NetworkList<GraveState> m_States;
        private AudioClip m_Thunk;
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

        public int DepthToOpen => m_DepthToOpen;

        /// <summary>Raised on every machine when a grave's state changes (grave id).</summary>
        public event Action<int> GraveChanged;

        /// <summary>Host only: a strike landed (grave id, striking client). Noise hooks in here.</summary>
        public event Action<int, ulong> Struck;

        /// <summary>Host only: a grave was dug open (grave id, client who landed the last strike).</summary>
        public event Action<int, ulong> Opened;

        private void Awake()
        {
            // NetworkList must be created in Awake, not at declaration.
            m_States = new NetworkList<GraveState>();
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer && m_Seed.Value == 0)
            {
                m_Seed.Value = m_FixedSeed != 0 ? m_FixedSeed : PickSeed();
            }
            m_Seed.OnValueChanged += OnSeedChanged;
            m_States.OnListChanged += OnStatesChanged;
            Build(m_Seed.Value);
        }

        public override void OnNetworkDespawn()
        {
            m_Seed.OnValueChanged -= OnSeedChanged;
            m_States.OnListChanged -= OnStatesChanged;
        }

        public override void OnDestroy()
        {
            if (m_Thunk != null)
            {
                Destroy(m_Thunk);
            }
            base.OnDestroy();
        }

        private void OnSeedChanged(int previous, int current) => Build(current);

        public GraveState GetState(int graveId) =>
            graveId >= 0 && graveId < m_States.Count ? m_States[graveId] : default;

        public bool IsOpen(int graveId) => GetState(graveId).Depth >= m_DepthToOpen;

        /// <summary>
        /// Host only. Lands one strike of <paramref name="power"/> depth on a grave if the striker is close enough
        /// and it isn't open yet, then plays the strike for everyone but the striker (who already played it locally).
        /// </summary>
        internal bool TryStrike(int graveId, ulong strikerId, Vector3 strikerPosition, float maxDistance, int power)
        {
            if (!IsServer || !InReach(graveId, strikerPosition, maxDistance))
            {
                return false;
            }
            var state = m_States[graveId];
            if (state.Depth >= m_DepthToOpen)
            {
                return false;
            }

            state.Depth = (byte)Mathf.Min(m_DepthToOpen, state.Depth + Mathf.Max(1, power));
            var opened = state.Depth >= m_DepthToOpen;
            if (opened)
            {
                RollContents(graveId, ref state);
            }
            m_States[graveId] = state;
            StrikeEffectsRpc(graveId, strikerId, RpcTarget.Not(strikerId, RpcTargetUse.Temp));
            Struck?.Invoke(graveId, strikerId);
            if (opened)
            {
                Opened?.Invoke(graveId, strikerId);
            }
            return true;
        }

        /// <summary>
        /// Host only. Empties an open grave's loot for a player standing close enough. Returns what was taken.
        /// </summary>
        internal bool TryTake(int graveId, Vector3 takerPosition, float maxDistance, out GraveLoot loot, out int amount)
        {
            loot = GraveLoot.Unknown;
            amount = 0;
            if (!IsServer || !InReach(graveId, takerPosition, maxDistance))
            {
                return false;
            }
            var state = m_States[graveId];
            if (state.Depth < m_DepthToOpen || !state.HasLoot)
            {
                return false;
            }
            loot = state.Loot;
            amount = state.Amount;
            state.Amount = 0;
            m_States[graveId] = state;
            return true;
        }

        private bool InReach(int graveId, Vector3 position, float maxDistance)
        {
            if (graveId < 0 || graveId >= m_Graves.Count || graveId >= m_States.Count)
            {
                return false;
            }
            var offset = m_Graves[graveId].transform.position - position;
            offset.y = 0f;
            return offset.sqrMagnitude <= maxDistance * maxDistance;
        }

        // Its own stream per grave, from the run seed, so the order graves are opened in doesn't matter.
        private void RollContents(int graveId, ref GraveState state)
        {
            var rng = new SeededRandom(unchecked(Seed * 486187739 + graveId * 16777619 + 0x5BD1));
            var total = m_EmptyWeight + m_ValuablesWeight + m_BonesWeight;
            var pick = rng.Value * total;
            if (total <= 0f || pick < m_EmptyWeight)
            {
                state.Loot = GraveLoot.Empty;
                state.Amount = 0;
            }
            else if (pick < m_EmptyWeight + m_ValuablesWeight)
            {
                state.Loot = GraveLoot.Valuables;
                state.Amount = (byte)Mathf.Clamp(rng.Range(m_ValuablesValue.x, m_ValuablesValue.y + 1), 1, 255);
            }
            else
            {
                state.Loot = GraveLoot.Bones;
                state.Amount = (byte)Mathf.Clamp(rng.Range(m_BonesCount.x, m_BonesCount.y + 1), 1, 255);
            }
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void StrikeEffectsRpc(int graveId, ulong strikerId, RpcParams rpcParams = default)
        {
            PlayStrikeEffects(graveId);
            foreach (var digger in FindObjectsByType<Digger>(FindObjectsInactive.Exclude))
            {
                if (digger.IsSpawned && digger.OwnerClientId == strikerId)
                {
                    digger.PlaySwing();
                }
            }
        }

        /// <summary>Dirt spray and a thunk at a grave. Purely local; changes no state.</summary>
        public void PlayStrikeEffects(int graveId)
        {
            if (graveId < 0 || graveId >= m_Graves.Count)
            {
                return;
            }
            var position = m_Graves[graveId].transform.position + Vector3.up * 0.15f;
            if (m_DirtSpray != null)
            {
                m_DirtSpray.Emit(new ParticleSystem.EmitParams { position = position, applyShapeToPosition = true }, m_SprayCount);
            }
            if (m_Thunk == null)
            {
                m_Thunk = MakePlaceholderThunk();
            }
            AudioSource.PlayClipAtPoint(m_Thunk, position, m_ThunkVolume);
        }

        private void OnStatesChanged(NetworkListEvent<GraveState> change)
        {
            if (change.Type == NetworkListEvent<GraveState>.EventType.Value && change.Index < m_Graves.Count)
            {
                ApplyState(change.Index);
                return;
            }
            for (var i = 0; i < m_Graves.Count; i++)
            {
                ApplyState(i);
            }
        }

        private void ApplyState(int graveId)
        {
            var state = GetState(graveId);
            var grave = m_Graves[graveId];
            grave.SetDigProgress(state.Depth / (float)m_DepthToOpen);
            grave.SetLoot(state.Loot, state.HasLoot);
            GraveChanged?.Invoke(graveId);
        }

        // Placeholder until real audio: a low thud with a burst of grit, generated once.
        private static AudioClip MakePlaceholderThunk()
        {
            const int rate = 44100;
            var samples = new float[(int)(rate * 0.25f)];
            var rng = new SeededRandom(7);
            for (var i = 0; i < samples.Length; i++)
            {
                var t = i / (float)rate;
                var thud = Mathf.Sin(2f * Mathf.PI * 82f * t) * Mathf.Exp(-t * 26f);
                var grit = (rng.Value * 2f - 1f) * Mathf.Exp(-t * 55f);
                samples[i] = 0.75f * thud + 0.35f * grit;
            }
            var clip = AudioClip.Create("Thunk (placeholder)", samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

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
            if (IsServer)
            {
                m_States.Clear();
                for (var i = 0; i < m_Graves.Count; i++)
                {
                    m_States.Add(default);
                }
            }
            for (var i = 0; i < m_Graves.Count; i++)
            {
                ApplyState(i);
            }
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
