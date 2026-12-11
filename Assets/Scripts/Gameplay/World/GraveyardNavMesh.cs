using System;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Host only: bakes the walkable area for the Groundskeeper once the seeded field is built, because the
    /// graves only exist at runtime. Clients never need it: he's moved by the host and synced.
    /// </summary>
    [RequireComponent(typeof(NavMeshSurface))]
    [DisallowMultipleComponent]
    public sealed class GraveyardNavMesh : MonoBehaviour
    {
        [SerializeField] private GraveField m_Field;

        private NavMeshSurface m_Surface;

        /// <summary>Whether the NavMesh for the current field is baked (host only).</summary>
        public bool IsReady { get; private set; }

        /// <summary>Raised on the host when the NavMesh is baked.</summary>
        public event Action Ready;

        private void Awake()
        {
            m_Surface = GetComponent<NavMeshSurface>();
        }

        private void Update()
        {
            // Polled: the field builds in its OnNetworkSpawn, which can come before or after this object starts.
            if (IsReady || m_Field == null || !m_Field.IsBuilt)
            {
                return;
            }
            var net = NetworkManager.Singleton;
            if (net == null || !net.IsServer)
            {
                return;
            }
            m_Surface.BuildNavMesh();
            IsReady = m_Surface.navMeshData != null;
            if (IsReady)
            {
                Ready?.Invoke();
            }
        }

        private void OnDestroy()
        {
            m_Surface.RemoveData();
        }
    }
}
