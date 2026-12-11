using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// One grave in the generated field. Its root sits at the centre of the plot (the patch you dig), with the
    /// head end towards local +Z. <see cref="Id"/> is the same on every player's machine, so grave state is
    /// synced by id (see <see cref="GraveField"/>) instead of giving every grave its own network object.
    /// This component only draws the grave; it holds no game state of its own.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Grave : MonoBehaviour
    {
        private static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        [Tooltip("The headstone, cross or stake, pivoting at ground level. Empty for an unmarked grave.")]
        [SerializeField] private Transform m_Marker;
        [Tooltip("Holds the collider that players aim at to dig.")]
        [SerializeField] private Transform m_Plot;

        [Header("Dig visuals")]
        [Tooltip("The mound of earth, flattened as the grave is dug.")]
        [SerializeField] private Transform m_Mound;
        [Tooltip("The opening on top of the mound; it widens and darkens as the grave gets deeper.")]
        [SerializeField] private Renderer m_Pit;
        [Tooltip("The heap of dug earth beside the grave.")]
        [SerializeField] private Transform m_Spoil;
        [SerializeField] private Color m_PitShallow = new(0.17f, 0.13f, 0.10f);
        [SerializeField] private Color m_PitDeep = new(0.02f, 0.015f, 0.01f);

        [Header("Contents visuals (shown once open, until taken)")]
        [SerializeField] private GameObject m_ValuablesVisual;
        [SerializeField] private GameObject m_BonesVisual;

        private Vector3 m_MoundScale;
        private Vector3 m_PitScale;
        private Vector3 m_SpoilScale;
        private MaterialPropertyBlock m_PitBlock;

        public int Id { get; private set; } = -1;
        public Transform Marker => m_Marker;
        public Transform Plot => m_Plot;

        /// <summary>0 untouched, 1 fully open.</summary>
        public float DigProgress { get; private set; }

        private void Awake()
        {
            if (m_Mound != null) m_MoundScale = m_Mound.localScale;
            if (m_Pit != null) m_PitScale = m_Pit.transform.localScale;
            if (m_Spoil != null) m_SpoilScale = m_Spoil.localScale;
            SetDigProgress(0f);
            SetLoot(GraveLoot.Unknown, false);
        }

        internal void Init(int id) => Id = id;

        internal void SetLoot(GraveLoot loot, bool present)
        {
            if (m_ValuablesVisual != null) m_ValuablesVisual.SetActive(present && loot == GraveLoot.Valuables);
            if (m_BonesVisual != null) m_BonesVisual.SetActive(present && loot == GraveLoot.Bones);
        }

        internal void SetDigProgress(float progress)
        {
            DigProgress = Mathf.Clamp01(progress);
            var t = DigProgress;

            var moundTop = 0f;
            if (m_Mound != null)
            {
                var scale = m_MoundScale;
                scale.y = Mathf.Lerp(m_MoundScale.y, m_MoundScale.y * 0.1f, t);
                m_Mound.localScale = scale;
                var position = m_Mound.localPosition;
                position.y = scale.y * 0.5f;
                m_Mound.localPosition = position;
                moundTop = scale.y;
            }

            if (m_Pit != null)
            {
                m_Pit.enabled = t > 0f;
                var pit = m_Pit.transform;
                var scale = m_PitScale;
                scale.x = Mathf.Lerp(m_PitScale.x, m_MoundScale.x * 0.9f, t);
                scale.z = Mathf.Lerp(m_PitScale.z, m_MoundScale.z * 0.94f, t);
                pit.localScale = scale;
                var position = pit.localPosition;
                position.y = moundTop + scale.y * 0.5f + 0.002f;
                pit.localPosition = position;
                m_PitBlock ??= new MaterialPropertyBlock();
                m_PitBlock.SetColor(s_BaseColor, Color.Lerp(m_PitShallow, m_PitDeep, t));
                m_Pit.SetPropertyBlock(m_PitBlock);
            }

            if (m_Spoil != null)
            {
                m_Spoil.gameObject.SetActive(t > 0f);
                var scale = Vector3.Lerp(m_SpoilScale * 0.3f, m_SpoilScale, t);
                m_Spoil.localScale = scale;
                var position = m_Spoil.localPosition;
                position.y = scale.y * 0.5f;
                m_Spoil.localPosition = position;
            }
        }
    }
}
