using System;
using System.Threading.Tasks;
using Unity.Steamworks.Interop;
using UnityEngine;

namespace PottersField.Networking
{
    /// <summary>
    /// The Steam lobby that carries a hosted game: friends see it in their friends list, get invites
    /// through the Steam overlay, and read the host's SteamID from it to connect.
    /// </summary>
    /// <remarks>
    /// Joining from Steam arrives two ways: <see cref="GameLobbyJoinRequested_t"/> when the game is already
    /// running, or a <c>+connect_lobby &lt;id&gt;</c> launch argument when Steam starts the game for the invite.
    /// Both raise <see cref="JoinRequested"/>.
    /// </remarks>
    [DisallowMultipleComponent]
    public sealed class SteamLobby : MonoBehaviour
    {
        private const string k_HostKey = "pf_host";
        private const string k_VersionKey = "pf_version";

        /// <summary>The lobby this player is in, or default when not in one.</summary>
        public CSteamID CurrentLobby { get; private set; }

        public bool InLobby => CurrentLobby.IsValid();

        /// <summary>Raised with a lobby ID when the player accepts an invite or joins a friend from Steam.</summary>
        public event Action<CSteamID> JoinRequested;

        private bool m_Subscribed;

        private void Start()
        {
            if (!SteamBootstrap.Initialized)
            {
                return;
            }

            SteamCallbacks.Subscribe<GameLobbyJoinRequested_t>(OnGameLobbyJoinRequested);
            m_Subscribed = true;

            if (TryGetLaunchLobby(out var lobby))
            {
                JoinRequested?.Invoke(lobby);
            }
        }

        private void OnDestroy()
        {
            if (m_Subscribed)
            {
                SteamCallbacks.Unsubscribe<GameLobbyJoinRequested_t>(OnGameLobbyJoinRequested);
                m_Subscribed = false;
            }
            Leave();
        }

        /// <summary>Creates a friends-only lobby that points at this player as the host.</summary>
        /// <returns>An error message, or null on success.</returns>
        public async Task<string> CreateAsync(int maxMembers, string protocolVersion)
        {
            Leave();
            LobbyCreated_t created;
            try
            {
                created = await SteamMatchmaking.CreateLobbyAsync(ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers);
            }
            catch (Exception e) when (e is SteamCallResultException || e is TaskCanceledException)
            {
                return "Couldn't create a Steam lobby: " + e.Message;
            }

            if (created.m_eResult != EResult.k_EResultOK)
            {
                return "Couldn't create a Steam lobby: " + created.m_eResult;
            }

            CurrentLobby = new CSteamID(created.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyData(CurrentLobby, k_HostKey, SteamUser.GetSteamID().ConvertToUint64().ToString());
            SteamMatchmaking.SetLobbyData(CurrentLobby, k_VersionKey, protocolVersion);
            SteamMatchmaking.SetLobbyJoinable(CurrentLobby, true);
            return null;
        }

        /// <summary>Joins a lobby and reads the host's SteamID from it.</summary>
        /// <returns>The host's SteamID64, or 0 with an error message.</returns>
        public async Task<(ulong host, string error)> JoinAsync(CSteamID lobby, string protocolVersion)
        {
            Leave();
            LobbyEnter_t entered;
            try
            {
                entered = await SteamMatchmaking.JoinLobbyAsync(lobby);
            }
            catch (Exception e) when (e is SteamCallResultException || e is TaskCanceledException)
            {
                return (0, "Couldn't join the Steam lobby: " + e.Message);
            }

            if (entered.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                return (0, "Couldn't join the Steam lobby: " + (EChatRoomEnterResponse)entered.m_EChatRoomEnterResponse);
            }

            CurrentLobby = new CSteamID(entered.m_ulSteamIDLobby);

            var version = SteamMatchmaking.GetLobbyData(CurrentLobby, k_VersionKey);
            if (version != protocolVersion)
            {
                Leave();
                return (0, $"That game is running a different version ({version}).");
            }

            if (!ulong.TryParse(SteamMatchmaking.GetLobbyData(CurrentLobby, k_HostKey), out var host) || host == 0)
            {
                host = SteamMatchmaking.GetLobbyOwner(CurrentLobby).ConvertToUint64();
            }
            return (host, null);
        }

        /// <summary>Opens the Steam overlay's invite dialog for the current lobby.</summary>
        public bool OpenInviteDialog()
        {
            if (!InLobby)
            {
                return false;
            }
            SteamFriends.ActivateGameOverlayInviteDialog(CurrentLobby);
            return true;
        }

        public void Leave()
        {
            if (!InLobby)
            {
                return;
            }
            if (SteamBootstrap.Initialized)
            {
                SteamMatchmaking.LeaveLobby(CurrentLobby);
            }
            CurrentLobby = default;
        }

        private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t request)
        {
            JoinRequested?.Invoke(request.m_steamIDLobby);
        }

        private static bool TryGetLaunchLobby(out CSteamID lobby)
        {
            lobby = default;
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out var id) && id != 0)
                {
                    lobby = new CSteamID(id);
                    return true;
                }
            }
            return false;
        }
    }
}
