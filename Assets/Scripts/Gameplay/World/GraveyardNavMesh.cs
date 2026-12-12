using System;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Host only: bakes the walkable area for the Groundskeeper once the seeded cemetery is built, because it
    /// only exists at runtime. The bake covers the whole map and runs in the background, so the host keeps
    /// playing while it finishes. Clients never need it: he's moved by the host and synced.
    /// </summary>
    [RequireComponent(typeof(NavMeshSurface))]
    [DisallowMultipleComponent]
    public sealed class GraveyardNavMesh : MonoBehaviour
    {
        [SerializeField] private GraveField m_Field;
        [Tooltip("Waits for the scenery too, so trees, monuments and safe zones are part of the bake.")]
        [SerializeField] private CemeteryBuilder m_Builder;

        private NavMeshSurface m_Surface;
        private NavMeshData m_Data;
        private AsyncOperation m_Bake;
        private float m_BakeStarted;

        /// <summary>Whether the NavMesh for the current map is baked (host only).</summary>
        public bool IsReady { get; private set; }

        /// <summary>Seconds the last bake took (host only), for tuning.</summary>
        public float BakeSeconds { get; private set; }

        /// <summary>Raised on the host when the NavMesh is baked.</summary>
        public event Action Ready;

        private void Awake()
        {
            m_Surface = GetComponent<NavMeshSurface>();
        }

        private void Update()
        {
            if (IsReady)
            {
                return;
            }
            if (m_Bake != null)
            {
                if (m_Bake.isDone)
                {
                    BakeSeconds = Time.realtimeSinceStartup - m_BakeStarted;
                    IsReady = true;
                    Ready?.Invoke();
                }
                return;
            }

            // Polled: the field builds in its OnNetworkSpawn, which can come before or after this object starts.
            var built = m_Builder != null ? m_Builder.IsBuilt : m_Field != null && m_Field.IsBuilt;
            if (!built || m_Field == null || m_Field.Layout == null)
            {
                return;
            }
            var net = NetworkManager.Singleton;
            if (net == null || !net.IsServer)
            {
                return;
            }

            var size = m_Field.Layout.Settings.Size;
            m_Surface.center = transform.InverseTransformPoint(new Vector3(0f, 3f, 0f));
            m_Surface.size = new Vector3(size + 4f, 12f, size + 4f);
            m_Data = new NavMeshData(m_Surface.agentTypeID) { name = "Cemetery NavMesh" };
            m_Surface.navMeshData = m_Data;
            m_Surface.AddData();
            m_BakeStarted = Time.realtimeSinceStartup;
            m_Bake = m_Surface.UpdateNavMesh(m_Data);
        }

        private void OnDestroy()
        {
            m_Surface.RemoveData();
            if (m_Data != null)
            {
                Destroy(m_Data);
            }
        }
    }
}
