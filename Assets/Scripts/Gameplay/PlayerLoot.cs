using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// What this player is carrying. Carried loot is theirs alone until it's banked, and is lost if they're
    /// caught. The host writes it; everyone can read it. The owner takes loot from an open grave by aiming at it
    /// and holding Interact; the host checks the grave and reach before handing it over.
    /// </summary>
    [RequireComponent(typeof(Digger))]
    [DisallowMultipleComponent]
    public sealed class PlayerLoot : NetworkBehaviour
    {
        [Tooltip("Furthest the host accepts a take from, measured along the ground to the grave's centre.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3.6f;

        private readonly NetworkVariable<int> m_Valuables = new();
        private readonly NetworkVariable<int> m_Bones = new();
        private Digger m_Digger;
        private InputAction m_Interact;
        private GraveField m_Field;

        /// <summary>Total value of the valuables carried.</summary>
        public int Valuables => m_Valuables.Value;

        /// <summary>Bones carried.</summary>
        public int Bones => m_Bones.Value;

        /// <summary>Raised on every machine when this player's carried loot changes.</summary>
        public event Action Changed;

        /// <summary>The open grave the local player is aiming at, if any; check its state for what's left.</summary>
        public Grave AimedOpenGrave
        {
            get
            {
                var grave = m_Digger.AimedGrave;
                return grave != null && Field != null && Field.IsOpen(grave.Id) ? grave : null;
            }
        }

        private GraveField Field
        {
            get
            {
                if (m_Field == null)
                {
                    m_Field = FindAnyObjectByType<GraveField>();
                }
                return m_Field;
            }
        }

        private void Awake()
        {
            m_Digger = GetComponent<Digger>();
        }

        public override void OnNetworkSpawn()
        {
            m_Valuables.OnValueChanged += OnLootChanged;
            m_Bones.OnValueChanged += OnLootChanged;
            if (IsOwner)
            {
                m_Interact = InputSystem.actions.FindAction("Player/Interact", true);
            }
        }

        public override void OnNetworkDespawn()
        {
            m_Valuables.OnValueChanged -= OnLootChanged;
            m_Bones.OnValueChanged -= OnLootChanged;
        }

        private void OnLootChanged(int previous, int current) => Changed?.Invoke();

        private void Update()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }
            // Interact is a short hold, so a stray tap doesn't grab anything.
            var grave = AimedOpenGrave;
            if (grave != null && Field.GetState(grave.Id).HasLoot && m_Interact.WasPerformedThisFrame())
            {
                TakeRpc(grave.Id);
            }
        }

        /// <summary>Host only: adds loot to what this player carries (picking up a dropped sack).</summary>
        internal void ServerAdd(int valuables, int bones)
        {
            if (!IsServer)
            {
                return;
            }
            m_Valuables.Value += Mathf.Max(0, valuables);
            m_Bones.Value += Mathf.Max(0, bones);
        }

        /// <summary>Host only: takes everything this player carries (banking, or dropping it when caught).</summary>
        internal (int valuables, int bones) ServerEmpty()
        {
            if (!IsServer)
            {
                return (0, 0);
            }
            var carried = (m_Valuables.Value, m_Bones.Value);
            m_Valuables.Value = 0;
            m_Bones.Value = 0;
            return carried;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void TakeRpc(int graveId)
        {
            if (Field == null || !Field.TryTake(graveId, transform.position, m_ServerReach, out var loot, out var amount))
            {
                return;
            }
            if (loot == GraveLoot.Valuables)
            {
                m_Valuables.Value += amount;
            }
            else if (loot == GraveLoot.Bones)
            {
                m_Bones.Value += amount;
            }
        }
    }
}
