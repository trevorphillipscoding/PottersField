using Unity.Scripting.LifecycleManagement;
using Unity.Steamworks.Interop;
using UnityEngine;

namespace PottersField.Networking
{
    /// <summary>
    /// Initializes the Steamworks API once for the lifetime of the game and shuts it down on exit.
    /// Steam must be initialized before <see cref="SteamTransport"/> starts a host or client.
    /// </summary>
    /// <remarks>
    /// The App ID comes from Project Settings &gt; Steamworks (it writes steam_appid.txt for Play mode and
    /// development builds). Callbacks are delivered by the Steamworks API package on the main thread, so
    /// nothing needs pumping here. For release builds, define ENABLE_RESTART_STEAM_APP_HOOK so the package
    /// relaunches the game through Steam when it was started directly.
    /// </remarks>
    [DefaultExecutionOrder(-1000)]
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup] // Statics are reset explicitly in ResetStatics.
    public sealed class SteamBootstrap : MonoBehaviour
    {
        public static bool Initialized { get; private set; }

        /// <summary>One line for menus: who is signed in, or why Steam is unavailable.</summary>
        public static string Status { get; private set; } = "Steam not started";

        private static SteamBootstrap s_Instance;

        // Fast Enter Play Mode skips domain reload, so statics must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Initialized = false;
            Status = "Steam not started";
            s_Instance = null;
        }

        private void Awake()
        {
            if (s_Instance != null)
            {
                Destroy(gameObject);
                return;
            }
            s_Instance = this;
            DontDestroyOnLoad(gameObject);

            ESteamAPIInitResult result;
            string error;
            try
            {
                if (!SteamAPI.IsSteamRunning())
                {
                    Fail("Steam isn't running. Start Steam and sign in for Steam play.");
                    return;
                }
                result = SteamAPI.InitEx(out error);
            }
            catch (System.DllNotFoundException)
            {
                Fail("Steamworks SDK libraries are missing. Import Steamworks SDK 1.65 from Project Settings > Steamworks.");
                return;
            }

            Initialized = result == ESteamAPIInitResult.k_ESteamAPIInitResult_OK;
            if (Initialized)
            {
                Status = "Signed in to Steam as " + SteamFriends.GetPersonaName();
            }
            else
            {
                Fail($"Steam failed to start ({result}): {error}");
            }
        }

        // A warning, not an error: without Steam the game still runs over LAN.
        private static void Fail(string message)
        {
            Status = message;
            Debug.LogWarning("[Steam] " + message);
        }

        private void OnDestroy()
        {
            if (s_Instance != this)
            {
                return;
            }
            s_Instance = null;

            if (Initialized)
            {
                SteamAPI.Shutdown();
                Initialized = false;
            }
        }
    }
}
