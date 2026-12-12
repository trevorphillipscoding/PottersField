using System;
using System.Collections.Generic;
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
    /// Graves are streamed (only those near players exist as objects), so built graves are left out of the bake
    /// and every grave marker is added instead as a box from the map data (<see cref="GraveField"/>), the same
    /// whoever is standing where. The rest is collected the way the surface's settings say (Volume mode).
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
            var bounds = new Bounds(m_Surface.center, m_Surface.size);
            var sources = CollectSources(bounds);
            m_Bake = NavMeshBuilder.UpdateNavMeshDataAsync(m_Data, m_Surface.GetBuildSettings(), sources, bounds);
        }

        // The surface's own collection (Volume mode) plus the grave markers from the layout.
        private List<NavMeshBuildSource> CollectSources(Bounds localBounds)
        {
            var agentType = m_Surface.agentTypeID;
            var layers = m_Surface.layerMask;
            var settings = NavMesh.GetSettingsByID(agentType);
            var radius = settings.agentTypeID != -1 ? settings.agentRadius : 0f;
            var worldBounds = new Bounds(transform.TransformPoint(localBounds.center), localBounds.size + new Vector3(radius * 2f, 0f, radius * 2f));

            var markups = new List<NavMeshBuildMarkup>();
            foreach (var modifier in NavMeshModifier.activeModifiers)
            {
                if ((layers & (1 << modifier.gameObject.layer)) == 0 || !modifier.AffectsAgentType(agentType))
                {
                    continue;
                }
                markups.Add(new NavMeshBuildMarkup
                {
                    root = modifier.transform,
                    overrideArea = modifier.overrideArea,
                    area = modifier.area,
                    ignoreFromBuild = modifier.ignoreFromBuild,
                    applyToChildren = modifier.applyToChildren,
                    overrideGenerateLinks = modifier.overrideGenerateLinks,
                    generateLinks = modifier.generateLinks,
                });
            }

            var sources = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(worldBounds, layers, m_Surface.useGeometry, m_Surface.defaultArea,
                false, markups, false, sources);
            if (m_Surface.ignoreNavMeshAgent)
            {
                sources.RemoveAll(s => s.component != null && s.component.GetComponent<NavMeshAgent>() != null);
            }
            if (m_Surface.ignoreNavMeshObstacle)
            {
                sources.RemoveAll(s => s.component != null && s.component.GetComponent<NavMeshObstacle>() != null);
            }

            foreach (var volume in NavMeshModifierVolume.activeModifiers)
            {
                if ((layers & (1 << volume.gameObject.layer)) == 0 || !volume.AffectsAgentType(agentType))
                {
                    continue;
                }
                var scale = volume.transform.lossyScale;
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.ModifierBox,
                    transform = Matrix4x4.TRS(volume.transform.TransformPoint(volume.center), volume.transform.rotation, Vector3.one),
                    size = Vector3.Scale(volume.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))),
                    area = volume.area,
                });
            }

            m_Field.CollectMarkerObstacles(sources, NavMesh.GetAreaFromName("Not Walkable"));
            SourceCount = sources.Count;
            return sources;
        }

        /// <summary>How many sources the last bake used (host only), for tuning.</summary>
        public int SourceCount { get; private set; }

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
