using System;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The team's shared pool and upgrades, kept by the host on the shed. A player who walks into the shed, or
    /// into any safe zone (each has a drop box), banks everything they carry; once banked it's safe and belongs
    /// to the team. Upgrades are tiers of the
    /// tracks in the <see cref="EconomyCatalog"/>, bought at the <see cref="Fence"/>, and apply to everyone:
    /// the bank keeps only which tier of each track is owned, and works out the team's stats from them.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TeamBank : NetworkBehaviour
    {
        public const string ShovelTrack = "shovel";

        [SerializeField] private EconomyCatalog m_Catalog;
        [Tooltip("Inside the shed: carried loot is banked when a player stands in here. A trigger, used only for its bounds.")]
        [SerializeField] private BoxCollider m_BankArea;
        [SerializeField, Min(0.05f)] private float m_DepositCheckInterval = 0.25f;

        private readonly NetworkVariable<int> m_Valuables = new();
        private readonly NetworkVariable<int> m_Bones = new();
        // The owned tier of each catalog track, in catalog order (0 is the starting tier).
        private NetworkList<byte> m_Levels;
        private float[] m_Stats = Array.Empty<float>();
        private float m_NextDepositCheck;

        public EconomyCatalog Catalog => m_Catalog;

        /// <summary>Banked valuables (total value), shared by the team.</summary>
        public int Valuables => m_Valuables.Value;

        /// <summary>Banked bones, shared by the team (fares and, later, the altar).</summary>
        public int Bones => m_Bones.Value;

        /// <summary>The team's shovel, by name.</summary>
        public string ShovelName => CurrentTier(TrackIndex(ShovelTrack))?.Name ?? "Shovel";

        /// <summary>Depth the team's shovel digs per strike.</summary>
        public int ShovelPower => Mathf.Max(1, Mathf.RoundToInt(GetStat(Stat.DigPower)));

        /// <summary>Seconds per swing with the team's tool.</summary>
        public float SwingTime => Mathf.Max(0.1f, GetStat(Stat.SwingTime));

        /// <summary>Whether holding the dig button keeps swinging.</summary>
        public bool AutoDig => GetStat(Stat.AutoDig) >= 1f;

        /// <summary>Load each player carries before the soft cap bites.</summary>
        public int CarryCapacity => Mathf.Max(1, Mathf.RoundToInt(GetStat(Stat.CarryCapacity)));

        /// <summary>Raised on every machine when the pool or upgrades change.</summary>
        public event Action Changed;

        /// <summary>Host only: loot was banked (client, valuables, bones).</summary>
        public event Action<ulong, int, int> Deposited;

        /// <summary>Host only: a tier was bought (track, the level it's now at).</summary>
        public event Action<int, int> Bought;

        private void Awake()
        {
            // NetworkList must be created in Awake, not at declaration.
            m_Levels = new NetworkList<byte>();
            RecomputeStats();
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer && m_Catalog != null)
            {
                while (m_Levels.Count < m_Catalog.TrackCount)
                {
                    m_Levels.Add(0);
                }
            }
            m_Valuables.OnValueChanged += OnIntChanged;
            m_Bones.OnValueChanged += OnIntChanged;
            m_Levels.OnListChanged += OnLevelsChanged;
            RecomputeStats();
        }

        public override void OnNetworkDespawn()
        {
            m_Valuables.OnValueChanged -= OnIntChanged;
            m_Bones.OnValueChanged -= OnIntChanged;
            m_Levels.OnListChanged -= OnLevelsChanged;
        }

        private void OnIntChanged(int previous, int current) => Changed?.Invoke();

        private void OnLevelsChanged(NetworkListEvent<byte> change)
        {
            RecomputeStats();
            Changed?.Invoke();
        }

        /// <summary>The team's current value of a stat: set by the owned tiers, or the catalog's default.</summary>
        public float GetStat(Stat stat)
        {
            var index = (int)stat;
            return index >= 0 && index < m_Stats.Length ? m_Stats[index] : 0f;
        }

        public int TrackIndex(string trackId) => m_Catalog != null ? m_Catalog.IndexOf(trackId) : -1;

        /// <summary>The owned tier of a track (0 is the one the team starts with).</summary>
        public int GetLevel(int track) => m_Levels != null && track >= 0 && track < m_Levels.Count ? m_Levels[track] : 0;

        public EconomyCatalog.Tier CurrentTier(int track)
        {
            if (m_Catalog == null || track < 0 || track >= m_Catalog.TrackCount)
            {
                return null;
            }
            var tiers = m_Catalog.GetTrack(track).Tiers;
            return tiers.Length == 0 ? null : tiers[Mathf.Clamp(GetLevel(track), 0, tiers.Length - 1)];
        }

        /// <summary>The next tier to buy on a track, or null if the team owns the last one.</summary>
        public EconomyCatalog.Tier NextTier(int track)
        {
            if (m_Catalog == null || track < 0 || track >= m_Catalog.TrackCount)
            {
                return null;
            }
            var tiers = m_Catalog.GetTrack(track).Tiers;
            var next = GetLevel(track) + 1;
            return next < tiers.Length ? tiers[next] : null;
        }

        public bool CanAfford(EconomyCatalog.Tier tier) =>
            tier != null && m_Valuables.Value >= tier.Price && m_Bones.Value >= tier.BonePrice;

        /// <summary>Whether a point is inside the shed's banking area.</summary>
        public bool InShed(Vector3 position) => m_BankArea != null && m_BankArea.bounds.Contains(position + Vector3.up * 0.5f);

        /// <summary>Whether loot carried to this point is banked: the shed, or a safe zone's drop box.</summary>
        public bool InBankArea(Vector3 position) => InShed(position) || SafeZone.Contains(position + Vector3.up * 0.5f);

        private void Update()
        {
            if (!IsServer || !IsSpawned || Time.time < m_NextDepositCheck)
            {
                return;
            }
            m_NextDepositCheck = Time.time + m_DepositCheckInterval;

            // Polled rather than trigger callbacks: remote players are moved by their transforms, which
            // trigger events don't reliably see.
            foreach (var loot in FindObjectsByType<PlayerLoot>(FindObjectsInactive.Exclude))
            {
                if (!loot.IsSpawned || (loot.Valuables == 0 && loot.Bones == 0) || !InBankArea(loot.transform.position))
                {
                    continue;
                }
                var (valuables, bones) = loot.ServerEmpty();
                m_Valuables.Value += valuables;
                m_Bones.Value += bones;
                Deposited?.Invoke(loot.OwnerClientId, valuables, bones);
            }
        }

        /// <summary>Host only. Buys the next tier of a track with banked valuables and bones, if the team can afford it.</summary>
        internal bool TryBuy(int track)
        {
            var tier = NextTier(track);
            if (!IsServer || tier == null || !CanAfford(tier) || track >= m_Levels.Count)
            {
                return false;
            }
            m_Valuables.Value -= tier.Price;
            m_Bones.Value -= tier.BonePrice;
            m_Levels[track] = (byte)(m_Levels[track] + 1);
            Bought?.Invoke(track, m_Levels[track]);
            return true;
        }

        /// <summary>Host only, for tuning: sets a track's level without paying (clamped to its tiers).</summary>
        internal void ServerSetLevel(int track, int level)
        {
            if (!IsServer || m_Catalog == null || track < 0 || track >= m_Levels.Count)
            {
                return;
            }
            var max = m_Catalog.GetTrack(track).Tiers.Length - 1;
            m_Levels[track] = (byte)Mathf.Clamp(level, 0, Mathf.Max(0, max));
        }

        /// <summary>Host only, for testing and tuning: adds to (or, negative, takes from) the bank.</summary>
        internal void ServerGrant(int valuables, int bones)
        {
            if (!IsServer)
            {
                return;
            }
            m_Valuables.Value = Mathf.Max(0, m_Valuables.Value + valuables);
            m_Bones.Value = Mathf.Max(0, m_Bones.Value + bones);
        }

        private void RecomputeStats()
        {
            var count = Enum.GetValues(typeof(Stat)).Length;
            if (m_Stats.Length != count)
            {
                m_Stats = new float[count];
            }
            for (var s = 0; s < count; s++)
            {
                var stat = (Stat)s;
                var value = m_Catalog != null ? m_Catalog.GetDefault(stat) : 0f;
                if (m_Catalog != null)
                {
                    for (var t = 0; t < m_Catalog.TrackCount; t++)
                    {
                        CurrentTier(t)?.TrySet(stat, ref value);
                    }
                }
                m_Stats[s] = value;
            }
        }
    }
}
