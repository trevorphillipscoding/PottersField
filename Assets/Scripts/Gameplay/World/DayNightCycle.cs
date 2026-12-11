using System;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Day or night, kept by the host and synced to everyone. By day the Groundskeeper is slow and sleepy; by
    /// night he hunts with much sharper hearing. The host switches automatically after each phase's length,
    /// or straight away from the pause menu. <see cref="NightBlend"/> eases between the two on every machine,
    /// and lighting reads that one value.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DayNightCycle : NetworkBehaviour
    {
        [Tooltip("Seconds of day before night falls.")]
        [SerializeField, Min(10f)] private float m_DayLength = 300f;
        [Tooltip("Seconds of night before dawn.")]
        [SerializeField, Min(10f)] private float m_NightLength = 240f;
        [Tooltip("Switch automatically when a phase runs out. Off: only the host's pause-menu button switches.")]
        [SerializeField] private bool m_AutoCycle = true;
        [SerializeField] private bool m_StartAtNight;
        [Tooltip("Seconds the light takes to change between day and night.")]
        [SerializeField, Min(0f)] private float m_TransitionTime = 8f;

        private readonly NetworkVariable<bool> m_Night = new();
        private readonly NetworkVariable<double> m_PhaseEndsAt = new();

        /// <summary>Whether it's night, as synced.</summary>
        public bool IsNight => m_Night.Value;

        /// <summary>0 at full day, 1 at full night; eases over the transition on every machine.</summary>
        public float NightBlend { get; private set; }

        /// <summary>Seconds until the next switch (0 when it doesn't switch on its own).</summary>
        public float SecondsLeft => IsSpawned && m_AutoCycle
            ? Mathf.Max(0f, (float)(m_PhaseEndsAt.Value - NetworkManager.ServerTime.Time))
            : 0f;

        public bool AutoCycle => m_AutoCycle;

        /// <summary>Raised on every machine when day turns to night (true) or night to day (false).</summary>
        public event Action<bool> NightChanged;

        public override void OnNetworkSpawn()
        {
            // Subscribed first, so the host's own starting value is announced too.
            m_Night.OnValueChanged += OnNightChanged;
            if (IsServer)
            {
                m_PhaseEndsAt.Value = NetworkManager.ServerTime.Time + PhaseLength(m_StartAtNight);
                m_Night.Value = m_StartAtNight;
            }
            // Someone joining mid-night arrives at night, not watching the sun go down.
            NightBlend = m_Night.Value ? 1f : 0f;
        }

        public override void OnNetworkDespawn()
        {
            m_Night.OnValueChanged -= OnNightChanged;
        }

        private void OnNightChanged(bool previous, bool current) => NightChanged?.Invoke(current);

        private float PhaseLength(bool night) => night ? m_NightLength : m_DayLength;

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }
            var target = m_Night.Value ? 1f : 0f;
            NightBlend = m_TransitionTime <= 0f ? target : Mathf.MoveTowards(NightBlend, target, Time.deltaTime / m_TransitionTime);

            if (IsServer && m_AutoCycle && NetworkManager.ServerTime.Time >= m_PhaseEndsAt.Value)
            {
                ServerSetNight(!m_Night.Value);
            }
        }

        /// <summary>Host only. Switches to night or day now and starts that phase's clock.</summary>
        public void ServerSetNight(bool night)
        {
            if (!IsServer)
            {
                return;
            }
            m_PhaseEndsAt.Value = NetworkManager.ServerTime.Time + PhaseLength(night);
            m_Night.Value = night;
        }
    }
}
