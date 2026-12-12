using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The player's lantern (§8, Milestone 2 task 10). At night the graveyard is near black without one, but
    /// a lit lantern is what the Groundskeeper sees from far off: turning it off is how you hide.
    /// The owner lights and douses it (the Lantern action) and burns its oil, which refills in the shed or at a
    /// drop box; whether it's lit is synced so everyone sees the light. How far it reaches and how much oil
    /// it holds are team upgrades ("lantern" track).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerLantern : NetworkBehaviour
    {
        [SerializeField] private Vector3 m_HoldOffset = new(0.35f, 1.15f, 0.35f);
        [SerializeField] private Color m_Colour = new(1f, 0.72f, 0.38f);
        [Tooltip("Light intensity per metre of range, so longer-reaching lanterns stay bright at their edge.")]
        [SerializeField, Min(0f)] private float m_IntensityPerMetre = 1.8f;
        [Tooltip("Fraction of a full tank refilled each second in the shed or at a drop box.")]
        [SerializeField, Range(0f, 1f)] private float m_RefillRate = 0.2f;
        [Tooltip("Below this fraction of oil the flame gutters.")]
        [SerializeField, Range(0f, 1f)] private float m_LowOil = 0.15f;

        private readonly NetworkVariable<bool> m_Lit = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private TeamBank m_Bank;
        private PlayerController m_Player;
        private InputAction m_Toggle;
        private Light m_Light;
        private GameObject m_Glow;
        private float m_Oil = -1f;

        /// <summary>This machine's own player's lantern.</summary>
        public static PlayerLantern Local { get; private set; }

        public bool IsLit => m_Lit.Value;

        /// <summary>Oil left as a fraction of a full tank (owner only).</summary>
        public float Oil01 => Capacity > 0f ? Mathf.Clamp01(m_Oil / Capacity) : 0f;

        /// <summary>Seconds of light left (owner only).</summary>
        public float OilSeconds => Mathf.Max(0f, m_Oil);

        public bool Refilling { get; private set; }

        public float Range => Bank != null ? Bank.GetStat(Stat.LanternRange) : 9f;

        public float Capacity => Bank != null ? Mathf.Max(1f, Bank.GetStat(Stat.LanternOil)) : 90f;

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

        private void Awake()
        {
            m_Player = GetComponent<PlayerController>();
            var holder = new GameObject("Lantern");
            holder.transform.SetParent(transform, false);
            holder.transform.localPosition = m_HoldOffset;
            m_Light = holder.AddComponent<Light>();
            m_Light.type = LightType.Point;
            m_Light.color = m_Colour;
            m_Light.shadows = LightShadows.None;
            m_Light.enabled = false;
            // A small glowing box, so others see who's carrying the light.
            m_Glow = GameObject.CreatePrimitive(PrimitiveType.Cube);
            m_Glow.name = "Lantern glow";
            Destroy(m_Glow.GetComponent<Collider>());
            m_Glow.transform.SetParent(holder.transform, false);
            m_Glow.transform.localScale = new Vector3(0.14f, 0.2f, 0.14f);
            var renderer = m_Glow.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader != null)
            {
                renderer.material = new Material(shader) { color = m_Colour };
            }
            m_Glow.SetActive(false);
        }

        public override void OnNetworkSpawn()
        {
            m_Lit.OnValueChanged += OnLitChanged;
            Apply(m_Lit.Value);
            if (IsOwner)
            {
                Local = this;
            }
        }

        public override void OnNetworkDespawn()
        {
            m_Lit.OnValueChanged -= OnLitChanged;
            if (Local == this)
            {
                Local = null;
            }
        }

        private void OnLitChanged(bool previous, bool current) => Apply(current);

        private void Apply(bool lit)
        {
            m_Light.enabled = lit;
            m_Glow.SetActive(lit);
        }

        /// <summary>Light or douse it (owner only); a dry lantern won't light.</summary>
        public void SetLit(bool lit)
        {
            if (!IsOwner || (lit && m_Oil <= 0f))
            {
                return;
            }
            m_Lit.Value = lit;
        }

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }
            var range = Range;
            if (IsOwner)
            {
                UpdateOwner();
            }
            if (m_Light.enabled)
            {
                // Oil isn't synced, so only the owner sees their own flame gutter when it runs low.
                var flicker = 1f;
                if (IsOwner && Oil01 < m_LowOil)
                {
                    flicker = 0.55f + 0.45f * Mathf.PerlinNoise(Time.time * 9f, 0.3f);
                }
                m_Light.range = range;
                m_Light.intensity = range * m_IntensityPerMetre * flicker;
            }
        }

        private void UpdateOwner()
        {
            var capacity = Capacity;
            if (m_Oil < 0f)
            {
                m_Oil = capacity;
            }
            m_Oil = Mathf.Min(m_Oil, capacity);
            Refilling = Bank != null && Bank.InBankArea(transform.position) && m_Oil < capacity;
            if (Refilling)
            {
                m_Oil = Mathf.Min(capacity, m_Oil + capacity * m_RefillRate * Time.deltaTime);
            }
            if (m_Lit.Value)
            {
                m_Oil -= Time.deltaTime;
                if (m_Oil <= 0f)
                {
                    m_Oil = 0f;
                    m_Lit.Value = false;
                }
            }
            m_Toggle ??= InputSystem.actions != null ? InputSystem.actions.FindAction("Player/Lantern") : null;
            if (m_Toggle != null && m_Player != null && m_Player.InputEnabled && m_Toggle.WasPressedThisFrame())
            {
                SetLit(!m_Lit.Value);
            }
        }
    }
}
