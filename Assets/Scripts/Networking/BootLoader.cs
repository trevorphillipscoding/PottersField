using UnityEngine;
using UnityEngine.SceneManagement;

namespace PottersField.Networking
{
    /// <summary>
    /// Makes every run start in the Boot scene (build index 0), which holds the NetworkManager and Steam,
    /// even when Play mode or a Multiplayer Play Mode player opens another scene first.
    /// </summary>
    internal static class BootLoader
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureBootScene()
        {
            if (SceneManager.GetActiveScene().buildIndex != 0 && SceneManager.sceneCountInBuildSettings > 0)
            {
                SceneManager.LoadScene(0, LoadSceneMode.Single);
            }
        }
    }
}
