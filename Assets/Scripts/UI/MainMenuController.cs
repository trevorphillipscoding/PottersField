using PottersField.Networking;
using UnityEngine;
using UnityEngine.UIElements;

namespace PottersField.UI
{
    /// <summary>The title menu: host on Steam or the local network, join by address, quit.</summary>
    [RequireComponent(typeof(PanelRenderer))]
    [DisallowMultipleComponent]
    public sealed class MainMenuController : MonoBehaviour
    {
        private const string k_AddressPref = "pf.lastHostAddress";

        /// <summary>The menu's root element, for tests and Play-mode inspection.</summary>
        public VisualElement Root { get; private set; }

        private PanelRenderer m_Panel;
        private int m_UIVersion;
        private SessionManager m_Session;

        private Button m_HostSteam;
        private Button m_HostLan;
        private Button m_JoinLan;
        private Button m_Quit;
        private Button m_Cancel;
        private TextField m_Address;
        private Label m_HostSteamNote;
        private Label m_Error;
        private Label m_SteamStatus;
        private Label m_Version;
        private Label m_ConnectingText;
        private VisualElement m_Connecting;

        private void Awake()
        {
            m_Panel = GetComponent<PanelRenderer>();
            m_Panel.RegisterUIReloadCallback(OnUIReload);
        }

        private void OnEnable()
        {
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;
            m_Session = SessionManager.Instance;
            if (m_Session != null)
            {
                m_Session.Changed += Refresh;
            }
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Session != null)
            {
                m_Session.Changed -= Refresh;
            }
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

            m_HostSteam = root.Q<Button>("host-steam");
            m_HostLan = root.Q<Button>("host-lan");
            m_JoinLan = root.Q<Button>("join-lan");
            m_Quit = root.Q<Button>("quit");
            m_Cancel = root.Q<Button>("cancel");
            m_Address = root.Q<TextField>("address");
            m_HostSteamNote = root.Q<Label>("host-steam-note");
            m_Error = root.Q<Label>("error");
            m_SteamStatus = root.Q<Label>("steam-status");
            m_Version = root.Q<Label>("version");
            m_ConnectingText = root.Q<Label>("connecting-text");
            m_Connecting = root.Q("connecting");

            m_HostSteam.clicked += OnHostSteam;
            m_HostLan.clicked += OnHostLan;
            m_JoinLan.clicked += OnJoinLan;
            m_Quit.clicked += OnQuit;
            m_Cancel.clicked += OnCancel;
            m_Address.RegisterCallback<KeyDownEvent>(OnAddressKeyDown, TrickleDown.TrickleDown);
            m_Address.value = PlayerPrefs.GetString(k_AddressPref, "127.0.0.1");

            Refresh();
            (m_HostSteam.enabledSelf ? m_HostSteam : m_HostLan).Focus();
        }

        /// <summary>Shows the session's current state: what's available, any error, and the joining dialog.</summary>
        public void Refresh()
        {
            if (Root == null)
            {
                return;
            }

            var session = m_Session;
            var hasSession = session != null;
            var steam = hasSession && session.SteamAvailable;
            var connecting = hasSession && session.State == SessionState.Connecting;
            var error = hasSession ? session.LastError : null;

            m_HostSteam.SetEnabled(steam);
            m_HostLan.SetEnabled(hasSession);
            m_JoinLan.SetEnabled(hasSession);
            m_HostSteamNote.text = steam
                ? "Friends join from your invite in the Steam overlay."
                : "Steam isn't available, so only local network play works.";

            m_Error.text = error ?? string.Empty;
            m_Error.EnableInClassList("hidden", string.IsNullOrEmpty(error));

            m_Connecting.EnableInClassList("hidden", !connecting);
            if (connecting)
            {
                m_ConnectingText.text = session.Kind == SessionKind.Steam
                    ? "Joining your friend's game through Steam…"
                    : $"Connecting to {m_Address.value}…";
                m_Cancel.Focus();
            }

            m_SteamStatus.text = SteamBootstrap.Status;
            m_Version.text = $"Build {Application.version}  ·  netcode {SessionManager.ProtocolVersion}";
        }

        private void OnHostSteam()
        {
            if (m_Session != null)
            {
                m_Session.HostSteam();
            }
        }

        private void OnHostLan()
        {
            if (m_Session != null)
            {
                m_Session.HostLan();
            }
        }

        private void OnJoinLan()
        {
            if (m_Session == null)
            {
                return;
            }
            PlayerPrefs.SetString(k_AddressPref, m_Address.value.Trim());
            m_Session.JoinLan(m_Address.value);
        }

        private void OnCancel()
        {
            if (m_Session != null)
            {
                m_Session.Leave();
            }
        }

        private void OnAddressKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                OnJoinLan();
                evt.StopPropagation();
            }
        }

        private static void OnQuit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
