using System;
using System.Text;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Scripting.LifecycleManagement;
using Unity.Steamworks.Interop;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PottersField.Networking
{
    public enum SessionState
    {
        /// <summary>In the menu, not connected.</summary>
        Offline,
        /// <summary>Hosting or joining, not in the game yet.</summary>
        Connecting,
        /// <summary>In a running game.</summary>
        InGame,
    }

    public enum SessionKind
    {
        None,
        /// <summary>Unity Transport over UDP: same PC or local network.</summary>
        Lan,
        /// <summary>Steam networking, joined through a Steam lobby invite.</summary>
        Steam,
    }

    /// <summary>
    /// The one place that starts and stops a co-op game: picks the transport, hosts or joins, checks
    /// who may connect, moves everyone into the graveyard and back to the menu.
    /// </summary>
    /// <remarks>
    /// Lives on the NetworkManager object in the Boot scene, which persists for the whole run. Menus and
    /// gameplay talk to it through <see cref="Instance"/>.
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkManager))]
    [NoAutoStaticsCleanup] // Instance is reset explicitly in ResetStatics.
    public sealed class SessionManager : MonoBehaviour
    {
        public const int MaxPlayers = 4;
        public const ushort DefaultPort = 7777;

        /// <summary>Sent when joining; a host refuses players on another version. Bump when netcode changes.</summary>
        public const string ProtocolVersion = "m1.1";

        [SerializeField] private string m_MenuScene = "MainMenu";
        [SerializeField] private string m_GameScene = "Graveyard";
        [SerializeField] private UnityTransport m_LanTransport;
        [SerializeField] private SteamTransport m_SteamTransport;
        [SerializeField] private SteamLobby m_SteamLobby;

        public static SessionManager Instance { get; private set; }

        public SessionState State { get; private set; }
        public SessionKind Kind { get; private set; }

        /// <summary>What went wrong last, for the menu to show. Cleared when a new game starts.</summary>
        public string LastError { get; private set; }

        public bool SteamAvailable => SteamBootstrap.Initialized;
        public bool CanInviteFriends => Kind == SessionKind.Steam && m_SteamLobby != null && m_SteamLobby.InLobby;
        public string MenuScene => m_MenuScene;
        public string GameScene => m_GameScene;

        /// <summary>Raised whenever <see cref="State"/>, <see cref="Kind"/> or <see cref="LastError"/> changes.</summary>
        public event Action Changed;

        private NetworkManager m_Net;
        private bool m_ReturnToMenuQueued;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Instance = null;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            m_Net = GetComponent<NetworkManager>();
        }

        private void Start()
        {
            // The Boot scene (build index 0) only holds this object; carry on to the menu.
            if (SceneManager.GetActiveScene().buildIndex == 0)
            {
                SceneManager.LoadScene(m_MenuScene, LoadSceneMode.Single);
            }
        }

        private void OnEnable()
        {
            m_Net.ConnectionApprovalCallback = ApproveConnection;
            m_Net.OnClientConnectedCallback += OnClientConnected;
            m_Net.OnClientDisconnectCallback += OnClientDisconnected;
            m_Net.OnClientStopped += OnStopped;
            m_Net.OnServerStopped += OnStopped;
            m_Net.OnTransportFailure += OnTransportFailure;
            if (m_SteamLobby != null)
            {
                m_SteamLobby.JoinRequested += OnSteamJoinRequested;
            }
        }

        private void OnDisable()
        {
            if (m_Net.ConnectionApprovalCallback == ApproveConnection)
            {
                m_Net.ConnectionApprovalCallback = null;
            }
            m_Net.OnClientConnectedCallback -= OnClientConnected;
            m_Net.OnClientDisconnectCallback -= OnClientDisconnected;
            m_Net.OnClientStopped -= OnStopped;
            m_Net.OnServerStopped -= OnStopped;
            m_Net.OnTransportFailure -= OnTransportFailure;
            if (m_SteamLobby != null)
            {
                m_SteamLobby.JoinRequested -= OnSteamJoinRequested;
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        // ---------------------------------------------------------------- Starting

        /// <summary>Hosts over UDP on this PC and the local network.</summary>
        public bool HostLan(ushort port = DefaultPort)
        {
            if (!BeginStart(SessionKind.Lan))
            {
                return false;
            }
            m_LanTransport.SetConnectionData("127.0.0.1", port, "0.0.0.0");
            return FinishHost();
        }

        /// <summary>Joins a game hosted over UDP at an IPv4 address.</summary>
        public bool JoinLan(string address, ushort port = DefaultPort)
        {
            address = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
            if (!System.Net.IPAddress.TryParse(address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                LastError = $"\"{address}\" isn't an IPv4 address, like 192.168.1.20.";
                Changed?.Invoke();
                return false;
            }
            if (!BeginStart(SessionKind.Lan))
            {
                return false;
            }
            m_LanTransport.SetConnectionData(address, port);
            return FinishJoin();
        }

        /// <summary>Hosts over Steam and opens a friends-only lobby so friends can be invited.</summary>
        public async void HostSteam()
        {
            if (!SteamAvailable)
            {
                Fail(SteamBootstrap.Status);
                return;
            }
            if (!BeginStart(SessionKind.Steam) || !FinishHost())
            {
                return;
            }

            var error = await m_SteamLobby.CreateAsync(MaxPlayers, ProtocolVersion);
            if (error != null && State != SessionState.Offline)
            {
                // The game keeps running; only Steam invites are lost.
                LastError = error + " Friends can't be invited to this game.";
                Changed?.Invoke();
            }
        }

        /// <summary>Joins the game behind a Steam lobby, as when a friend's invite is accepted.</summary>
        public async void JoinSteam(CSteamID lobby)
        {
            if (!SteamAvailable)
            {
                Fail(SteamBootstrap.Status);
                return;
            }
            if (!BeginStart(SessionKind.Steam))
            {
                return;
            }

            var (host, error) = await m_SteamLobby.JoinAsync(lobby, ProtocolVersion);
            if (State != SessionState.Connecting)
            {
                return; // Cancelled while waiting for Steam.
            }
            if (error != null)
            {
                Fail(error);
                return;
            }
            m_SteamTransport.HostSteamId = host;
            FinishJoin();
        }

        /// <summary>Opens the Steam overlay to invite friends into this game.</summary>
        public bool InviteFriends() => CanInviteFriends && m_SteamLobby.OpenInviteDialog();

        /// <summary>Leaves the game (a host ends it for everyone) and returns to the menu.</summary>
        public void Leave()
        {
            if (State == SessionState.Offline)
            {
                return;
            }
            LastError = null;
            Stop();
        }

        private bool BeginStart(SessionKind kind)
        {
            if (State != SessionState.Offline || m_Net.IsListening || m_Net.ShutdownInProgress)
            {
                Debug.LogWarning("[Session] Already in a game; leave it first.");
                return false;
            }

            Kind = kind;
            State = SessionState.Connecting;
            LastError = null;
            m_Net.NetworkConfig.NetworkTransport = kind == SessionKind.Steam ? m_SteamTransport : m_LanTransport;
            m_Net.NetworkConfig.ConnectionApproval = true;
            m_Net.NetworkConfig.ConnectionData = Encoding.UTF8.GetBytes(ProtocolVersion);
            Changed?.Invoke();
            return true;
        }

        private bool FinishHost()
        {
            if (!m_Net.StartHost())
            {
                Fail(Kind == SessionKind.Lan
                    ? "Couldn't host: the port may be in use by another game."
                    : "Couldn't host over Steam.");
                return false;
            }

            var status = m_Net.SceneManager.LoadScene(m_GameScene, LoadSceneMode.Single);
            if (status != SceneEventProgressStatus.Started)
            {
                Fail($"Couldn't load {m_GameScene}: {status}");
                return false;
            }
            State = SessionState.InGame;
            Changed?.Invoke();
            return true;
        }

        private bool FinishJoin()
        {
            if (!m_Net.StartClient())
            {
                Fail("Couldn't start connecting.");
                return false;
            }
            return true;
        }

        // ---------------------------------------------------------------- Netcode callbacks

        private void ApproveConnection(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            // Players spawn when the graveyard has loaded for them (PlayerSpawner), not at approval.
            response.CreatePlayerObject = false;

            if (request.ClientNetworkId == NetworkManager.ServerClientId)
            {
                response.Approved = true;
                return;
            }

            var version = request.Payload == null ? string.Empty : Encoding.UTF8.GetString(request.Payload);
            if (version != ProtocolVersion)
            {
                response.Approved = false;
                response.Reason = $"Version mismatch: the host runs {ProtocolVersion}, you run {version}.";
                return;
            }

            if (m_Net.ConnectedClientsIds.Count >= MaxPlayers)
            {
                response.Approved = false;
                response.Reason = $"That game is full ({MaxPlayers} players).";
                return;
            }

            response.Approved = true;
        }

        private void OnClientConnected(ulong clientId)
        {
            if (!m_Net.IsServer && clientId == m_Net.LocalClientId && State == SessionState.Connecting)
            {
                State = SessionState.InGame;
                Changed?.Invoke();
            }
        }

        private void OnClientDisconnected(ulong clientId)
        {
            // A server sees every client leave; a client only cares about losing its own connection,
            // and not when it chose to leave.
            if (m_Net.IsServer || State == SessionState.Offline || (clientId != m_Net.LocalClientId && m_Net.IsConnectedClient))
            {
                return;
            }

            LastError = DescribeDisconnect(m_Net.DisconnectReason, State == SessionState.Connecting);
            Stop();
        }

        private static string DescribeDisconnect(string reason, bool wasConnecting)
        {
            if (string.IsNullOrEmpty(reason) || reason.Contains("[Disconnect Event]"))
            {
                return wasConnecting ? "Couldn't reach the host." : "Lost connection to the host.";
            }
            if (reason.Contains("host shutting down"))
            {
                return "The host ended the game.";
            }
            return reason; // Our own approval messages (full, version) are already readable.
        }

        private void OnTransportFailure()
        {
            Fail("The network connection failed.");
        }

        private void OnStopped(bool wasHost)
        {
            if (!m_ReturnToMenuQueued)
            {
                return;
            }
            m_ReturnToMenuQueued = false;
            if (SceneManager.GetActiveScene().name != m_MenuScene)
            {
                SceneManager.LoadScene(m_MenuScene, LoadSceneMode.Single);
            }
        }

        private void OnSteamJoinRequested(CSteamID lobby)
        {
            if (State != SessionState.Offline)
            {
                Debug.LogWarning("[Session] Ignored a Steam invite: leave this game first.");
                return;
            }
            JoinSteam(lobby);
        }

        // ---------------------------------------------------------------- Stopping

        private void Fail(string message)
        {
            Debug.LogWarning("[Session] " + message);
            LastError = message;
            Stop();
        }

        private void Stop()
        {
            if (m_SteamLobby != null)
            {
                m_SteamLobby.Leave();
            }

            var wasRunning = m_Net.IsListening || m_Net.ShutdownInProgress;
            State = SessionState.Offline;
            Kind = SessionKind.None;

            if (wasRunning)
            {
                // Return to the menu once NGO reports the shutdown finished.
                m_ReturnToMenuQueued = true;
                if (!m_Net.ShutdownInProgress)
                {
                    m_Net.Shutdown();
                }
            }
            else if (SceneManager.GetActiveScene().name != m_MenuScene && SceneManager.GetActiveScene().buildIndex > 0)
            {
                SceneManager.LoadScene(m_MenuScene, LoadSceneMode.Single);
            }
            Changed?.Invoke();
        }
    }
}
