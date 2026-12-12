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
    /// There's no hard limit, only a soft cap: loot has a load (valuables by value, bones by weight), and past the
    /// team's CarryCapacity (economy catalog) the player slows down and, while moving, rattles: the host adds
    /// that noise to the <see cref="NoiseMeter"/> where they are.
    /// </summary>
    [RequireComponent(typeof(Digger))]
    [DisallowMultipleComponent]
    public sealed class PlayerLoot : NetworkBehaviour
    {
        [Tooltip("Furthest the host accepts a take from, measured along the ground to the grave's centre.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3.6f;

        [Header("Soft cap")]
        [Tooltip("Load one bone adds; valuables add their value.")]
        [SerializeField, Min(0)] private int m_BoneWeight = 5;
        [Tooltip("Speed lost per full capacity carried over the cap (0.5: twice the cap moves at 50%).")]
        [SerializeField, Min(0f)] private float m_SlowPerOverload = 0.5f;
        [Tooltip("Slowest a load can make a player, as a share of normal speed.")]
        [SerializeField, Range(0.1f, 1f)] private float m_MinSpeed = 0.35f;
        [Tooltip("Noise per second while walking with twice the cap; scales with how far over the player is.")]
        [SerializeField, Min(0f)] private float m_RattleNoise = 4f;
        [Tooltip("Rattle multiplier while sprinting.")]
        [SerializeField, Min(0f)] private float m_SprintRattle = 2f;
        [Tooltip("Rattle multiplier while crouching.")]
        [SerializeField, Min(0f)] private float m_CrouchRattle = 0.4f;
        [Tooltip("Seconds between rattle noises the host reports (each is the rattle gathered since the last).")]
        [SerializeField, Min(0.1f)] private float m_RattleInterval = 1f;

        private readonly NetworkVariable<int> m_Valuables = new();
        private readonly NetworkVariable<int> m_Bones = new();
        private Digger m_Digger;
        private PlayerController m_Player;
        private InputAction m_Interact;
        private GraveField m_Field;
        private TeamBank m_Bank;
        private NoiseMeter m_Noise;
        private float m_Rattle;
        private float m_RattleAt;

        /// <summary>Total value of the valuables carried.</summary>
        public int Valuables => m_Valuables.Value;

        /// <summary>Bones carried.</summary>
        public int Bones => m_Bones.Value;

        /// <summary>How heavy the carried loot is: valuables by value, bones by weight.</summary>
        public int Load => Valuables + Bones * m_BoneWeight;

        /// <summary>Load this player carries before the soft cap bites (the team's carrying upgrade).</summary>
        public int Capacity => Bank != null ? Bank.CarryCapacity : 40;

        /// <summary>How far over the cap, in capacities: 0 at or under it, 1 at twice it.</summary>
        public float Overload => Mathf.Max(0f, (Load - Capacity) / (float)Mathf.Max(1, Capacity));

        /// <summary>Share of normal speed the load allows.</summary>
        public float SpeedMultiplier => Mathf.Max(m_MinSpeed, 1f - m_SlowPerOverload * Overload);

        private TeamBank Bank
        {
            get
            {
                if (m_Bank == null)
                {
                    m_Bank = FindAnyObjectByType<TeamBank>();
                }
                return m_Bank;
            }
        }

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
            m_Player = GetComponent<PlayerController>();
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
            if (!IsSpawned)
            {
                return;
            }
            if (IsServer)
            {
                ServerRattle();
            }
            if (!IsOwner)
            {
                return;
            }
            m_Player.LoadSpeed = SpeedMultiplier;
            // Interact is a short hold, so a stray tap doesn't grab anything.
            var grave = AimedOpenGrave;
            if (grave != null && Field.GetState(grave.Id).HasLoot && m_Interact.WasPerformedThisFrame())
            {
                TakeRpc(grave.Id);
            }
        }

        // An overloaded player moving makes noise where they are, gathered and reported every interval.
        private void ServerRattle()
        {
            var overload = Overload;
            var gait = m_Player.CurrentGait;
            if (overload > 0f && gait != PlayerController.Gait.Still)
            {
                var factor = gait == PlayerController.Gait.Sprint ? m_SprintRattle : gait == PlayerController.Gait.Crouch ? m_CrouchRattle : 1f;
                m_Rattle += m_RattleNoise * overload * factor * Time.deltaTime;
            }
            if (Time.time < m_RattleAt)
            {
                return;
            }
            m_RattleAt = Time.time + m_RattleInterval;
            if (m_Rattle > 0f)
            {
                if (m_Noise == null)
                {
                    m_Noise = FindAnyObjectByType<NoiseMeter>();
                }
                if (m_Noise != null)
                {
                    m_Noise.AddNoise(transform.position, m_Rattle);
                }
                m_Rattle = 0f;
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
