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
    /// In-game overlay: the crosshair and what Interact would do under it, the loot this player carries, and
    /// the pause menu (Esc) with invites and leaving. Co-op doesn't stop the world, so "pause" only frees the
    /// cursor and stops this player's input.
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
        private Label m_Prompt;
        private Label m_CarriedValuables;
        private Label m_CarriedBones;
        private VisualElement m_Bank;
        private Label m_BankTotals;
        private Label m_BankShovel;
        private TeamBank m_TeamBank;
        private NoiseMeter m_NoiseMeter;
        private VisualElement m_Noise;
        private VisualElement m_NoiseFill;
        private VisualElement m_NoiseThreshold;
        private float m_ShownNoise = -1f;
        private VisualElement m_Caught;
        private Label m_CaughtText;
        private float m_CaughtFadeAt = -1f;
        private DayNightCycle m_DayNight;
        private VisualElement m_Banner;
        private Label m_BannerTitle;
        private Label m_BannerText;
        private float m_BannerHideAt = -1f;
        private Label m_TimeText;
        private Button m_ToggleNight;
        private Interactor m_Interactor;
        private GraveField m_Field;
        private Digger m_Digger;
        private PlayerLoot m_Loot;
        private string m_InteractKey = "E";

        private void Awake()
        {
            m_Panel = GetComponent<PanelRenderer>();
            m_Panel.RegisterUIReloadCallback(OnUIReload);
            m_Cancel = InputSystem.actions.FindAction("UI/Cancel", true);
            var interact = InputSystem.actions.FindAction("Player/Interact", true);
            var key = interact.GetBindingDisplayString(InputBinding.MaskByGroup("Keyboard&Mouse"));
            if (!string.IsNullOrEmpty(key))
            {
                m_InteractKey = key;
            }
        }

        private void OnEnable()
        {
            m_Cancel.performed += OnCancel;
            PlayerCatch.LocalCaught += OnLocalCaught;
        }

        private void OnDisable()
        {
            m_Cancel.performed -= OnCancel;
            PlayerCatch.LocalCaught -= OnLocalCaught;
        }

        private void OnNightChanged(bool night)
        {
            if (m_Banner == null)
            {
                return;
            }
            m_BannerTitle.text = night ? "NIGHT FALLS" : "DAWN";
            m_BannerText.text = night ? "He hunts by night. He hears everything." : "He slows down by day.";
            m_Banner.EnableInClassList("hud-banner--night", night);
            m_Banner.AddToClassList("hud-banner--shown");
            m_BannerHideAt = Time.unscaledTime + 4f;
            if (IsPaused)
            {
                RefreshTime();
            }
        }

        private void OnToggleNight()
        {
            if (m_DayNight != null && m_DayNight.IsServer)
            {
                m_DayNight.ServerSetNight(!m_DayNight.IsNight);
            }
        }

        private void RefreshTime()
        {
            var cycle = m_DayNight != null && m_DayNight.IsSpawned ? m_DayNight : null;
            m_TimeText.EnableInClassList("hidden", cycle == null);
            m_ToggleNight.EnableInClassList("hidden", cycle == null || !cycle.IsServer);
            if (cycle == null)
            {
                return;
            }
            var left = Mathf.CeilToInt(cycle.SecondsLeft);
            var text = cycle.IsNight ? "Night" : "Day";
            if (cycle.AutoCycle)
            {
                text += $"  ·  {(cycle.IsNight ? "dawn" : "nightfall")} in {left / 60}:{left % 60:00}";
            }
            if (m_TimeText.text != text)
            {
                m_TimeText.text = text;
            }
            m_ToggleNight.text = cycle.IsNight ? "Make it day" : "Make it night";
        }

        private void OnLocalCaught(int droppedValuables, int droppedBones)
        {
            if (m_Caught == null)
            {
                return;
            }
            m_CaughtText.text = droppedValuables > 0 || droppedBones > 0
                ? "You dropped what you were carrying where he caught you."
                : "You wake in the shed.";
            m_Caught.AddToClassList("hud-caught--shown");
            m_CaughtFadeAt = Time.unscaledTime + 1.2f;
        }

        private void OnDestroy()
        {
            m_Panel.UnregisterUIReloadCallback(OnUIReload);
            if (m_DayNight != null)
            {
                m_DayNight.NightChanged -= OnNightChanged;
            }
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
            m_Prompt = root.Q<Label>("prompt");
            m_CarriedValuables = root.Q<Label>("carried-valuables");
            m_CarriedBones = root.Q<Label>("carried-bones");
            m_Bank = root.Q("bank");
            m_BankTotals = root.Q<Label>("bank-totals");
            m_BankShovel = root.Q<Label>("bank-shovel");
            m_Banner = root.Q("daynight-banner");
            m_BannerTitle = root.Q<Label>("daynight-title");
            m_BannerText = root.Q<Label>("daynight-text");
            m_TimeText = root.Q<Label>("time-text");
            m_ToggleNight = root.Q<Button>("toggle-night");
            m_ToggleNight.clicked += OnToggleNight;
            m_Caught = root.Q("caught");
            m_CaughtText = root.Q<Label>("caught-text");
            m_Noise = root.Q("noise");
            m_NoiseFill = root.Q("noise-fill");
            m_NoiseThreshold = root.Q("noise-threshold");

            m_Resume.clicked += Resume;
            m_Invite.clicked += OnInvite;
            m_Leave.clicked += OnLeave;

            SetPaused(IsPaused);
        }

        private void Update()
        {
            if (m_DayNight == null)
            {
                m_DayNight = FindAnyObjectByType<DayNightCycle>();
                if (m_DayNight != null)
                {
                    m_DayNight.NightChanged += OnNightChanged;
                }
            }
            if (m_BannerHideAt >= 0f && Time.unscaledTime >= m_BannerHideAt && m_Banner != null)
            {
                m_BannerHideAt = -1f;
                m_Banner.RemoveFromClassList("hud-banner--shown");
            }
            if (IsPaused && m_TimeText != null)
            {
                RefreshTime();
            }
            if (m_CaughtFadeAt >= 0f && Time.unscaledTime >= m_CaughtFadeAt && m_Caught != null)
            {
                m_CaughtFadeAt = -1f;
                m_Caught.RemoveFromClassList("hud-caught--shown");
            }

            // The player can spawn after the menu opened; keep its input in step.
            var player = PlayerController.Local;
            if (player != null && player.InputEnabled == IsPaused)
            {
                player.InputEnabled = !IsPaused;
            }
            if (player != null && m_Digger == null)
            {
                m_Digger = player.GetComponent<Digger>();
                m_Loot = player.GetComponent<PlayerLoot>();
                m_Interactor = player.GetComponent<Interactor>();
            }
            if (m_TeamBank == null)
            {
                m_TeamBank = FindAnyObjectByType<TeamBank>();
            }
            if (m_NoiseMeter == null)
            {
                m_NoiseMeter = FindAnyObjectByType<NoiseMeter>();
            }
            if (m_Field == null)
            {
                m_Field = FindAnyObjectByType<GraveField>();
            }
            if (Root != null)
            {
                RefreshAim(player != null);
                RefreshCarried(player != null);
                RefreshBank(player);
                RefreshNoise(player != null);
            }
            if (IsPaused)
            {
                RefreshPlayers();
            }
        }

        private void RefreshAim(bool hasPlayer)
        {
            var canDig = hasPlayer && m_Digger != null && m_Digger.Target != null;
            var open = hasPlayer && m_Loot != null && m_Field != null ? m_Loot.AimedOpenGrave : null;
            var state = open != null ? m_Field.GetState(open.Id) : default;

            string prompt = null;
            var quiet = false;
            var canUse = false;
            var interactable = hasPlayer && m_Interactor != null ? m_Interactor.Aimed : null;
            if (interactable != null)
            {
                prompt = interactable.GetPrompt(PlayerController.Local, out canUse);
                quiet = !canUse;
                if (prompt != null && canUse)
                {
                    prompt = $"<b>{m_InteractKey}</b>  {prompt}";
                }
            }
            else if (open != null && state.HasLoot)
            {
                var what = state.Loot == GraveLoot.Valuables
                    ? $"valuables (worth {state.Amount})"
                    : state.Amount == 1 ? "a bone" : $"{state.Amount} bones";
                prompt = $"<b>{m_InteractKey}</b>  Take {what}";
            }
            else if (open != null)
            {
                prompt = state.Loot == GraveLoot.Empty ? "Empty grave" : "Nothing left";
                quiet = true;
            }

            m_Crosshair.EnableInClassList("crosshair--target", canDig || canUse || (open != null && state.HasLoot));
            m_Prompt.EnableInClassList("hidden", prompt == null || IsPaused);
            m_Prompt.EnableInClassList("hud-prompt--quiet", quiet);
            if (prompt != null && m_Prompt.text != prompt)
            {
                m_Prompt.text = prompt;
            }
        }

        private void RefreshNoise(bool hasPlayer)
        {
            var meter = hasPlayer && m_NoiseMeter != null && m_NoiseMeter.IsSpawned ? m_NoiseMeter : null;
            m_Noise.EnableInClassList("hidden", meter == null);
            if (meter == null)
            {
                return;
            }
            var level = Mathf.Round(meter.Level);
            if (!Mathf.Approximately(level, m_ShownNoise))
            {
                m_ShownNoise = level;
                m_NoiseFill.style.width = Length.Percent(level / NoiseMeter.Max * 100f);
                m_NoiseThreshold.style.left = Length.Percent(meter.Threshold / NoiseMeter.Max * 100f);
            }
            m_Noise.EnableInClassList("hud-noise--loud", level >= meter.Threshold * 0.6f);
            m_Noise.EnableInClassList("hud-noise--alarm", meter.OverThreshold);
        }

        private void RefreshBank(PlayerController player)
        {
            var inShed = player != null && m_TeamBank != null && m_TeamBank.InBankArea(player.transform.position);
            m_Bank.EnableInClassList("hidden", !inShed || IsPaused);
            if (!inShed)
            {
                return;
            }
            var totals = $"Valuables {m_TeamBank.Valuables}   ·   Bones {m_TeamBank.Bones}";
            if (m_BankTotals.text != totals)
            {
                m_BankTotals.text = totals;
            }
            var shovel = $"Team shovel: {m_TeamBank.ShovelName}. Carried loot is banked when you come in here.";
            if (m_BankShovel.text != shovel)
            {
                m_BankShovel.text = shovel;
            }
        }

        private void RefreshCarried(bool hasPlayer)
        {
            var valuables = hasPlayer && m_Loot != null ? m_Loot.Valuables : 0;
            var bones = hasPlayer && m_Loot != null ? m_Loot.Bones : 0;
            SetLine(m_CarriedValuables, valuables == 0 ? "No valuables" : $"Valuables worth {valuables}", valuables == 0);
            SetLine(m_CarriedBones, bones == 0 ? "No bones" : bones == 1 ? "1 bone" : $"{bones} bones", bones == 0);
        }

        private static void SetLine(Label label, string text, bool empty)
        {
            if (label.text != text)
            {
                label.text = text;
            }
            label.EnableInClassList("hud-carried__line--empty", empty);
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
            RefreshTime();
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
