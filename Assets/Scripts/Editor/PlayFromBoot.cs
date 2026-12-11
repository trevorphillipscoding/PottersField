using UnityEditor;
using UnityEditor.SceneManagement;

namespace PottersField.Editor
{
    /// <summary>
    /// Play mode always starts from the Boot scene, which holds the NetworkManager and Steam, whichever
    /// scene is open. The open scene comes back when Play mode stops.
    /// </summary>
    [InitializeOnLoad]
    internal static class PlayFromBoot
    {
        private const string k_BootScene = "Assets/Scenes/Boot.unity";

        static PlayFromBoot()
        {
            EditorApplication.delayCall += Apply;
        }

        private static void Apply()
        {
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(k_BootScene);
        }
    }
}
