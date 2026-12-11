using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The local player's hand for everything that isn't a grave: finds the <see cref="IInteractable"/> under
    /// the crosshair (using the <see cref="Digger"/>'s aim) and uses it when Interact is held.
    /// </summary>
    [RequireComponent(typeof(Digger))]
    [DisallowMultipleComponent]
    public sealed class Interactor : NetworkBehaviour
    {
        private Digger m_Digger;
        private PlayerController m_Player;
        private InputAction m_Interact;

        /// <summary>What the local player is aiming at, if it can be interacted with.</summary>
        public IInteractable Aimed { get; private set; }

        private void Awake()
        {
            m_Digger = GetComponent<Digger>();
            m_Player = GetComponent<PlayerController>();
        }

        public override void OnNetworkSpawn()
        {
            if (IsOwner)
            {
                m_Interact = InputSystem.actions.FindAction("Player/Interact", true);
            }
        }

        public override void OnNetworkDespawn()
        {
            Aimed = null;
        }

        private void Update()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }
            var aimed = m_Digger.AimedCollider;
            Aimed = aimed != null ? aimed.GetComponentInParent<IInteractable>() : null;
            if (Aimed != null && m_Interact.WasPerformedThisFrame())
            {
                Aimed.GetPrompt(m_Player, out var available);
                if (available)
                {
                    Aimed.Interact(m_Player);
                }
            }
        }
    }
}
