using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PottersField.Gameplay;
using PottersField.Networking;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace PottersField.UI
{
    /// <summary>
    /// In-game overlay: the crosshair, and the pause menu (Esc) with invites and leaving. Co-op doesn't
    /// stop the world, so "pause" only frees the cursor and stops this player's input.
    /// </summary>
    [RequireComponent(typeof(PanelRenderer))]
    [DisallowMultipleComponent]
    public sealed class GameOverlayController : MonoBehaviour
    {
        /// <summary>The overlay's root element, for tests and Play-mode inspection.</summary>
        public VisualElement Root { get; private set; }

        public bool IsPaused { get; private set; }

        private PanelRenderer m_Panel;
        private int m_UIVersion;
        private InputAction m_Cancel;

        private VisualElement m_Pause;
        private VisualElement m_Crosshair;
        private Label m_SessionText;
        private Label m_PlayersText;
        private Button m_Resume;
        private Button m_Invite;
        private Button m_Leave;
        private GraveField m_Field;
        private Digger m_Digger;

        private void Awake()
        {
            m_Panel = GetComponent<PanelRenderer>();
            m_Panel.RegisterUIReloadCallback(OnUIReload);
            m_Cancel = InputSystem.actions.FindAction("UI/Cancel", true);
        }

        private void OnEnable()
        {
            m_Cancel.performed += OnCancel;
        }

        private void OnDisable()
        {
            m_Cancel.performed -= OnCancel;
        }

        private void OnDestroy()
        {
            m_Panel.UnregisterUIReloadCallback(OnUIReload);
        }

        private void OnUIReload(PanelRenderer panel, VisualElement root, int version)
        {
            if (m_UIVersion == version)
            {
                return;
            }
            m_UIVersion = version;
            Root = root;

            m_Pause = root.Q("pause");
            m_Crosshair = root.Q("crosshair");
            m_SessionText = root.Q<Label>("session-text");
            m_PlayersText = root.Q<Label>("players-text");
            m_Resume = root.Q<Button>("resume");
            m_Invite = root.Q<Button>("invite");
            m_Leave = root.Q<Button>("leave");

            m_Resume.clicked += Resume;
            m_Invite.clicked += OnInvite;
            m_Leave.clicked += OnLeave;

            SetPaused(IsPaused);
        }

        private void Update()
        {
            // The player can spawn after the menu opened; keep its input in step.
            var player = PlayerController.Local;
            if (player != null && player.InputEnabled == IsPaused)
            {
                player.InputEnabled = !IsPaused;
            }
            if (m_Crosshair != null)
            {
                if (player != null && m_Digger == null)
                {
                    m_Digger = player.GetComponent<Digger>();
                }
                m_Crosshair.EnableInClassList("crosshair--target", player != null && m_Digger != null && m_Digger.Target != null);
            }
            if (IsPaused)
            {
                RefreshPlayers();
            }
        }

        public void Pause() => SetPaused(true);

        public void Resume() => SetPaused(false);

        private void SetPaused(bool paused)
        {
            IsPaused = paused;
            if (Root == null)
            {
                return;
            }

            m_Pause.EnableInClassList("hidden", !paused);
            m_Crosshair.EnableInClassList("hidden", paused);
            if (!paused)
            {
                return;
            }

            var session = SessionManager.Instance;
            var net = NetworkManager.Singleton;
            var hosting = net != null && net.IsServer;
            m_SessionText.text = DescribeSession(session, hosting);
            m_Invite.EnableInClassList("hidden", session == null || !session.CanInviteFriends);
            m_Leave.text = hosting ? "End game for everyone" : "Leave game";
            RefreshPlayers();
            m_Resume.Focus();
        }

        private void RefreshPlayers()
        {
            var net = NetworkManager.Singleton;
            var count = net == null ? 0 : net.IsServer ? net.ConnectedClientsIds.Count : CountPlayers();
            if (m_Field == null)
            {
                m_Field = FindAnyObjectByType<GraveField>();
            }
            // The seed reproduces this graveyard's layout, so it's worth quoting in a bug report.
            var seed = m_Field != null && m_Field.Seed != 0 ? $"  ·  Graveyard seed {m_Field.Seed}" : "";
            m_PlayersText.text = $"Players {count} / {SessionManager.MaxPlayers}{seed}";
        }

        // A client doesn't see the connection list, but it sees every spawned player.
        private static int CountPlayers()
        {
            var count = 0;
            foreach (var player in FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude))
            {
                if (player.IsSpawned)
                {
                    count++;
                }
            }
            return count;
        }

        private static string DescribeSession(SessionManager session, bool hosting)
        {
            if (session == null)
            {
                return string.Empty;
            }
            if (session.Kind == SessionKind.Steam)
            {
                return hosting ? "You're hosting on Steam." : "You're in a friend's Steam game.";
            }
            if (!hosting)
            {
                return "You're in a game on the local network.";
            }

            var addresses = LocalAddresses();
            return addresses.Count == 0
                ? $"You're hosting on this network (port {SessionManager.DefaultPort})."
                : $"You're hosting. Friends on your network join at {string.Join(" or ", addresses)}.";
        }

        private static List<string> LocalAddresses()
        {
            var result = new List<string>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }
                    foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                    {
                        var address = unicast.Address;
                        if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                        {
                            result.Add(address.ToString());
                        }
                    }
                }
            }
            catch (NetworkInformationException)
            {
                // No address to show; the port line still helps.
            }
            return result;
        }

        private void OnCancel(InputAction.CallbackContext context)
        {
            SetPaused(!IsPaused);
        }

        private static void OnInvite()
        {
            var session = SessionManager.Instance;
            if (session != null)
            {
                session.InviteFriends();
            }
        }

        private void OnLeave()
        {
            SetPaused(false);
            var session = SessionManager.Instance;
            if (session != null)
            {
                session.Leave();
            }
        }
    }
}
