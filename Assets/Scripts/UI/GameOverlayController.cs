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
    /// the pause menu (Esc) with invites and leaving, and the fence's shop. Co-op doesn't stop the world, so a
    /// menu only frees the cursor and stops this player's input.
    /// </summary>
    [RequireComponent(typeof(PanelRenderer))]
    [DisallowMultipleComponent]
    public sealed class GameOverlayController : MonoBehaviour
    {
        /// <summary>The overlay's root element, for tests and Play-mode inspection.</summary>
        public VisualElement Root { get; private set; }

        public bool IsPaused { get; private set; }

        /// <summary>Whether the fence's shop is open on this machine.</summary>
        public bool IsShopOpen { get; private set; }

        /// <summary>Whether the coachman's travel screen is open on this machine.</summary>
        public bool IsCoachOpen { get; private set; }

        /// <summary>A menu (pause, shop or travel) has the cursor and this player's input.</summary>
        public bool IsMapOpen { get; private set; }

        public bool IsTuningOpen { get; private set; }

        public bool InMenu => IsPaused || IsShopOpen || IsCoachOpen || IsMapOpen || IsTuningOpen;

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
        private Label m_CarriedLoad;
        private VisualElement m_Carried;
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
        private VisualElement m_Shop;
        private Label m_ShopBank;
        private ScrollView m_ShopList;
        private Label m_ShopStatus;
        private Button m_ShopClose;
        private Fence m_ShopFence;
        private int[] m_ShopLevels = System.Array.Empty<int>();
        private int m_ShopSignature;
        private VisualElement m_Tuning;
        private ScrollView m_TuningBody;
        private HostTuning m_Tuner;
        private Label m_TuningRun;
        private Label m_TuningPurchases;
        private Button m_TuningNight;
        private Button m_TuningKeeper;
        private float m_TuningRefreshAt;
        private VisualElement m_MapDialog;
        private VisualElement m_MapImage;
        private Label m_MapSummary;
        private ShedMap m_Map;
        private readonly System.Collections.Generic.Dictionary<ulong, VisualElement> m_MapPlayers = new();
        private VisualElement m_CoachDialog;
        private Label m_CoachBank;
        private ScrollView m_CoachList;
        private Button m_CoachClose;
        private Coachman m_CoachTarget;
        private Coachman m_Coachman;
        private int m_CoachSignature;
        private Button m_Whistle;
        private Button m_CallMachine;
        private DiggingMachine m_Machine;
        private Finders m_Finders;
        private VisualElement m_FindersPanel;
        private VisualElement m_DetectorRow;
        private VisualElement m_DetectorFill;
        private Label m_RadarText;
        private string m_RadarKey = "R";
        private string m_LanternKey = "F";
        private VisualElement m_LanternFill;
        private Label m_LanternLabel;
        private Label m_LanternHint;
        private string m_RadarResult;
        private float m_RadarResultUntil;
        private string m_JumpKey = "Space";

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
            var lanternKey = InputSystem.actions.FindAction("Player/Lantern", true).GetBindingDisplayString(InputBinding.MaskByGroup("Keyboard&Mouse"));
            if (!string.IsNullOrEmpty(lanternKey))
            {
                m_LanternKey = lanternKey;
            }
            var radarKey = InputSystem.actions.FindAction("Player/Radar", true).GetBindingDisplayString(InputBinding.MaskByGroup("Keyboard&Mouse"));
            if (!string.IsNullOrEmpty(radarKey))
            {
                m_RadarKey = radarKey;
            }
            var jump = InputSystem.actions.FindAction("Player/Jump", true).GetBindingDisplayString(InputBinding.MaskByGroup("Keyboard&Mouse"));
            if (!string.IsNullOrEmpty(jump))
            {
                m_JumpKey = jump;
            }
        }

        private void OnEnable()
        {
            m_Cancel.performed += OnCancel;
            PlayerCatch.LocalCaught += OnLocalCaught;
            Fence.ShopRequested += OpenShop;
            ShedMap.MapRequested += OpenMap;
            Coachman.TravelRequested += OpenCoach;
        }

        private void OnDisable()
        {
            m_Cancel.performed -= OnCancel;
            PlayerCatch.LocalCaught -= OnLocalCaught;
            Fence.ShopRequested -= OpenShop;
            ShedMap.MapRequested -= OpenMap;
            Coachman.TravelRequested -= OpenCoach;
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
            if (m_Finders != null)
            {
                m_Finders.RadarAnswered -= OnRadarAnswered;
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
            m_CarriedLoad = root.Q<Label>("carried-load");
            m_Carried = root.Q("carried");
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

            m_Shop = root.Q("shop");
            m_ShopBank = root.Q<Label>("shop-bank");
            m_ShopList = root.Q<ScrollView>("shop-list");
            m_ShopStatus = root.Q<Label>("shop-status");
            m_ShopClose = root.Q<Button>("shop-close");
            m_ShopClose.clicked += CloseShop;

            m_Tuning = root.Q("tuning");
            m_TuningBody = root.Q<ScrollView>("tuning-body");
            m_MapDialog = root.Q("map");
            m_MapImage = root.Q("map-image");
            m_MapSummary = root.Q<Label>("map-summary");
            root.Q<Button>("map-close").clicked += CloseMap;
            m_CoachDialog = root.Q("coach");
            m_CoachBank = root.Q<Label>("coach-bank");
            m_CoachList = root.Q<ScrollView>("coach-list");
            m_CoachClose = root.Q<Button>("coach-close");
            m_CoachClose.clicked += CloseCoach;
            m_Whistle = root.Q<Button>("whistle");
            m_Whistle.clicked += OnWhistle;
            m_FindersPanel = root.Q("finders");
            m_DetectorRow = root.Q("detector");
            m_DetectorFill = root.Q("detector-fill");
            m_RadarText = root.Q<Label>("radar");
            m_LanternFill = root.Q("lantern-fill");
            m_LanternLabel = root.Q<Label>("lantern-label");
            m_LanternHint = root.Q<Label>("lantern-hint");
            m_CallMachine = root.Q<Button>("call-machine");
            m_CallMachine.clicked += OnCallMachine;

            SetPaused(IsPaused);
            ShowShop(IsShopOpen);
            ShowCoach(IsCoachOpen);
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
            if (player != null && player.InputEnabled == InMenu)
            {
                player.InputEnabled = !InMenu;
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
            if (m_Coachman == null)
            {
                m_Coachman = FindAnyObjectByType<Coachman>();
            }
            if (m_Machine == null)
            {
                m_Machine = FindAnyObjectByType<DiggingMachine>();
            }
            if (m_Finders == null)
            {
                m_Finders = FindAnyObjectByType<Finders>();
                if (m_Finders != null)
                {
                    m_Finders.RadarAnswered += OnRadarAnswered;
                }
            }
            if (Root != null)
            {
                RefreshAim(player != null);
                RefreshCarried(player != null);
                RefreshBank(player);
                RefreshNoise(player != null);
                RefreshFinders(player);
            }
            if (IsPaused)
            {
                RefreshPlayers();
                RefreshWhistle();
                RefreshCallMachine();
            }
            if (IsShopOpen)
            {
                RefreshShop(player);
            }
            if (IsMapOpen)
            {
                RefreshMap(player);
            }
            var f1 = Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame;
            if (f1 && HostTuning.IsHost && player != null && !IsPaused)
            {
                SetTuningOpen(!IsTuningOpen);
            }
            else if (IsTuningOpen && (!HostTuning.IsHost || player == null))
            {
                // The game ended (or we were never the host): the panel goes with it.
                SetTuningOpen(false);
            }
            if (IsTuningOpen)
            {
                RefreshTuning();
            }
            if (IsCoachOpen)
            {
                RefreshCoach(player);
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
            if (m_Coachman != null && m_Coachman.LocalRiding)
            {
                var where = m_Coachman.DestinationName ?? "the next stop";
                prompt = m_Coachman.CurrentPhase == Coachman.Phase.Boarding
                    ? $"Leaving for {where} in {Mathf.CeilToInt(m_Coachman.SecondsToDeparture)} s  ·  <b>{m_JumpKey}</b> to get off"
                    : $"Riding to {where}  ·  <b>{m_JumpKey}</b> to jump off";
                canDig = false;
                open = null;
            }
            else if (interactable != null)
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
            else if (canDig && m_Field != null)
            {
                // How the tool tier pays off: fewer strikes per grave.
                var id = m_Digger.Target.Id;
                var left = Mathf.CeilToInt((m_Field.GetDepthToOpen(id) - m_Field.GetState(id).Depth) / (float)Mathf.Max(1, m_Digger.Power));
                prompt = $"{(m_Digger.AutoDig ? "Hold" : "Click")} to dig  ·  {left} {(left == 1 ? "strike" : "strikes")} left";
                if (m_Finders != null && m_Finders.IsMarkedEmpty(id))
                {
                    prompt = $"The radar says it's empty  ·  {prompt}";
                }
                quiet = true;
            }

            m_Crosshair.EnableInClassList("crosshair--target", canDig || canUse || (open != null && state.HasLoot));
            m_Prompt.EnableInClassList("hidden", prompt == null || InMenu);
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
            m_Bank.EnableInClassList("hidden", !inShed || InMenu);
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

            // The soft cap: how full the sack is, and what being over it costs.
            var load = hasPlayer && m_Loot != null ? m_Loot.Load : 0;
            var capacity = hasPlayer && m_Loot != null ? m_Loot.Capacity : 0;
            var heavy = load > capacity && capacity > 0;
            var text = heavy
                ? $"Load {load} / {capacity}  ·  {Mathf.RoundToInt(m_Loot.SpeedMultiplier * 100f)}% speed, rattling"
                : $"Load {load} / {capacity}";
            SetLine(m_CarriedLoad, text, load == 0);
            m_CarriedLoad.EnableInClassList("hud-carried__line--heavy", heavy);
            m_Carried.EnableInClassList("hud-carried--heavy", heavy);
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
            if (paused && IsShopOpen)
            {
                CloseShop();
            }
            if (paused && IsCoachOpen)
            {
                CloseCoach();
            }
            if (paused && IsMapOpen)
            {
                CloseMap();
            }
            if (paused && IsTuningOpen)
            {
                SetTuningOpen(false);
            }
            IsPaused = paused;
            if (Root == null)
            {
                return;
            }

            m_Pause.EnableInClassList("hidden", !paused);
            m_Crosshair.EnableInClassList("hidden", InMenu);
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
            RefreshWhistle();
            RefreshCallMachine();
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
            if (IsShopOpen)
            {
                CloseShop();
                return;
            }
            if (IsCoachOpen)
            {
                CloseCoach();
                return;
            }
            if (IsMapOpen)
            {
                CloseMap();
                return;
            }
            if (IsTuningOpen)
            {
                SetTuningOpen(false);
                return;
            }
            SetPaused(!IsPaused);
        }

        // ------------------------------------------------------------------ host tuning (F1)

        public void SetTuningOpen(bool open)
        {
            if (open)
            {
                m_Tuner ??= FindAnyObjectByType<HostTuning>();
                if (m_Tuner == null || !HostTuning.IsHost)
                {
                    return;
                }
                BuildTuning();
            }
            IsTuningOpen = open;
            if (Root == null)
            {
                return;
            }
            m_Tuning.EnableInClassList("hidden", !open);
            m_Crosshair.EnableInClassList("hidden", InMenu);
        }

        private void BuildTuning()
        {
            var tuner = m_Tuner;
            m_TuningBody.Clear();
            void Heading(string text) => m_TuningBody.Add(MakeLabel(text, "tuning-heading"));
            VisualElement Row()
            {
                var row = new VisualElement();
                row.AddToClassList("tuning-row");
                m_TuningBody.Add(row);
                return row;
            }
            Button Add(VisualElement row, string text, System.Action action)
            {
                var button = new Button(action) { text = text };
                button.AddToClassList("pf-button");
                button.AddToClassList("tuning-button");
                row.Add(button);
                return button;
            }

            Heading("This run");
            m_TuningRun = MakeLabel(string.Empty, "tuning-line");
            m_TuningBody.Add(m_TuningRun);
            Heading("Upgrades bought");
            m_TuningPurchases = MakeLabel(string.Empty, "tuning-line");
            m_TuningPurchases.AddToClassList("tuning-line--dim");
            m_TuningBody.Add(m_TuningPurchases);

            Heading("Bank");
            var bank = Row();
            Add(bank, "+500 valuables", () => tuner.Give(500, 0));
            Add(bank, "+5000 valuables", () => tuner.Give(5000, 0));
            Add(bank, "+20 bones", () => tuner.Give(0, 20));
            Add(bank, "+200 bones", () => tuner.Give(0, 200));
            Heading("Upgrades");
            var tiers = Row();
            Add(tiers, "Every track +1 tier (free)", tuner.UnlockNextTiers);
            Add(tiers, "Unlock everything", tuner.UnlockAll);
            Add(tiers, "Reset bank and upgrades", tuner.ResetProgress);
            Heading("World");
            var world = Row();
            m_TuningNight = Add(world, string.Empty, tuner.ToggleNight);
            m_TuningKeeper = Add(world, string.Empty, () => tuner.SetKeeperPaused(!tuner.KeeperPaused));
            Heading("Teleport (you)");
            var places = Row();
            foreach (var (name, position) in tuner.TeleportTargets())
            {
                var at = position;
                Add(places, name, () => tuner.Teleport(at));
            }
            Add(places, "Pauper woods", () => tuner.TeleportToDistrict(District.PauperWoods));
            Add(places, "Rich row", () => tuner.TeleportToDistrict(District.RichRow));
            Add(places, "Mass trenches", () => tuner.TeleportToDistrict(District.MassTrenches));
            m_TuningRefreshAt = 0f;
            RefreshTuning();
        }

        private void RefreshTuning()
        {
            var tuner = m_Tuner;
            if (tuner == null || m_TuningRun == null || m_TuningRun.panel == null || Time.unscaledTime < m_TuningRefreshAt)
            {
                return;
            }
            m_TuningRefreshAt = Time.unscaledTime + 0.25f;
            var minutes = tuner.RunTime / 60f;
            float PerMinute(int amount) => minutes > 0.05f ? amount / minutes : 0f;
            var bank = tuner.Bank;
            m_TuningRun.text =
                $"{(int)minutes}:{(int)(tuner.RunTime % 60f):00} played  ·  {(tuner.IsNight ? "night" : "day")}\n" +
                $"Banked {tuner.BankedValuables} valuables ({PerMinute(tuner.BankedValuables):F0}/min), {tuner.BankedBones} bones ({PerMinute(tuner.BankedBones):F1}/min)\n" +
                $"Graves dug {tuner.GravesDug} ({PerMinute(tuner.GravesDug):F1}/min)  ·  caught {tuner.Catches}\n" +
                $"In the bank now: {(bank != null ? bank.Valuables : 0)} valuables, {(bank != null ? bank.Bones : 0)} bones";
            var purchases = tuner.Purchases;
            if (purchases.Count == 0)
            {
                m_TuningPurchases.text = "Nothing yet (free unlocks aren't listed).";
            }
            else
            {
                var text = new System.Text.StringBuilder();
                for (var i = 0; i < purchases.Count; i++)
                {
                    var buy = purchases[i];
                    var cost = buy.BonePrice > 0 ? $"{buy.Price} + {buy.BonePrice} bones" : $"{buy.Price}";
                    text.Append($"{(int)(buy.Time / 60f)}:{(int)(buy.Time % 60f):00}  {buy.Tier} ({buy.Track}, {cost})");
                    if (i < purchases.Count - 1)
                    {
                        text.Append('\n');
                    }
                }
                m_TuningPurchases.text = text.ToString();
            }
            m_TuningNight.text = tuner.IsNight ? "Make it day" : "Make it night";
            m_TuningKeeper.text = tuner.KeeperPaused ? "Groundskeeper: resume" : "Groundskeeper: pause";
        }

        // ------------------------------------------------------------------ the shed map

        /// <summary>Opens the map (the board in the shed raises this when the local player reads it).</summary>
        public void OpenMap(ShedMap map)
        {
            if (map == null || IsPaused || map.Texture == null)
            {
                return;
            }
            m_Map = map;
            IsMapOpen = true;
            map.Refresh(true);
            m_MapImage.style.backgroundImage = new StyleBackground(map.Texture);
            BuildMapMarkers(map);
            m_MapDialog.EnableInClassList("hidden", false);
            m_Crosshair.EnableInClassList("hidden", InMenu);
            RefreshMap(PlayerController.Local);
            m_MapDialog.Q<Button>("map-close").Focus();
        }

        public void CloseMap()
        {
            m_Map = null;
            IsMapOpen = false;
            if (Root == null)
            {
                return;
            }
            m_MapDialog.EnableInClassList("hidden", true);
            m_Crosshair.EnableInClassList("hidden", InMenu);
        }

        private static readonly string[] s_LandmarkNames = { "Weeping angel", "Birch grove", "Chapel ruin", "Dead oak", "Well", "Bell tower", "Great obelisk" };
        private static readonly string[] s_SafeNames = { "Chapel", "Crypt", "Ossuary" };

        private void BuildMapMarkers(ShedMap map)
        {
            m_MapImage.Clear();
            m_MapPlayers.Clear();
            var layout = map.Field.Layout;
            foreach (var landmark in layout.Landmarks)
            {
                var index = (int)landmark.Kind;
                AddMapMarker(map.ToMap(landmark.Position), index < s_LandmarkNames.Length ? s_LandmarkNames[index] : landmark.Kind.ToString(), null);
            }
            foreach (var zone in layout.SafeZones)
            {
                var index = (int)zone.Kind;
                AddMapMarker(map.ToMap(zone.Position), (index < s_SafeNames.Length ? s_SafeNames[index] : zone.Kind.ToString()) + " (safe)", "map-marker--safe");
            }
            AddMapMarker(map.ToMap(map.transform.position), "The shed (safe)", "map-marker--safe");
        }

        private VisualElement AddMapMarker(Vector2 at, string text, string className)
        {
            var marker = new VisualElement { pickingMode = PickingMode.Ignore };
            marker.AddToClassList("map-marker");
            if (className != null)
            {
                marker.AddToClassList(className);
            }
            marker.style.left = Length.Percent(at.x * 100f);
            marker.style.top = Length.Percent(at.y * 100f);
            var dot = new VisualElement { pickingMode = PickingMode.Ignore };
            dot.AddToClassList("map-marker__dot");
            marker.Add(dot);
            marker.Add(MakeLabel(text, "map-marker__label"));
            m_MapImage.Add(marker);
            return marker;
        }

        private void RefreshMap(PlayerController player)
        {
            var map = m_Map;
            if (map == null)
            {
                return;
            }
            if (player == null || !map.InReach(player.transform.position, 1f))
            {
                CloseMap();
                return;
            }
            map.Refresh();
            // Where everyone is right now (never the Groundskeeper).
            var seen = new System.Collections.Generic.HashSet<ulong>();
            foreach (var other in FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude))
            {
                if (!other.IsSpawned)
                {
                    continue;
                }
                var id = other.OwnerClientId;
                seen.Add(id);
                if (!m_MapPlayers.TryGetValue(id, out var marker))
                {
                    marker = AddMapMarker(Vector2.zero, other.IsOwner ? "You" : $"Player {id + 1}", "map-marker--player");
                    marker.EnableInClassList("map-marker--you", other.IsOwner);
                    m_MapPlayers[id] = marker;
                }
                var at = map.ToMap(other.transform.position);
                marker.style.left = Length.Percent(at.x * 100f);
                marker.style.top = Length.Percent(at.y * 100f);
            }
            foreach (var id in new System.Collections.Generic.List<ulong>(m_MapPlayers.Keys))
            {
                if (!seen.Contains(id))
                {
                    m_MapPlayers[id].RemoveFromHierarchy();
                    m_MapPlayers.Remove(id);
                }
            }
            var field = map.Field;
            var dug = 0;
            for (var i = 0; i < field.GraveCount; i++)
            {
                if (field.IsOpen(i))
                {
                    dug++;
                }
            }
            var text = $"{dug} of {field.GraveCount} graves dug";
            if (m_MapSummary.text != text)
            {
                m_MapSummary.text = text;
            }
        }

        /// <summary>Opens the shop at a counter (the fence raises this when the local player trades).</summary>
        public void OpenShop(Fence fence)
        {
            if (fence == null || IsPaused)
            {
                return;
            }
            m_ShopFence = fence;
            m_ShopLevels = System.Array.Empty<int>();
            m_ShopSignature = 0;
            ShowShop(true);
            if (m_ShopStatus != null)
            {
                m_ShopStatus.text = string.Empty;
            }
            RefreshShop(PlayerController.Local);
            FocusShop();
        }

        public void CloseShop()
        {
            m_ShopFence = null;
            ShowShop(false);
        }

        private void ShowShop(bool open)
        {
            IsShopOpen = open && m_ShopFence != null;
            if (Root == null)
            {
                return;
            }
            m_Shop.EnableInClassList("hidden", !IsShopOpen);
            m_Crosshair.EnableInClassList("hidden", InMenu);
        }

        // Rebuilt only when what it shows changes: the bank, or any track's tier (a teammate may buy too).
        private void RefreshShop(PlayerController player)
        {
            if (m_ShopFence == null || m_ShopList == null)
            {
                return;
            }
            if (player == null || !m_ShopFence.InReach(player.transform.position, 1f))
            {
                CloseShop();
                return;
            }
            var bank = m_ShopFence.Bank;
            var catalog = bank != null ? bank.Catalog : null;
            var signature = bank == null ? 0 : System.HashCode.Combine(bank.Valuables, bank.Bones);
            var trackCount = catalog != null ? catalog.TrackCount : 0;
            for (var i = 0; i < trackCount; i++)
            {
                signature = System.HashCode.Combine(signature, bank.GetLevel(i));
            }
            if (signature == m_ShopSignature && m_ShopList.childCount > 0)
            {
                return;
            }
            m_ShopSignature = signature;
            m_ShopBank.text = bank != null ? $"{bank.Valuables} valuables  ·  {bank.Bones} bones" : string.Empty;

            // A tier going up while the shop is open is a purchase (ours or a teammate's): say so.
            if (m_ShopLevels.Length == trackCount)
            {
                for (var i = 0; i < trackCount; i++)
                {
                    if (bank.GetLevel(i) > m_ShopLevels[i])
                    {
                        m_ShopStatus.text = $"{bank.CurrentTier(i)?.Name} bought for the team.";
                    }
                }
            }
            if (m_ShopLevels.Length != trackCount)
            {
                m_ShopLevels = new int[trackCount];
            }
            for (var i = 0; i < trackCount; i++)
            {
                m_ShopLevels[i] = bank.GetLevel(i);
            }
            BuildShopRows(bank, catalog);
        }

        private void BuildShopRows(TeamBank bank, EconomyCatalog catalog)
        {
            m_ShopList.Clear();
            if (catalog == null || catalog.TrackCount == 0)
            {
                m_ShopList.Add(MakeLabel("The fence has nothing to sell today.", "shop-row__desc"));
                return;
            }
            foreach (UpgradeCategory category in System.Enum.GetValues(typeof(UpgradeCategory)))
            {
                var header = false;
                for (var i = 0; i < catalog.TrackCount; i++)
                {
                    var track = catalog.GetTrack(i);
                    if (track.Category != category)
                    {
                        continue;
                    }
                    if (!header)
                    {
                        header = true;
                        m_ShopList.Add(MakeLabel(category.ToString().ToUpperInvariant(), "shop-category"));
                    }
                    m_ShopList.Add(BuildShopRow(bank, track, i));
                }
            }
        }

        private VisualElement BuildShopRow(TeamBank bank, EconomyCatalog.Track track, int index)
        {
            var current = bank.CurrentTier(index);
            var next = bank.NextTier(index);
            var affordable = next != null && bank.CanAfford(next);

            var row = new VisualElement { name = $"shop-row-{track.Id}" };
            row.AddToClassList("shop-row");
            row.EnableInClassList("shop-row--affordable", affordable);

            var info = new VisualElement();
            info.AddToClassList("shop-row__info");
            info.Add(MakeLabel(track.Name, "shop-row__name"));
            info.Add(MakeLabel($"Have: {current?.Name ?? "nothing"}  ·  tier {bank.GetLevel(index) + 1} of {track.Tiers.Length}", "shop-row__owned"));
            info.Add(MakeLabel(next != null ? $"Next: {next.Name}" : "Nothing better to be had.", "shop-row__next"));
            if (next != null && !string.IsNullOrEmpty(next.Description))
            {
                info.Add(MakeLabel(next.Description, "shop-row__desc"));
            }
            if (next != null && !affordable)
            {
                var shortValuables = Mathf.Max(0, next.Price - bank.Valuables);
                var shortBones = Mathf.Max(0, next.BonePrice - bank.Bones);
                var parts = new List<string>();
                if (shortValuables > 0) parts.Add($"{shortValuables} valuables");
                if (shortBones > 0) parts.Add($"{shortBones} bones");
                info.Add(MakeLabel($"Short {string.Join(" and ", parts)}", "shop-row__short"));
            }
            row.Add(info);

            var buy = new Button { name = $"shop-buy-{track.Id}" };
            buy.AddToClassList("pf-button");
            buy.AddToClassList("shop-row__buy");
            buy.EnableInClassList("pf-button--primary", affordable);
            if (next == null)
            {
                buy.text = "Owned";
                buy.SetEnabled(false);
            }
            else
            {
                buy.text = next.BonePrice > 0 ? $"{next.Price} + {next.BonePrice} bones" : $"Buy  ·  {next.Price}";
                buy.SetEnabled(affordable);
                buy.clicked += () => Buy(index);
            }
            row.Add(buy);
            return row;
        }

        // ------------------------------------------------------------------ finders

        private void OnRadarAnswered(int marked)
        {
            m_RadarResult = marked == 0 ? "Radar: nothing new is empty here"
                : marked == 1 ? "Radar: 1 empty grave marked" : $"Radar: {marked} empty graves marked";
            m_RadarResultUntil = Time.unscaledTime + 3f;
        }

        private void RefreshFinders(PlayerController player)
        {
            var finders = m_Finders != null && m_Finders.IsSpawned ? m_Finders : null;
            var lantern = PlayerLantern.Local;
            var show = player != null && (lantern != null || (finders != null && (finders.HasDetector || finders.HasRadar)));
            m_FindersPanel.EnableInClassList("hidden", !show || InMenu);
            if (!show)
            {
                return;
            }
            RefreshLantern(lantern);
            if (finders == null)
            {
                m_DetectorRow.EnableInClassList("hidden", true);
                m_RadarText.EnableInClassList("hidden", true);
                return;
            }
            m_DetectorRow.EnableInClassList("hidden", !finders.HasDetector);
            m_DetectorFill.style.width = Length.Percent(finders.Signal * 100f);
            m_RadarText.EnableInClassList("hidden", !finders.HasRadar);
            if (!finders.HasRadar)
            {
                return;
            }
            var cooldown = finders.RadarCooldownLeft;
            var ready = cooldown <= 0f;
            var text = Time.unscaledTime < m_RadarResultUntil && m_RadarResult != null ? m_RadarResult
                : ready ? $"Radar ready  ·  {m_RadarKey}" : $"Radar charging  ·  {Mathf.CeilToInt(cooldown)} s";
            if (m_RadarText.text != text)
            {
                m_RadarText.text = text;
            }
            m_RadarText.EnableInClassList("hud-finders__radar--ready", ready);
        }

        private void RefreshLantern(PlayerLantern lantern)
        {
            m_LanternFill.parent.parent.EnableInClassList("hidden", lantern == null);
            m_LanternHint.EnableInClassList("hidden", lantern == null);
            if (lantern == null)
            {
                return;
            }
            var oil = lantern.Oil01;
            m_LanternFill.style.width = Length.Percent(oil * 100f);
            m_LanternFill.EnableInClassList("hud-finders__fill--low", oil < 0.2f);
            m_LanternLabel.EnableInClassList("hud-finders__label--lit", lantern.IsLit);
            var seconds = Mathf.CeilToInt(lantern.OilSeconds);
            var text = lantern.Refilling ? "Lantern refilling"
                : seconds <= 0 ? "Lantern dry  ·  refill at the shed or a drop box"
                : lantern.IsLit ? $"Lit  ·  {seconds} s of oil  ·  {m_LanternKey} to douse"
                : $"Dark  ·  {m_LanternKey} to light";
            if (m_LanternHint.text != text)
            {
                m_LanternHint.text = text;
            }
        }

        // ------------------------------------------------------------------ the coachman

        /// <summary>Opens the travel screen at the hearse (the coachman raises this when the local player hires him).</summary>
        public void OpenCoach(Coachman coach)
        {
            if (coach == null || IsPaused || IsShopOpen)
            {
                return;
            }
            m_CoachTarget = coach;
            m_CoachSignature = 0;
            ShowCoach(true);
            RefreshCoach(PlayerController.Local);
            var first = m_CoachList?.Q<Button>(className: "pf-button--primary");
            (first ?? m_CoachClose)?.Focus();
        }

        public void CloseCoach()
        {
            m_CoachTarget = null;
            ShowCoach(false);
        }

        private void ShowCoach(bool open)
        {
            IsCoachOpen = open && m_CoachTarget != null;
            if (Root == null)
            {
                return;
            }
            m_CoachDialog.EnableInClassList("hidden", !IsCoachOpen);
            m_Crosshair.EnableInClassList("hidden", InMenu);
        }

        private void RefreshCoach(PlayerController player)
        {
            var coach = m_CoachTarget;
            if (coach == null || m_CoachList == null)
            {
                return;
            }
            // He left (a teammate hired him) or we walked off: nothing to choose here any more.
            if (player == null || coach.CurrentPhase != Coachman.Phase.Parked || !coach.InReach(player.transform.position))
            {
                CloseCoach();
                return;
            }
            var bank = coach.Bank;
            var stops = coach.Stops;
            var bones = bank != null ? bank.Bones : 0;
            var signature = System.HashCode.Combine(bones, coach.AtStop, stops.Count);
            if (signature == m_CoachSignature && m_CoachList.childCount > 0)
            {
                return;
            }
            m_CoachSignature = signature;
            m_CoachBank.text = $"{bones} {(bones == 1 ? "bone" : "bones")} banked";
            m_CoachList.Clear();
            m_CoachList.Add(MakeLabel("STOPS", "shop-category"));
            for (var i = 0; i < stops.Count; i++)
            {
                m_CoachList.Add(BuildCoachRow(coach, i, bones));
            }
        }

        private VisualElement BuildCoachRow(Coachman coach, int index, int bones)
        {
            var stop = coach.Stops[index];
            var here = coach.AtStop == index;
            var fare = coach.Fare(index);
            var affordable = !here && bones >= fare;

            var row = new VisualElement { name = $"coach-row-{index}" };
            row.AddToClassList("shop-row");
            row.EnableInClassList("shop-row--affordable", affordable);
            var info = new VisualElement();
            info.AddToClassList("shop-row__info");
            info.Add(MakeLabel(char.ToUpperInvariant(stop.Name[0]) + stop.Name.Substring(1), "shop-row__name"));
            info.Add(MakeLabel(here ? "You're here." : $"{Mathf.RoundToInt(coach.DistanceTo(stop.Position))} m away", "shop-row__owned"));
            if (!here && !affordable)
            {
                info.Add(MakeLabel($"Short {fare - bones} {(fare - bones == 1 ? "bone" : "bones")}", "shop-row__short"));
            }
            row.Add(info);

            var ride = new Button { name = $"coach-ride-{index}" };
            ride.AddToClassList("pf-button");
            ride.AddToClassList("shop-row__buy");
            ride.EnableInClassList("pf-button--primary", affordable);
            ride.text = here ? "Here" : $"Ride  ·  {fare} {(fare == 1 ? "bone" : "bones")}";
            ride.SetEnabled(affordable);
            ride.clicked += () => Ride(index);
            row.Add(ride);
            return row;
        }

        private void Ride(int stop)
        {
            var coach = m_CoachTarget;
            CloseCoach();
            if (coach != null)
            {
                coach.RequestRide(stop);
            }
        }

        private void RefreshWhistle()
        {
            if (m_Whistle == null)
            {
                return;
            }
            var player = PlayerController.Local;
            var coach = m_Coachman != null && m_Coachman.IsSpawned ? m_Coachman : null;
            m_Whistle.EnableInClassList("hidden", coach == null || player == null);
            if (coach == null || player == null)
            {
                return;
            }
            var fare = coach.WhistleFare(player.transform.position);
            var bones = coach.Bank != null ? coach.Bank.Bones : 0;
            string text;
            var can = false;
            if (coach.LocalRiding || coach.InReach(player.transform.position))
            {
                text = "The coachman is right here";
            }
            else if (!coach.CanWhistleFrom(player.transform.position))
            {
                text = "The coachman is busy";
            }
            else
            {
                can = bones >= fare;
                text = can
                    ? $"Whistle for the coachman  ·  {fare} bones"
                    : $"Whistle for the coachman: needs {fare} bones ({bones} banked)";
            }
            if (m_Whistle.text != text)
            {
                m_Whistle.text = text;
            }
            m_Whistle.SetEnabled(can);
        }

        private void RefreshCallMachine()
        {
            if (m_CallMachine == null)
            {
                return;
            }
            var player = PlayerController.Local;
            var machine = m_Machine != null && m_Machine.IsSpawned && m_Machine.Owned ? m_Machine : null;
            m_CallMachine.EnableInClassList("hidden", machine == null || player == null);
            if (machine == null || player == null)
            {
                return;
            }
            var name = machine.MachineName;
            var can = machine.CanCallFrom(player.transform.position);
            var text = can ? $"Call the {name} here (it's loud on the way)"
                : machine.CurrentPhase == DiggingMachine.Phase.Digging ? $"The {name} is busy digging"
                : $"The {name} is right here";
            if (m_CallMachine.text != text)
            {
                m_CallMachine.text = text;
            }
            m_CallMachine.SetEnabled(can);
        }

        private void OnCallMachine()
        {
            if (m_Machine != null)
            {
                m_Machine.RequestCall();
            }
            SetPaused(false);
        }

        private void OnWhistle()
        {
            if (m_Coachman != null)
            {
                m_Coachman.RequestWhistle();
            }
            SetPaused(false);
        }

        private static Label MakeLabel(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            return label;
        }

        private void Buy(int track)
        {
            if (m_ShopFence == null)
            {
                return;
            }
            m_ShopFence.RequestBuy(track);
            m_ShopStatus.text = "The fence counts it out…";
        }

        private void FocusShop()
        {
            var first = m_ShopList?.Q<Button>(className: "pf-button--primary");
            if (first != null)
            {
                first.Focus();
            }
            else
            {
                m_ShopClose?.Focus();
            }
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
