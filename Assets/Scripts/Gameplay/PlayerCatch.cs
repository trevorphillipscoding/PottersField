using System;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// What happens to a player the Groundskeeper catches. The host decides (and drops their loot); the owning
    /// machine, which moves the player, puts them back in the shed and tells its HUD.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup] // LocalCaught is reset explicitly in ResetStatics.
    public sealed class PlayerCatch : NetworkBehaviour
    {
        [Tooltip("Seconds the player can't move after waking in the shed.")]
        [SerializeField, Min(0f)] private float m_WakeTime = 1.5f;

        private PlayerController m_Player;
        private float m_InputBackAt = -1f;

        /// <summary>On the caught player's machine: they were caught and dropped this loot (valuables, bones).</summary>
        public static event Action<int, int> LocalCaught;

        /// <summary>Host only: when this player was last caught (Time.time), for the Groundskeeper's grace period.</summary>
        public float LastCaughtTime { get; private set; } = float.NegativeInfinity;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            LocalCaught = null;
        }

        private void Awake()
        {
            m_Player = GetComponent<PlayerController>();
        }

        /// <summary>Host only. Sends the player back to the shed; the loot was already taken off them.</summary>
        internal void ServerCatch(Vector3 wakePosition, Quaternion wakeRotation, int droppedValuables, int droppedBones)
        {
            if (!IsServer)
            {
                return;
            }
            LastCaughtTime = Time.time;
            CaughtRpc(wakePosition, wakeRotation, droppedValuables, droppedBones);
        }

        [Rpc(SendTo.Owner)]
        private void CaughtRpc(Vector3 wakePosition, Quaternion wakeRotation, int droppedValuables, int droppedBones)
        {
            var controller = GetComponent<CharacterController>();
            controller.enabled = false;
            // Teleport, so other players don't see the body slide across the field.
            GetComponent<NetworkTransform>().Teleport(wakePosition, wakeRotation, transform.localScale);
            transform.SetPositionAndRotation(wakePosition, wakeRotation);
            controller.enabled = true;

            m_Player.InputEnabled = false;
            m_InputBackAt = Time.time + m_WakeTime;
            LocalCaught?.Invoke(droppedValuables, droppedBones);
        }

        private void Update()
        {
            if (m_InputBackAt >= 0f && Time.time >= m_InputBackAt)
            {
                m_InputBackAt = -1f;
                m_Player.InputEnabled = true;
            }
        }
    }
}
