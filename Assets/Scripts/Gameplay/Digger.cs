using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The player's digging tool. The owner aims at a grave's plot and clicks to strike (or, once the team owns a
    /// tool with hold-to-dig, holds): the swing, dirt and thunk play at once on their machine, and the strike is
    /// sent to the host, which checks reach and pace before adding it to the grave (<see cref="GraveField.TryStrike"/>).
    /// Everyone else sees the strike when the host confirms it. How hard, how fast and how loud each strike is
    /// comes from the team's tool tier (<see cref="TeamBank"/>, economy catalog).
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    [DisallowMultipleComponent]
    public sealed class Digger : NetworkBehaviour
    {
        [Tooltip("The shovel's pivot under the camera root; swung on each strike.")]
        [SerializeField] private Transform m_Shovel;
        [Tooltip("How far from the eyes a plot can be dug.")]
        [SerializeField, Min(0.5f)] private float m_Reach = 2.6f;
        [Tooltip("Seconds per swing without a team bank; otherwise the team's SwingTime stat.")]
        [SerializeField, Min(0.1f)] private float m_SwingTime = 0.5f;
        [SerializeField] private LayerMask m_DigMask = ~0;

        [Header("Host checks")]
        [Tooltip("Furthest the host accepts a strike from, measured along the ground to the grave's centre.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3.6f;
        [Tooltip("Fastest average pace the host accepts, as a share of the swing time (below 1, to allow for lag).")]
        [SerializeField, Range(0.2f, 1f)] private float m_PaceAllowance = 0.6f;
        [Tooltip("Strikes the host accepts back to back, so two that arrive together after a lag spike both count.")]
        [SerializeField, Min(1f)] private float m_StrikeBurst = 2f;

        private PlayerController m_Player;
        private InputAction m_Attack;
        private GraveField m_Field;
        private TeamBank m_Bank;
        private Quaternion m_ShovelRest;
        private float m_SwingStart = float.NegativeInfinity;
        private readonly RaycastHit[] m_Hits = new RaycastHit[8];
        private float m_StrikeCredit;
        private float m_CreditTime;

        /// <summary>The nearest collider under the crosshair within reach (not this player's own), or null.</summary>
        public Collider AimedCollider { get; private set; }

        /// <summary>The grave whose plot the local player is aiming at, open or not, or null.</summary>
        public Grave AimedGrave { get; private set; }

        /// <summary>The grave the local player is aiming at and could dig now, or null.</summary>
        public Grave Target { get; private set; }

        /// <summary>Seconds per swing with the team's tool.</summary>
        public float SwingTime => Bank != null ? Bank.SwingTime : m_SwingTime;

        /// <summary>Whether holding the dig button keeps swinging.</summary>
        public bool AutoDig => Bank != null && Bank.AutoDig;

        /// <summary>Depth one strike digs with the team's tool.</summary>
        public int Power => Bank != null ? Bank.ShovelPower : 3;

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
            m_Player = GetComponent<PlayerController>();
            if (m_Shovel != null)
            {
                m_ShovelRest = m_Shovel.localRotation;
            }
        }

        public override void OnNetworkSpawn()
        {
            if (IsOwner)
            {
                m_Attack = InputSystem.actions.FindAction("Player/Attack", true);
            }
        }

        public override void OnNetworkDespawn()
        {
            Target = null;
            AimedGrave = null;
            AimedCollider = null;
        }

        private void Update()
        {
            AnimateSwing();
            if (!IsSpawned || !IsOwner)
            {
                return;
            }

            UpdateTarget();
            var wants = AutoDig ? m_Attack.IsPressed() : m_Attack.WasPressedThisFrame();
            if (Target != null && wants && Time.time - m_SwingStart >= SwingTime)
            {
                PlaySwing();
                Field.PlayStrikeEffects(Target.Id);
                StrikeRpc(Target.Id);
            }
        }

        private void UpdateTarget()
        {
            Target = null;
            AimedGrave = null;
            AimedCollider = null;
            var eye = m_Player.CameraRoot;
            if (!m_Player.InputEnabled || eye == null)
            {
                return;
            }
            // The eyes sit inside the player's own capsule, so skip our own colliders and take the nearest hit.
            var count = Physics.RaycastNonAlloc(eye.position, eye.forward, m_Hits, m_Reach, m_DigMask, QueryTriggerInteraction.Ignore);
            Collider nearest = null;
            var nearestDistance = float.MaxValue;
            for (var i = 0; i < count; i++)
            {
                var hit = m_Hits[i];
                if (hit.distance < nearestDistance && !hit.collider.transform.IsChildOf(transform))
                {
                    nearest = hit.collider;
                    nearestDistance = hit.distance;
                }
            }
            AimedCollider = nearest;
            var field = Field;
            if (nearest == null || field == null || !field.IsBuilt)
            {
                return;
            }
            var grave = nearest.GetComponentInParent<Grave>();
            if (grave != null && nearest.transform == grave.Plot)
            {
                AimedGrave = grave;
                if (!field.IsOpen(grave.Id))
                {
                    Target = grave;
                }
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void StrikeRpc(int graveId)
        {
            // Pace check: credit refills at one strike per m_MinStrikeInterval, up to m_StrikeBurst.
            var now = Time.time;
            var minInterval = Mathf.Max(0.05f, SwingTime * m_PaceAllowance);
            m_StrikeCredit = Mathf.Min(m_StrikeBurst, m_StrikeCredit + (now - m_CreditTime) / minInterval);
            m_CreditTime = now;
            if (m_StrikeCredit < 1f || Field == null)
            {
                return;
            }
            if (Field.TryStrike(graveId, OwnerClientId, transform.position, m_ServerReach, Power))
            {
                m_StrikeCredit -= 1f;
            }
        }

        /// <summary>Swings the shovel. Local only.</summary>
        public void PlaySwing() => m_SwingStart = Time.time;

        private void AnimateSwing()
        {
            if (m_Shovel == null)
            {
                return;
            }
            var t = (Time.time - m_SwingStart) / SwingTime;
            if (t >= 1f || t < 0f)
            {
                m_Shovel.localRotation = m_ShovelRest;
                return;
            }
            // Quick drive down into the earth, slower lift back.
            var amount = t < 0.3f ? Mathf.SmoothStep(0f, 1f, t / 0.3f) : Mathf.SmoothStep(1f, 0f, (t - 0.3f) / 0.7f);
            m_Shovel.localRotation = m_ShovelRest * Quaternion.Euler(amount * 55f, 0f, amount * -12f);
        }
    }
}
