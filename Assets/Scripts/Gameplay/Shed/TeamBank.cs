using System;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The team's shared pool and upgrades, kept by the host on the shed. A player who walks into the shed
    /// banks everything they carry; once banked it's safe and belongs to the team. Upgrades bought at the
    /// <see cref="Fence"/> apply to everyone.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TeamBank : NetworkBehaviour
    {
        [Serializable]
        private struct ShovelTier
        {
            public string Name;
            [Tooltip("Depth dug per strike. A grave is open at GraveField's depth to open (30): 3 is 10 strikes.")]
            [Min(1)] public int Power;
            [Tooltip("Valuables from the bank to buy this tier. The first tier is what the team starts with.")]
            [Min(0)] public int Price;
        }

        [Tooltip("Inside the shed: carried loot is banked when a player stands in here. A trigger, used only for its bounds.")]
        [SerializeField] private BoxCollider m_BankArea;
        [SerializeField, Min(0.05f)] private float m_DepositCheckInterval = 0.25f;
        [SerializeField] private ShovelTier[] m_Shovels =
        {
            new() { Name = "Rusty shovel", Power = 3, Price = 0 },
            new() { Name = "Better shovel", Power = 5, Price = 60 },
        };

        private readonly NetworkVariable<int> m_Valuables = new();
        private readonly NetworkVariable<int> m_Bones = new();
        private readonly NetworkVariable<byte> m_ShovelTier = new();
        private float m_NextDepositCheck;

        /// <summary>Banked valuables (total value), shared by the team.</summary>
        public int Valuables => m_Valuables.Value;

        /// <summary>Banked bones, shared by the team (spent at the altar, later).</summary>
        public int Bones => m_Bones.Value;

        public string ShovelName => Tier(m_ShovelTier.Value).Name;

        /// <summary>Depth the team's shovel digs per strike.</summary>
        public int ShovelPower => Tier(m_ShovelTier.Value).Power;

        public bool HasShovelUpgrade => m_ShovelTier.Value + 1 < m_Shovels.Length;

        public string NextShovelName => HasShovelUpgrade ? m_Shovels[m_ShovelTier.Value + 1].Name : null;

        public int NextShovelPrice => HasShovelUpgrade ? m_Shovels[m_ShovelTier.Value + 1].Price : 0;

        /// <summary>Raised on every machine when the pool or upgrades change.</summary>
        public event Action Changed;

        /// <summary>Host only: loot was banked (client, valuables, bones).</summary>
        public event Action<ulong, int, int> Deposited;

        public override void OnNetworkSpawn()
        {
            m_Valuables.OnValueChanged += OnIntChanged;
            m_Bones.OnValueChanged += OnIntChanged;
            m_ShovelTier.OnValueChanged += OnTierChanged;
        }

        public override void OnNetworkDespawn()
        {
            m_Valuables.OnValueChanged -= OnIntChanged;
            m_Bones.OnValueChanged -= OnIntChanged;
            m_ShovelTier.OnValueChanged -= OnTierChanged;
        }

        private void OnIntChanged(int previous, int current) => Changed?.Invoke();

        private void OnTierChanged(byte previous, byte current) => Changed?.Invoke();

        private ShovelTier Tier(int index) =>
            m_Shovels.Length == 0 ? new ShovelTier { Name = "Shovel", Power = 1 } : m_Shovels[Mathf.Clamp(index, 0, m_Shovels.Length - 1)];

        /// <summary>Whether a point is inside the shed's banking area.</summary>
        public bool InBankArea(Vector3 position) => m_BankArea != null && m_BankArea.bounds.Contains(position + Vector3.up * 0.5f);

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

        /// <summary>Host only. Buys the next shovel tier with banked valuables, if the team can afford it.</summary>
        internal bool TryBuyShovelUpgrade()
        {
            if (!IsServer || !HasShovelUpgrade || m_Valuables.Value < NextShovelPrice)
            {
                return false;
            }
            m_Valuables.Value -= NextShovelPrice;
            m_ShovelTier.Value++;
            return true;
        }
    }
}
