using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Loot a caught player dropped where he caught them. Anyone can aim at it and hold Interact to pick it up;
    /// the host checks reach and that it's still there.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LootSack : NetworkBehaviour, IInteractable
    {
        [SerializeField, Min(0.5f)] private float m_ServerReach = 3.6f;

        private readonly NetworkVariable<int> m_Valuables = new();
        private readonly NetworkVariable<int> m_Bones = new();
        private bool m_Taken;
        private int m_PendingValuables;
        private int m_PendingBones;

        public int Valuables => m_Valuables.Value;

        public int Bones => m_Bones.Value;

        /// <summary>Host only: spawns a sack holding this loot at a position on the ground.</summary>
        internal static LootSack ServerDrop(LootSack prefab, Vector3 position, int valuables, int bones)
        {
            var sack = Instantiate(prefab, position, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f));
            sack.m_PendingValuables = valuables;
            sack.m_PendingBones = bones;
            sack.NetworkObject.Spawn(destroyWithScene: true);
            return sack;
        }

        public override void OnNetworkSpawn()
        {
            // Written here rather than before Spawn, so the values go out with the spawn itself.
            if (IsServer)
            {
                m_Valuables.Value = m_PendingValuables;
                m_Bones.Value = m_PendingBones;
            }
        }

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = true;
            var parts = Valuables > 0 && Bones > 0 ? $"valuables worth {Valuables} and {BoneText(Bones)}"
                : Valuables > 0 ? $"valuables worth {Valuables}" : BoneText(Bones);
            return $"Pick up dropped loot ({parts})";
        }

        private static string BoneText(int bones) => bones == 1 ? "a bone" : $"{bones} bones";

        public void Interact(PlayerController player) => PickUpRpc();

        [Rpc(SendTo.Server)]
        private void PickUpRpc(RpcParams rpcParams = default)
        {
            if (m_Taken)
            {
                return;
            }
            var picker = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (picker == null || !picker.TryGetComponent<PlayerLoot>(out var loot))
            {
                return;
            }
            var offset = transform.position - picker.transform.position;
            offset.y = 0f;
            if (offset.sqrMagnitude > m_ServerReach * m_ServerReach)
            {
                return;
            }
            m_Taken = true;
            loot.ServerAdd(m_Valuables.Value, m_Bones.Value);
            NetworkObject.Despawn();
        }
    }
}
