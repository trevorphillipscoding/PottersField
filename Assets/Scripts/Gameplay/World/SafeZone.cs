using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// A building the Groundskeeper cannot enter (chapel, crypt, ossuary). Built locally on every machine by
    /// <see cref="CemeteryBuilder"/>; a NavMesh modifier keeps him out, and this lets him (and anything else)
    /// ask whether a player is sheltering inside. Each has a drop box: walking in banks what you carry, as in the
    /// shed (<see cref="TeamBank"/>). The coachman stops outside its door.
    /// </summary>
    [NoAutoStaticsCleanup] // s_All is cleared explicitly in ResetStatics.
    [DisallowMultipleComponent]
    public sealed class SafeZone : MonoBehaviour
    {
        private static readonly List<SafeZone> s_All = new();

        [SerializeField] private SafeZoneKind m_Kind;
        [Tooltip("The sheltered interior, in this object's local space.")]
        [SerializeField] private Bounds m_Interior = new(new Vector3(0f, 1.5f, 0f), new Vector3(6f, 3f, 8f));

        public SafeZoneKind Kind => m_Kind;

        /// <summary>The sheltered interior, in this object's local space; its front (-z) has the door.</summary>
        public Bounds Interior => m_Interior;

        public static IReadOnlyList<SafeZone> All => s_All;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => s_All.Clear();

        internal void Init(SafeZoneKind kind, Bounds interior)
        {
            m_Kind = kind;
            m_Interior = interior;
        }

        private void OnEnable() => s_All.Add(this);

        private void OnDisable() => s_All.Remove(this);

        public bool ContainsPoint(Vector3 position) => m_Interior.Contains(transform.InverseTransformPoint(position));

        /// <summary>Whether a world position is inside any safe zone.</summary>
        public static bool Contains(Vector3 position)
        {
            foreach (var zone in s_All)
            {
                if (zone.ContainsPoint(position))
                {
                    return true;
                }
            }
            return false;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.8f, 0.5f, 0.8f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireCube(m_Interior.center, m_Interior.size);
        }
    }
}
