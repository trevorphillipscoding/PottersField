using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The fence's counter in the shed: no dialogue, you pay from the team bank and the goods appear. For now it
    /// sells one thing, the next shovel. Players aim at it and hold Interact; the host checks the buyer is at the
    /// counter and the team can afford it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Fence : NetworkBehaviour, IInteractable
    {
        [SerializeField] private TeamBank m_Bank;
        [Tooltip("Furthest a buyer can stand from the counter, along the ground.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3f;

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = false;
            if (m_Bank == null)
            {
                return null;
            }
            if (!m_Bank.HasShovelUpgrade)
            {
                return "Nothing more for sale";
            }
            var price = m_Bank.NextShovelPrice;
            available = m_Bank.Valuables >= price;
            return available
                ? $"Buy {m_Bank.NextShovelName.ToLowerInvariant()} for the team ({price} from the bank)"
                : $"{m_Bank.NextShovelName}: needs {price} in the bank ({m_Bank.Valuables} banked)";
        }

        public void Interact(PlayerController player) => BuyShovelRpc();

        [Rpc(SendTo.Server)]
        private void BuyShovelRpc(RpcParams rpcParams = default)
        {
            var buyer = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (buyer == null || m_Bank == null)
            {
                return;
            }
            var offset = transform.position - buyer.transform.position;
            offset.y = 0f;
            if (offset.sqrMagnitude <= m_ServerReach * m_ServerReach)
            {
                m_Bank.TryBuyShovelUpgrade();
            }
        }
    }
}
