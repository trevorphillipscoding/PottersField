using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// One grave in the generated field. Its root sits at the centre of the plot (the patch you dig), with the
    /// head end towards local +Z. <see cref="Id"/> is the same on every player's machine, so grave state can be
    /// synced by id instead of giving every grave its own network object.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Grave : MonoBehaviour
    {
        [Tooltip("The headstone, cross or stake, pivoting at ground level. Empty for an unmarked grave.")]
        [SerializeField] private Transform m_Marker;
        [Tooltip("The mound of earth over the grave: the part that gets dug.")]
        [SerializeField] private Transform m_Plot;

        public int Id { get; private set; } = -1;
        public Transform Marker => m_Marker;
        public Transform Plot => m_Plot;

        internal void Init(int id) => Id = id;
    }
}
