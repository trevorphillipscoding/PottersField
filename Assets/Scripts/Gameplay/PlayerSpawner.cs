using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Host-only: spawns a player for everyone in the game once the graveyard has loaded, and for each
    /// player who joins later, at the first free spawn point.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerSpawner : MonoBehaviour
    {
        [SerializeField] private NetworkObject m_PlayerPrefab;
        [SerializeField] private Transform[] m_SpawnPoints;
        [Tooltip("A spawn point counts as taken while a player stands within this distance of it.")]
        [SerializeField] private float m_ClearRadius = 0.6f;

        private NetworkManager m_Net;
        private int m_Next;

        private void Start()
        {
            m_Net = NetworkManager.Singleton;
            if (m_Net == null || !m_Net.IsServer)
            {
                return;
            }

            // Clients raise this once they've loaded the scene and synchronized.
            m_Net.OnClientConnectedCallback += SpawnFor;
            foreach (var clientId in m_Net.ConnectedClientsIds)
            {
                SpawnFor(clientId);
            }
        }

        private void OnDestroy()
        {
            if (m_Net != null)
            {
                m_Net.OnClientConnectedCallback -= SpawnFor;
            }
        }

        private void SpawnFor(ulong clientId)
        {
            if (!m_Net.ConnectedClients.TryGetValue(clientId, out var client) || client.PlayerObject != null)
            {
                return;
            }

            var point = PickSpawnPoint();
            var player = Instantiate(m_PlayerPrefab, point.position, point.rotation);
            player.SpawnAsPlayerObject(clientId, destroyWithScene: true);
        }

        /// <summary>The next free spawn point in the shed (also where caught players wake).</summary>
        internal Transform PickSpawnPoint()
        {
            for (var i = 0; i < m_SpawnPoints.Length; i++)
            {
                var point = m_SpawnPoints[(m_Next + i) % m_SpawnPoints.Length];
                if (!Physics.CheckSphere(point.position + Vector3.up, m_ClearRadius, ~0, QueryTriggerInteraction.Ignore))
                {
                    m_Next = (m_Next + i + 1) % m_SpawnPoints.Length;
                    return point;
                }
            }
            return m_SpawnPoints[m_Next++ % m_SpawnPoints.Length];
        }
    }
}
