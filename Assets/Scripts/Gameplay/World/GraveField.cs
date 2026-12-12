using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AI;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Generates the cemetery from a seed and builds its graves. The host picks the seed; it reaches every player
    /// through a NetworkVariable (late joiners included), and each machine generates the same
    /// <see cref="CemeteryLayout"/> locally (districts, paths, graves, cover, landmarks, safe zones), so no grave is
    /// sent over the network. <see cref="CemeteryBuilder"/> builds the rest of the scenery from the same layout.
    /// It also owns each grave's state (<see cref="GraveState"/>: depth dug, then what it held once open). Only
    /// graves that have changed are synced (<see cref="GraveRecord"/>), written only by the host, so a late joiner
    /// gets a few bytes per dug grave however big the map is. Players ask the host to strike through
    /// <see cref="Digger"/> and to take loot through <see cref="PlayerLoot"/>. Contents are rolled by the host
    /// only when a grave opens, from the run seed, so clients can't know them early and a save needs only the seed.
    /// Graves are data first: <see cref="GraveStreamer"/> builds objects only near players (and, on the host, near
    /// the Groundskeeper) and draws the rest with instancing.
    /// </summary>
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup] // s_DefaultLoot is a read-only default table.
    public sealed class GraveField : NetworkBehaviour
    {
        [Serializable]
        private struct Variant
        {
            public Grave Prefab;
            [Tooltip("Used only by a district style with no variant weights of its own.")]
            [Min(0f)] public float Weight;
        }

        [Header("Seed")]
        [Tooltip("0 picks a new seed every run. Set a number to get the same graveyard every time while testing.")]
        [SerializeField] private int m_FixedSeed;

        [Header("Graves")]
        [Tooltip("Grave prefabs. Each district style weights them in this order (see Cemetery below).")]
        [SerializeField] private Variant[] m_Variants;

        [Header("Cemetery")]
        [SerializeField] private CemeterySettings m_Cemetery = new();

        [Header("Streaming")]
        [SerializeField] private GraveStreamer.Settings m_Streaming = GraveStreamer.Settings.Default;

        [Header("Economy")]
        [Tooltip("How deep each district's graves are and what they hold. Each strike digs the team's DigPower (TeamBank).")]
        [SerializeField] private EconomyCatalog m_Economy;

        [Header("Digging")]
        [Tooltip("World-space particle system, emitted at a grave on each strike.")]
        [SerializeField] private ParticleSystem m_DirtSpray;
        [SerializeField, Min(1)] private int m_SprayCount = 14;
        [SerializeField, Range(0f, 1f)] private float m_ThunkVolume = 0.8f;


        private readonly NetworkVariable<int> m_Seed = new();
        // Only graves that have changed, in the order they first changed. Untouched graves are default.
        private NetworkList<GraveRecord> m_Records;
        private GraveState[] m_Local = Array.Empty<GraveState>();
        private readonly Dictionary<int, int> m_RecordIndex = new(); // host: grave id -> index in m_Records
        private AudioClip m_Thunk;
        private GraveStreamer m_Streamer;
        private int m_BuiltSeed;
        private readonly List<Vector3> m_Observers = new();
        private PlayerController[] m_Players = Array.Empty<PlayerController>();
        private Groundskeeper m_Keeper;
        private float m_NextObserverScan;

        /// <summary>The run's seed, or 0 before the host has picked one.</summary>
        public int Seed => m_Seed.Value;

        /// <summary>How many graves the map has (ids run 0 to this minus one). 0 until the field is built.</summary>
        public int GraveCount => Layout != null ? Layout.Graves.Count : 0;

        /// <summary>The centre of a grave's plot.</summary>
        public Vector3 GetPosition(int graveId) =>
            Layout != null && graveId >= 0 && graveId < Layout.Graves.Count ? Layout.Graves[graveId].Position : Vector3.zero;

        /// <summary>The grave's object, if it's near enough to a player to be built right now.</summary>
        public bool TryGetGrave(int graveId, out Grave grave)
        {
            grave = null;
            return m_Streamer != null && m_Streamer.TryGet(graveId, out grave);
        }

        internal GraveStreamer Streamer => m_Streamer;

        public bool IsBuilt => m_BuiltSeed != 0;

        /// <summary>The generated map for the current seed, or null before it's built.</summary>
        public CemeteryLayout Layout { get; private set; }

        public CemeterySettings Cemetery => m_Cemetery;

        /// <summary>Raised on every machine once the field has been built (or rebuilt for a new seed).</summary>
        public event Action Built;

        /// <summary>Depth to open a grave, in shovel work: set per district in the economy catalog.</summary>
        public int GetDepthToOpen(int graveId) => Mathf.Clamp(Loot(graveId).DepthToOpen, 1, 255);

        private EconomyCatalog.DistrictLoot Loot(int graveId) =>
            m_Economy != null ? m_Economy.ForDistrict(GetDistrict(graveId)) : s_DefaultLoot;

        private static readonly EconomyCatalog.DistrictLoot s_DefaultLoot = new();

        /// <summary>How many graves have been touched (the size of the synced list).</summary>
        public int ChangedGraveCount => m_Records.Count;

        /// <summary>Raised on every machine when a grave's state changes (grave id).</summary>
        public event Action<int> GraveChanged;

        /// <summary>Host only: a strike landed (grave id, striking client). Noise hooks in here.</summary>
        public event Action<int, ulong> Struck;

        /// <summary>Host only: a grave was dug open (grave id, client who landed the last strike).</summary>
        public event Action<int, ulong> Opened;

        /// <summary>The district a grave lies in.</summary>
        public District GetDistrict(int graveId) =>
            Layout != null && graveId >= 0 && graveId < Layout.Graves.Count ? Layout.Graves[graveId].District : District.PauperWoods;

        private void Awake()
        {
            // NetworkList must be created in Awake, not at declaration.
            m_Records = new NetworkList<GraveRecord>();
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer && m_Seed.Value == 0)
            {
                m_Seed.Value = m_FixedSeed != 0 ? m_FixedSeed : PickSeed();
            }
            m_Seed.OnValueChanged += OnSeedChanged;
            m_Records.OnListChanged += OnRecordsChanged;
            Build(m_Seed.Value);
        }

        public override void OnNetworkDespawn()
        {
            m_Seed.OnValueChanged -= OnSeedChanged;
            m_Records.OnListChanged -= OnRecordsChanged;
        }

        public override void OnDestroy()
        {
            if (m_Thunk != null)
            {
                Destroy(m_Thunk);
            }
            m_Streamer?.Dispose();
            m_Streamer = null;
            base.OnDestroy();
        }

        private void OnSeedChanged(int previous, int current) => Build(current);

        public GraveState GetState(int graveId) =>
            graveId >= 0 && graveId < m_Local.Length ? m_Local[graveId] : default;

        public bool IsOpen(int graveId) => GetState(graveId).Depth >= GetDepthToOpen(graveId);

        /// <summary>0 untouched, 1 open.</summary>
        public float GetDigProgress(int graveId) => Mathf.Clamp01(GetState(graveId).Depth / (float)GetDepthToOpen(graveId));

        // Host only. The list's change event updates m_Local and the grave on every machine, this one included.
        private void SetState(int graveId, GraveState state)
        {
            var record = new GraveRecord { Id = graveId, State = state };
            if (m_RecordIndex.TryGetValue(graveId, out var index))
            {
                m_Records[index] = record;
            }
            else
            {
                m_RecordIndex.Add(graveId, m_Records.Count);
                m_Records.Add(record);
            }
        }

        /// <summary>
        /// Host only. Lands one strike of <paramref name="power"/> depth on a grave if the striker is close enough
        /// and it isn't open yet, then plays the strike for everyone but the striker (who already played it locally).
        /// </summary>
        internal bool TryStrike(int graveId, ulong strikerId, Vector3 strikerPosition, float maxDistance, int power)
        {
            if (!IsServer || !InReach(graveId, strikerPosition, maxDistance))
            {
                return false;
            }
            var state = GetState(graveId);
            var depthToOpen = GetDepthToOpen(graveId);
            if (state.Depth >= depthToOpen)
            {
                return false;
            }

            state.Depth = (byte)Mathf.Min(depthToOpen, state.Depth + Mathf.Max(1, power));
            var opened = state.Depth >= depthToOpen;
            if (opened)
            {
                RollContents(graveId, ref state);
            }
            SetState(graveId, state);
            StrikeEffectsRpc(graveId, strikerId, RpcTarget.Not(strikerId, RpcTargetUse.Temp));
            Struck?.Invoke(graveId, strikerId);
            if (opened)
            {
                Opened?.Invoke(graveId, strikerId);
            }
            return true;
        }

        /// <summary>
        /// Host only. Digs a grave deeper without a shovel (the <see cref="DiggingMachine"/>): no reach check, no
        /// strike effects and no strike noise (the machine makes its own). Returns whether this opened it.
        /// </summary>
        internal bool ServerDig(int graveId, int depth)
        {
            if (!IsServer || graveId < 0 || graveId >= GraveCount || depth <= 0)
            {
                return false;
            }
            var state = GetState(graveId);
            var depthToOpen = GetDepthToOpen(graveId);
            if (state.Depth >= depthToOpen)
            {
                return false;
            }
            state.Depth = (byte)Mathf.Min(depthToOpen, state.Depth + depth);
            var opened = state.Depth >= depthToOpen;
            if (opened)
            {
                RollContents(graveId, ref state);
            }
            SetState(graveId, state);
            if (opened)
            {
                Opened?.Invoke(graveId, NetworkManager.ServerClientId);
            }
            return opened;
        }

        /// <summary>
        /// Host only. Empties an open grave's loot for a player standing close enough. Returns what was taken.
        /// </summary>
        internal bool TryTake(int graveId, Vector3 takerPosition, float maxDistance, out GraveLoot loot, out int amount)
        {
            loot = GraveLoot.Unknown;
            amount = 0;
            if (!IsServer || !InReach(graveId, takerPosition, maxDistance))
            {
                return false;
            }
            var state = GetState(graveId);
            if (state.Depth < GetDepthToOpen(graveId) || !state.HasLoot)
            {
                return false;
            }
            loot = state.Loot;
            amount = state.Amount;
            state.Amount = 0;
            SetState(graveId, state);
            return true;
        }

        private bool InReach(int graveId, Vector3 position, float maxDistance)
        {
            if (graveId < 0 || graveId >= GraveCount)
            {
                return false;
            }
            var offset = GetPosition(graveId) - position;
            offset.y = 0f;
            return offset.sqrMagnitude <= maxDistance * maxDistance;
        }

        // Its own stream per grave, from the run seed, so the order graves are opened in doesn't matter.
        // The odds and amounts are the grave's district's (economy catalog).
        /// <summary>
        /// What a grave holds, worked out from the seed on any machine (the finders use it; the host rolls the same
        /// when the grave is opened).
        /// </summary>
        public GraveLoot PeekContents(int graveId, out int amount)
        {
            var state = default(GraveState);
            RollContents(graveId, ref state);
            amount = state.Amount;
            return state.Loot;
        }

        private void RollContents(int graveId, ref GraveState state)
        {
            var table = Loot(graveId);
            var rng = new SeededRandom(unchecked(Seed * 486187739 + graveId * 16777619 + 0x5BD1));
            var total = table.EmptyWeight + table.ValuablesWeight + table.BonesWeight;
            var pick = rng.Value * total;
            if (total <= 0f || pick < table.EmptyWeight)
            {
                state.Loot = GraveLoot.Empty;
                state.Amount = 0;
            }
            else if (pick < table.EmptyWeight + table.ValuablesWeight)
            {
                state.Loot = GraveLoot.Valuables;
                state.Amount = (byte)Mathf.Clamp(rng.Range(table.ValuablesValue.x, table.ValuablesValue.y + 1), 1, 255);
            }
            else
            {
                state.Loot = GraveLoot.Bones;
                state.Amount = (byte)Mathf.Clamp(rng.Range(table.BonesCount.x, table.BonesCount.y + 1), 1, 255);
            }
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void StrikeEffectsRpc(int graveId, ulong strikerId, RpcParams rpcParams = default)
        {
            PlayStrikeEffects(graveId);
            foreach (var digger in FindObjectsByType<Digger>(FindObjectsInactive.Exclude))
            {
                if (digger.IsSpawned && digger.OwnerClientId == strikerId)
                {
                    digger.PlaySwing();
                }
            }
        }

        /// <summary>Dirt spray and a thunk at a grave. Purely local; changes no state.</summary>
        public void PlayStrikeEffects(int graveId)
        {
            if (graveId < 0 || graveId >= GraveCount)
            {
                return;
            }
            var position = GetPosition(graveId) + Vector3.up * 0.15f;
            if (m_DirtSpray != null)
            {
                m_DirtSpray.Emit(new ParticleSystem.EmitParams { position = position, applyShapeToPosition = true }, m_SprayCount);
            }
            if (m_Thunk == null)
            {
                m_Thunk = MakePlaceholderThunk();
            }
            AudioSource.PlayClipAtPoint(m_Thunk, position, m_ThunkVolume);
        }

        private void OnRecordsChanged(NetworkListEvent<GraveRecord> change)
        {
            switch (change.Type)
            {
                case NetworkListEvent<GraveRecord>.EventType.Add:
                case NetworkListEvent<GraveRecord>.EventType.Insert:
                case NetworkListEvent<GraveRecord>.EventType.Value:
                    var id = change.Value.Id;
                    if (id >= 0 && id < m_Local.Length)
                    {
                        m_Local[id] = change.Value.State;
                        ApplyState(id);
                    }
                    break;
                default:
                    ResyncAll();
                    break;
            }
        }

        private void ResyncAll()
        {
            Array.Clear(m_Local, 0, m_Local.Length);
            foreach (var record in m_Records)
            {
                if (record.Id >= 0 && record.Id < m_Local.Length)
                {
                    m_Local[record.Id] = record.State;
                }
            }
            if (m_Streamer == null)
            {
                return;
            }
            m_Streamer.MarkAllChanged();
            for (var i = 0; i < m_Local.Length; i++)
            {
                if (m_Streamer.TryGet(i, out var grave))
                {
                    ApplyVisuals(grave);
                }
                if (m_Local[i].Depth > 0)
                {
                    GraveChanged?.Invoke(i);
                }
            }
        }

        private void ApplyState(int graveId)
        {
            if (m_Streamer != null)
            {
                m_Streamer.MarkChanged(graveId);
                if (m_Streamer.TryGet(graveId, out var grave))
                {
                    ApplyVisuals(grave);
                }
            }
            GraveChanged?.Invoke(graveId);
        }

        /// <summary>Shows a built grave's state: how deep it's dug and any loot left in it.</summary>
        internal void ApplyVisuals(Grave grave)
        {
            var state = GetState(grave.Id);
            grave.SetDigProgress(GetDigProgress(grave.Id));
            grave.SetLoot(state.Loot, state.HasLoot);
        }

        /// <summary>Box obstacles for every grave marker, for the NavMesh bake (see <see cref="GraveStreamer"/>).</summary>
        internal void CollectMarkerObstacles(List<NavMeshBuildSource> into, int area) =>
            m_Streamer?.CollectMarkerObstacles(into, area);

        private void LateUpdate()
        {
            if (m_Streamer == null)
            {
                return;
            }
            GatherObservers();
            m_Streamer.Stream(m_Observers);
            m_Streamer.Draw();
        }

        // Graves are built around the camera and this machine's player; the host also builds them around every
        // player and the Groundskeeper, whose sight lines are checked against their colliders.
        private void GatherObservers()
        {
            if (Time.unscaledTime >= m_NextObserverScan)
            {
                m_NextObserverScan = Time.unscaledTime + 0.5f;
                m_Players = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
                if (m_Keeper == null)
                {
                    m_Keeper = FindAnyObjectByType<Groundskeeper>();
                }
            }
            m_Observers.Clear();
            var camera = Camera.main;
            if (camera != null)
            {
                m_Observers.Add(camera.transform.position);
            }
            foreach (var player in m_Players)
            {
                if (player != null && player.IsSpawned && (IsServer || player.IsOwner))
                {
                    m_Observers.Add(player.transform.position);
                }
            }
            if (IsServer && m_Keeper != null)
            {
                m_Observers.Add(m_Keeper.transform.position);
            }
        }

        // Placeholder until real audio: a low thud with a burst of grit, generated once.
        private static AudioClip MakePlaceholderThunk()
        {
            const int rate = 44100;
            var samples = new float[(int)(rate * 0.25f)];
            var rng = new SeededRandom(7);
            for (var i = 0; i < samples.Length; i++)
            {
                var t = i / (float)rate;
                var thud = Mathf.Sin(2f * Mathf.PI * 82f * t) * Mathf.Exp(-t * 26f);
                var grit = (rng.Value * 2f - 1f) * Mathf.Exp(-t * 55f);
                samples[i] = 0.75f * thud + 0.35f * grit;
            }
            var clip = AudioClip.Create("Thunk (placeholder)", samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static int PickSeed()
        {
            // Any non-zero int. Drawn from the OS so two runs started together still differ.
            var bytes = Guid.NewGuid().ToByteArray();
            var seed = BitConverter.ToInt32(bytes, 0) & int.MaxValue;
            return seed == 0 ? 1 : seed;
        }

        private void Build(int seed)
        {
            if (seed == 0 || seed == m_BuiltSeed)
            {
                return;
            }

            Clear();
            if (m_Variants == null || m_Variants.Length == 0)
            {
                Debug.LogWarning("[GraveField] No grave variants; nothing built.", this);
                return;
            }
            Layout = CemeteryLayout.Generate(seed, m_Cemetery, m_Variants.Length);
            var prefabs = new Grave[m_Variants.Length];
            for (var i = 0; i < prefabs.Length; i++)
            {
                prefabs[i] = m_Variants[i].Prefab;
            }
            m_Local = new GraveState[Layout.Graves.Count];
            m_Streamer = new GraveStreamer(this, Layout, prefabs, transform, m_Streaming);
            m_BuiltSeed = seed;
            if (IsServer)
            {
                // A new seed is a new run: nothing dug yet.
                m_Records.Clear();
                m_RecordIndex.Clear();
            }
            ResyncAll();
            Built?.Invoke();
        }

        private void Clear()
        {
            m_BuiltSeed = 0;
            Layout = null;
            m_Streamer?.Dispose();
            m_Streamer = null;
            m_Local = Array.Empty<GraveState>();
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.79f, 0.6f, 0.24f, 0.8f);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(m_Cemetery.Size, 0.1f, m_Cemetery.Size));
            Gizmos.color = new Color(0.71f, 0.33f, 0.25f, 0.8f);
            foreach (var clear in m_Cemetery.KeepClear)
            {
                Gizmos.DrawWireSphere(clear.Center, clear.Radius);
            }
        }
    }
}
