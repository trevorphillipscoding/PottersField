using System;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// How much noise the team has made lately, kept by the host and shown to everyone. Every shovel strike adds
    /// to it (more noise sources come later: tools, dead diggers, grave events, voice). It drains after a short
    /// quiet spell. When it passes the threshold, the host raises <see cref="ThresholdReached"/> with where the
    /// noise came from; that's what sends the Groundskeeper to investigate.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NoiseMeter : NetworkBehaviour
    {
        public const float Max = 100f;

        [SerializeField] private GraveField m_Field;

        [Header("Sources")]
        [Tooltip("Noise from one shovel strike, before hearing. Used only without a team bank; otherwise the team's StrikeNoise stat (economy catalog) is used.")]
        [SerializeField, Min(0f)] private float m_StrikeNoise = 5f;
        [SerializeField] private TeamBank m_Bank;

        [Header("Draining")]
        [Tooltip("Seconds of quiet before the meter starts to drain.")]
        [SerializeField, Min(0f)] private float m_QuietDelay = 2f;
        [Tooltip("How fast the meter drains once it's quiet, per second.")]
        [SerializeField, Min(0f)] private float m_DrainPerSecond = 5f;

        [Header("Investigation")]
        [Tooltip("At or above this level the Groundskeeper comes to investigate.")]
        [SerializeField, Range(1f, Max)] private float m_Threshold = 70f;
        [Tooltip("The meter must fall below this before passing the threshold again raises another alarm.")]
        [SerializeField, Range(0f, Max)] private float m_RearmBelow = 35f;

        private readonly NetworkVariable<float> m_Level = new();
        private readonly NetworkVariable<bool> m_OverThreshold = new();

        private float m_ServerLevel;
        private float m_LastNoiseTime = float.NegativeInfinity;
        private float m_HearingMultiplier = 1f;
        private bool m_Armed = true;

        /// <summary>Current noise, 0 to <see cref="Max"/>, as last synced.</summary>
        public float Level => m_Level.Value;

        public float Threshold => m_Threshold;

        /// <summary>Whether the last alarm is still standing (the meter hasn't fallen back to the re-arm level).</summary>
        public bool OverThreshold => m_OverThreshold.Value;

        /// <summary>Host only: where the latest noise came from.</summary>
        public Vector3 LastNoisePosition { get; private set; }

        /// <summary>
        /// Host only: scales all noise that's heard. Day/night (task 10) and clue escalation set this; 1 is normal.
        /// </summary>
        public float HearingMultiplier
        {
            get => m_HearingMultiplier;
            set => m_HearingMultiplier = Mathf.Max(0f, value);
        }

        /// <summary>Host only: a noise was made (position, amount after hearing).</summary>
        public event Action<Vector3, float> Heard;

        /// <summary>Host only: the meter passed the threshold; the position is the noise that pushed it over.</summary>
        public event Action<Vector3> ThresholdReached;

        public override void OnNetworkSpawn()
        {
            if (IsServer && m_Field != null)
            {
                m_Field.Struck += OnStruck;
            }
        }

        public override void OnNetworkDespawn()
        {
            if (m_Field != null)
            {
                m_Field.Struck -= OnStruck;
            }
        }

        private void OnStruck(int graveId, ulong strikerId)
        {
            AddNoise(m_Field.GetPosition(graveId), m_Bank != null ? m_Bank.GetStat(Stat.StrikeNoise) : m_StrikeNoise);
        }

        /// <summary>Host only. Adds a noise at a position; scaled by <see cref="HearingMultiplier"/>.</summary>
        public void AddNoise(Vector3 position, float amount)
        {
            if (!IsServer || amount <= 0f)
            {
                return;
            }
            var heard = amount * m_HearingMultiplier;
            if (heard <= 0f)
            {
                return;
            }
            m_ServerLevel = Mathf.Min(Max, m_ServerLevel + heard);
            m_LastNoiseTime = Time.time;
            LastNoisePosition = position;
            Heard?.Invoke(position, heard);

            if (m_Armed && m_ServerLevel >= m_Threshold)
            {
                m_Armed = false;
                m_OverThreshold.Value = true;
                ThresholdReached?.Invoke(position);
            }
            Publish(force: true);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || m_ServerLevel <= 0f || Time.time - m_LastNoiseTime < m_QuietDelay)
            {
                return;
            }
            m_ServerLevel = Mathf.Max(0f, m_ServerLevel - m_DrainPerSecond * Time.deltaTime);
            if (!m_Armed && m_ServerLevel < m_RearmBelow)
            {
                m_Armed = true;
                m_OverThreshold.Value = false;
            }
            Publish(force: m_ServerLevel <= 0f);
        }

        // Draining changes the level every frame; send it only in visible steps.
        private void Publish(bool force)
        {
            if (force || Mathf.Abs(m_Level.Value - m_ServerLevel) >= 0.5f)
            {
                m_Level.Value = m_ServerLevel;
            }
        }
    }
}
