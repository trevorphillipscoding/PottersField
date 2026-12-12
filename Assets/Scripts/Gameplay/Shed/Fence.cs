using System;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The fence's counter in the shed: no dialogue, you pay from the team bank and the goods appear. Holding
    /// Interact on it opens the shop (<see cref="ShopRequested"/>, shown by the game overlay), which lists every
    /// track in the <see cref="EconomyCatalog"/>. A purchase is a request to the host, which checks the buyer is
    /// at the counter and the team can afford it; what's bought applies to the whole team.
    /// </summary>
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    public sealed class Fence : NetworkBehaviour, IInteractable
    {
        [SerializeField] private TeamBank m_Bank;
        [Tooltip("Furthest a buyer can stand from the counter, along the ground. The shop closes beyond it.")]
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3f;

        /// <summary>Raised on the local machine when its player opens the shop at a counter.</summary>
        public static event Action<Fence> ShopRequested;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => ShopRequested = null;

        public TeamBank Bank => m_Bank;

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = m_Bank != null;
            return available ? "Trade with the fence" : null;
        }

        public void Interact(PlayerController player) => ShopRequested?.Invoke(this);

        /// <summary>Whether a position is close enough to trade (with a little slack for the client's view).</summary>
        public bool InReach(Vector3 position, float slack = 0f)
        {
            var offset = transform.position - position;
            offset.y = 0f;
            var reach = m_ServerReach + slack;
            return offset.sqrMagnitude <= reach * reach;
        }

        /// <summary>Asks the host to buy the next tier of a catalog track for the team.</summary>
        public void RequestBuy(int track) => BuyRpc(track);

        [Rpc(SendTo.Server)]
        private void BuyRpc(int track, RpcParams rpcParams = default)
        {
            var buyer = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (buyer != null && m_Bank != null && InReach(buyer.transform.position))
            {
                m_Bank.TryBuy(track);
            }
        }
    }
}
