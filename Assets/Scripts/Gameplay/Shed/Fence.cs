using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The fence's counter in the shed: no dialogue, you pay from the team bank and the goods appear. Until the
    /// shop screen (Milestone 2 task 4) it sells the next tier of one catalog track, the shovel by default.
    /// Players aim at it and hold Interact; the host checks the buyer is at the counter and the team can afford it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Fence : NetworkBehaviour, IInteractable
    {
        [SerializeField] private TeamBank m_Bank;
        [Tooltip("Id of the EconomyCatalog track this counter sells.")]
        [SerializeField] private string m_Track = TeamBank.ShovelTrack;
        [Tooltip("Furthest a buyer can stand from the counter, along the ground.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3f;

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = false;
            if (m_Bank == null)
            {
                return null;
            }
            var next = m_Bank.NextTier(m_Bank.TrackIndex(m_Track));
            if (next == null)
            {
                return "Nothing more for sale";
            }
            var cost = next.BonePrice > 0 ? $"{next.Price} and {next.BonePrice} bones" : $"{next.Price}";
            available = m_Bank.CanAfford(next);
            return available
                ? $"Buy {next.Name.ToLowerInvariant()} for the team ({cost} from the bank)"
                : $"{next.Name}: needs {cost} in the bank ({m_Bank.Valuables} and {m_Bank.Bones} bones banked)";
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
                m_Bank.TryBuy(m_Bank.TrackIndex(m_Track));
            }
        }
    }
}
