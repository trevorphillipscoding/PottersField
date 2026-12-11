// GENERATED. Do not edit by hand.
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX
public static class SteamworksRuntimeSettings
{
    public const uint AppId = 480;
    public const string SteamAppIdFileCreation = "DevelopmentBuildOnly";

#if ENABLE_RESTART_STEAM_APP_HOOK && !UNITY_EDITOR && !UNITY_SERVER
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    static void RestartThroughSteamIfNecessary()
    {
        if (Unity.Steamworks.Interop.SteamAPI.RestartAppIfNecessary(new Unity.Steamworks.Interop.AppId_t(AppId)))
        {
            UnityEngine.Debug.Log($"[Steamworks] Relaunching the application with AppID {AppId} through Steam.");
            UnityEngine.Application.Quit();
        }
    }
#endif
}
#endif
