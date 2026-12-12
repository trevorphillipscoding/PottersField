using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace PottersField.Gameplay
{
    public enum GroundskeeperState : byte
    {
        /// <summary>Waiting for the walkable area to be baked.</summary>
        Waiting,
        Patrol,
        Investigate,
        Chase,
        /// <summary>Just caught someone; stands still for a moment.</summary>
        Caught,
    }

    /// <summary>
    /// The Groundskeeper, run by the host and synced to everyone. He patrols the field, walks over to noise
    /// (any noise nearby, or wherever the noise meter passed its threshold), chases a player he sees, and
    /// catches them if he gets close: their carried loot drops where they stood and they wake in the shed.
    /// The shed is safe; he won't go in. Headstones block his view, and crouching shortens how far he sees.
    /// By day he's slow and sleepy; by night (<see cref="DayNightCycle"/>) he moves faster, sees and hears much
    /// further, and often patrols towards where a player is.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    [DisallowMultipleComponent]
    public sealed class Groundskeeper : NetworkBehaviour
    {
        [Header("Scene")]
        [SerializeField] private GraveyardNavMesh m_NavMesh;
        [SerializeField] private NoiseMeter m_Noise;
        [Tooltip("Its bank area is the safe zone: he ignores and won't catch anyone standing in it.")]
        [SerializeField] private TeamBank m_SafeZone;
        [SerializeField] private PlayerSpawner m_Spawner;
        [SerializeField] private LootSack m_SackPrefab;
        [SerializeField] private DayNightCycle m_DayNight;
        [Tooltip("Once the cemetery is generated he patrols all of it (inside the treeline) instead of the area below.")]
        [SerializeField] private GraveField m_Field;

        [Header("Body")]
        [Tooltip("Where he sees from.")]
        [SerializeField] private Transform m_Eye;
        [SerializeField] private Light m_Lantern;
        [SerializeField] private Color m_CalmLight = new(1f, 0.78f, 0.45f);
        [SerializeField] private Color m_AlertLight = new(1f, 0.55f, 0.15f);
        [SerializeField] private Color m_ChaseLight = new(1f, 0.18f, 0.1f);

        [Header("Patrol")]
        [Tooltip("He picks patrol points inside this box (world space).")]
        [SerializeField] private Bounds m_PatrolArea = new(new Vector3(0f, 0f, 14f), new Vector3(44f, 2f, 30f));
        [SerializeField, Min(0.1f)] private float m_PatrolSpeed = 1.6f;
        [SerializeField] private Vector2 m_PatrolPause = new(1f, 3f);

        [Header("Hearing")]
        [Tooltip("He walks over to any noise this close, even when the meter is low.")]
        [SerializeField, Min(0f)] private float m_HearRadius = 10f;
        [SerializeField, Min(0.1f)] private float m_InvestigateSpeed = 2.8f;
        [Tooltip("Seconds he looks around where the noise was before going back to patrolling.")]
        [SerializeField, Min(0f)] private float m_LookAroundTime = 4f;

        [Header("Sight")]
        [SerializeField, Min(0f)] private float m_SightDistance = 14f;
        [SerializeField, Range(10f, 360f)] private float m_FieldOfView = 110f;
        [Tooltip("Sight distance is multiplied by this for a crouching player.")]
        [SerializeField, Range(0f, 1f)] private float m_CrouchSightFactor = 0.6f;
        [Tooltip("At night, sight distance is multiplied by this for a player carrying a lit lantern: he sees the light.")]
        [SerializeField, Min(1f)] private float m_LanternSightFactor = 1.8f;
        [Tooltip("At night, sight distance is multiplied by this for a player in the dark (lantern out).")]
        [SerializeField, Range(0f, 1f)] private float m_DarkSightFactor = 0.55f;
        [Tooltip("He notices anyone this close, whatever way he's facing (unless a wall is in the way).")]
        [SerializeField, Min(0f)] private float m_SenseRadius = 2.5f;
        [SerializeField, Min(0.05f)] private float m_PerceptionInterval = 0.2f;

        [Header("Chase and catch")]
        [SerializeField, Min(0.1f)] private float m_ChaseSpeed = 4.4f;
        [Tooltip("Seconds without seeing his target before he gives up and checks where he last saw them.")]
        [SerializeField, Min(0f)] private float m_LoseAfter = 3f;
        [SerializeField, Min(0.3f)] private float m_CatchDistance = 1.3f;
        [Tooltip("Seconds he stands still after a catch.")]
        [SerializeField, Min(0f)] private float m_CatchPause = 3f;
        [Tooltip("Seconds a caught player is ignored afterwards.")]
        [SerializeField, Min(0f)] private float m_CatchGrace = 6f;

        [Header("Night (the values above are his daytime ones)")]
        [SerializeField, Min(0.1f)] private float m_NightPatrolSpeed = 2.4f;
        [SerializeField, Min(0.1f)] private float m_NightInvestigateSpeed = 3.4f;
        [Tooltip("Still below a sprint (5.5), so running away works, just not by much.")]
        [SerializeField, Min(0.1f)] private float m_NightChaseSpeed = 4.9f;
        [SerializeField, Min(0f)] private float m_NightSightDistance = 18f;
        [SerializeField, Min(0f)] private float m_NightHearRadius = 22f;
        [Tooltip("Noise meter hearing at night: every noise counts this many times over.")]
        [SerializeField, Min(0f)] private float m_NightHearing = 1.8f;
        [Tooltip("Chance a night patrol point is picked near a player rather than anywhere.")]
        [SerializeField, Range(0f, 1f)] private float m_NightHuntChance = 0.6f;
        [Tooltip("The same by day, so one keeper still finds players on a big map.")]
        [SerializeField, Range(0f, 1f)] private float m_DayHuntChance = 0.35f;
        [Tooltip("How far from the player those hunting patrol points can be.")]
        [SerializeField, Min(0f)] private float m_HuntSpread = 7f;

        [Header("At scale (one hunter, a massive map)")]
        [Tooltip("Size of the cells noise is remembered in.")]
        [SerializeField, Min(1f)] private float m_HeatCell = 20f;
        [Tooltip("Seconds for remembered noise to halve.")]
        [SerializeField, Min(1f)] private float m_HeatHalfLife = 45f;
        [Tooltip("Remembered noise a cell needs before he drifts towards it.")]
        [SerializeField, Min(0f)] private float m_MinHeat = 6f;
        [Tooltip("Chance a patrol point is picked near the loudest recent activity (when not hunting a player).")]
        [SerializeField, Range(0f, 1f)] private float m_DriftChance = 0.6f;
        [SerializeField, Min(0f)] private float m_DriftSpread = 12f;
        [Tooltip("Hunting prefers isolated players: each metre to their nearest teammate adds this much weight.")]
        [SerializeField, Min(0f)] private float m_IsolationWeight = 0.05f;
        [Tooltip("Farther than this from every player (outside safety), he starts to speed up.")]
        [SerializeField, Min(0f)] private float m_CatchUpFrom = 50f;
        [Tooltip("At this distance from everyone he moves at the full catch-up speed.")]
        [SerializeField, Min(1f)] private float m_CatchUpAt = 140f;
        [Tooltip("Patrol and investigate speeds are multiplied by up to this when far from everyone.")]
        [SerializeField, Min(1f)] private float m_CatchUpMax = 2.5f;
        [Tooltip("Louder noises carry further: hearing radius grows with the square root of loudness over this.")]
        [SerializeField, Min(0.1f)] private float m_LoudnessRef = 5f;
        [SerializeField, Min(1f)] private float m_MaxHearScale = 3f;

        private readonly Dictionary<Vector2Int, Vector2> m_Heat = new(); // cell -> (amount, time it was last decayed)
        private float m_CatchUp = 1f;

        private readonly NetworkVariable<GroundskeeperState> m_State = new(GroundskeeperState.Waiting);

        private NavMeshAgent m_Agent;
        private readonly RaycastHit[] m_Hits = new RaycastHit[8];
        private NavMeshPath m_Path;

        private PlayerController m_Target;
        private Vector3 m_LastSeenPosition;
        private float m_LastSeenTime;
        private Vector3 m_InvestigatePosition;
        // Where he's ultimately heading, and whether the current destination is only a leg of the way there.
        private Vector3 m_Goal;
        private bool m_OnLeg;
        private float m_StateTimer;
        private bool m_LookingAround;
        private float m_NextPerception;

        public GroundskeeperState State => m_State.Value;

        /// <summary>Whether he's on his night behaviour.</summary>
        public bool IsNight => m_DayNight != null && m_DayNight.IsNight;

        private float PatrolSpeed => IsNight ? m_NightPatrolSpeed : m_PatrolSpeed;
        private float InvestigateSpeed => IsNight ? m_NightInvestigateSpeed : m_InvestigateSpeed;
        private float ChaseSpeed => IsNight ? m_NightChaseSpeed : m_ChaseSpeed;
        private float SightDistance => IsNight ? m_NightSightDistance : m_SightDistance;
        private float HearRadius => IsNight ? m_NightHearRadius : m_HearRadius;

        /// <summary>Host only: the patrol and investigate speed multiplier from being far from everyone.</summary>
        public float CatchUp => m_CatchUp;

        /// <summary>Host only: the middle of the cell with the most remembered noise, and how much.</summary>
        public bool TryGetHotSpot(out Vector3 position, out float heat)
        {
            position = default;
            heat = 0f;
            var bestCell = default(Vector2Int);
            foreach (var cell in m_Heat.Keys)
            {
                var amount = HeatAt(cell);
                if (amount > heat)
                {
                    heat = amount;
                    bestCell = cell;
                }
            }
            if (heat <= 0f)
            {
                return false;
            }
            position = new Vector3((bestCell.x + 0.5f) * m_HeatCell, 0f, (bestCell.y + 0.5f) * m_HeatCell);
            return true;
        }

        private float HeatAt(Vector2Int cell)
        {
            if (!m_Heat.TryGetValue(cell, out var entry))
            {
                return 0f;
            }
            return entry.x * Mathf.Pow(0.5f, (Time.time - entry.y) / m_HeatHalfLife);
        }

        private void Remember(Vector3 position, float amount)
        {
            var cell = new Vector2Int(Mathf.FloorToInt(position.x / m_HeatCell), Mathf.FloorToInt(position.z / m_HeatCell));
            m_Heat[cell] = new Vector2(HeatAt(cell) + amount, Time.time);
            if (m_Heat.Count > 256)
            {
                // Forget the faintest cells.
                var faint = new List<Vector2Int>();
                foreach (var key in m_Heat.Keys)
                {
                    if (HeatAt(key) < 0.5f)
                    {
                        faint.Add(key);
                    }
                }
                foreach (var key in faint)
                {
                    m_Heat.Remove(key);
                }
            }
        }

        // Far from everyone he speeds up, so one hunter is never stranded on the far side of a massive map.
        private void UpdateCatchUp()
        {
            var nearest = float.MaxValue;
            foreach (var client in NetworkManager.ConnectedClientsList)
            {
                if (client.PlayerObject != null && client.PlayerObject.TryGetComponent<PlayerController>(out var player) && !IsSafe(player))
                {
                    nearest = Mathf.Min(nearest, FlatDistance(transform.position, player.transform.position));
                }
            }
            m_CatchUp = nearest == float.MaxValue ? 1f
                : Mathf.Lerp(1f, m_CatchUpMax, Mathf.InverseLerp(m_CatchUpFrom, m_CatchUpAt, nearest));
            if (!m_Agent.enabled)
            {
                return;
            }
            var state = m_State.Value;
            if (state == GroundskeeperState.Patrol)
            {
                m_Agent.speed = PatrolSpeed * m_CatchUp;
            }
            else if (state == GroundskeeperState.Investigate)
            {
                m_Agent.speed = InvestigateSpeed * m_CatchUp;
            }
        }

        /// <summary>Host only, for tuning: while true he stands still and ignores everything.</summary>
        public bool Paused
        {
            get => m_Paused;
            set
            {
                if (m_Paused == value || !IsServer)
                {
                    return;
                }
                m_Paused = value;
                if (m_Agent != null && m_Agent.enabled)
                {
                    m_Agent.isStopped = value;
                    if (!value && m_State.Value != GroundskeeperState.Waiting)
                    {
                        StartPatrol();
                    }
                }
            }
        }

        private bool m_Paused;

        /// <summary>Host only: who he's chasing, or null.</summary>
        public PlayerController Target => m_Target;

        /// <summary>Host only: a player was caught (client id).</summary>
        public event Action<ulong> CaughtPlayer;

        private void Awake()
        {
            m_Agent = GetComponent<NavMeshAgent>();
            m_Agent.enabled = false;
            m_Path = new NavMeshPath();
        }

        public override void OnNetworkSpawn()
        {
            m_State.OnValueChanged += OnStateChanged;
            ApplyLantern(m_State.Value);
            if (IsServer && m_Noise != null)
            {
                m_Noise.Heard += OnHeard;
                m_Noise.ThresholdReached += OnThresholdReached;
            }
            if (IsServer && m_DayNight != null)
            {
                m_DayNight.NightChanged += OnNightChanged;
                OnNightChanged(m_DayNight.IsNight);
            }
        }

        // Host only: hearing and pace follow the time of day at once, mid-patrol or mid-chase.
        private void OnNightChanged(bool night)
        {
            if (m_Noise != null)
            {
                m_Noise.HearingMultiplier = night ? m_NightHearing : 1f;
            }
            if (!m_Agent.enabled)
            {
                return;
            }
            m_Agent.speed = m_State.Value switch
            {
                GroundskeeperState.Chase => ChaseSpeed,
                GroundskeeperState.Investigate => InvestigateSpeed,
                _ => PatrolSpeed,
            };
        }

        public override void OnNetworkDespawn()
        {
            m_State.OnValueChanged -= OnStateChanged;
            if (m_Noise != null)
            {
                m_Noise.Heard -= OnHeard;
                m_Noise.ThresholdReached -= OnThresholdReached;
            }
            if (m_DayNight != null)
            {
                m_DayNight.NightChanged -= OnNightChanged;
            }
            m_Agent.enabled = false;
        }

        private void OnStateChanged(GroundskeeperState previous, GroundskeeperState current) => ApplyLantern(current);

        private void ApplyLantern(GroundskeeperState state)
        {
            if (m_Lantern == null)
            {
                return;
            }
            m_Lantern.color = state switch
            {
                GroundskeeperState.Chase => m_ChaseLight,
                GroundskeeperState.Investigate => m_AlertLight,
                _ => m_CalmLight,
            };
        }

        // ---------------------------------------------------------------- host

        private void Update()
        {
            if (!IsServer || !IsSpawned)
            {
                return;
            }
            if (m_State.Value == GroundskeeperState.Waiting)
            {
                TryStart();
                return;
            }
            if (m_Paused)
            {
                return;
            }

            if (Time.time >= m_NextPerception && m_State.Value != GroundskeeperState.Caught)
            {
                m_NextPerception = Time.time + m_PerceptionInterval;
                Perceive();
                UpdateCatchUp();
            }

            switch (m_State.Value)
            {
                case GroundskeeperState.Patrol:
                    UpdatePatrol();
                    break;
                case GroundskeeperState.Investigate:
                    UpdateInvestigate();
                    break;
                case GroundskeeperState.Chase:
                    UpdateChase();
                    break;
                case GroundskeeperState.Caught:
                    if (Time.time >= m_StateTimer)
                    {
                        StartPatrol();
                    }
                    break;
            }
        }

        private void TryStart()
        {
            if (m_NavMesh == null || !m_NavMesh.IsReady)
            {
                return;
            }
            if (NavMesh.SamplePosition(transform.position, out var hit, 30f, NavMesh.AllAreas))
            {
                transform.position = hit.position;
            }
            m_Agent.enabled = true;
            StartPatrol();
        }

        private void SetState(GroundskeeperState state)
        {
            m_State.Value = state;
        }

        private void StartPatrol()
        {
            m_Target = null;
            m_Agent.isStopped = false;
            m_Agent.speed = PatrolSpeed;
            SetState(GroundskeeperState.Patrol);
            m_StateTimer = 0f;
            GoToRandomPatrolPoint();
        }

        private void UpdatePatrol()
        {
            if (!Arrived() || ContinueLeg())
            {
                return;
            }
            if (m_StateTimer <= 0f)
            {
                m_StateTimer = Time.time + UnityEngine.Random.Range(m_PatrolPause.x, m_PatrolPause.y);
            }
            else if (Time.time >= m_StateTimer)
            {
                m_StateTimer = 0f;
                GoToRandomPatrolPoint();
            }
        }

        private void GoToRandomPatrolPoint()
        {
            // At night he hunts: often heads for somewhere near a player, without knowing exactly where.
            // By day he sometimes does too, so one keeper stays a threat on a big map.
            var hunted = UnityEngine.Random.value < (IsNight ? m_NightHuntChance : m_DayHuntChance) ? PickHuntedPlayer() : null;
            // Otherwise he often drifts towards wherever the team has been loudest lately.
            var hotSpot = default(Vector3);
            var drift = hunted == null && UnityEngine.Random.value < m_DriftChance && TryGetHotSpot(out hotSpot, out var heat) && heat >= m_MinHeat;
            var area = PatrolArea;
            for (var i = 0; i < 12; i++)
            {
                var min = area.min;
                var max = area.max;
                var probe = new Vector3(UnityEngine.Random.Range(min.x, max.x), 0f, UnityEngine.Random.Range(min.z, max.z));
                if (hunted != null)
                {
                    var near = UnityEngine.Random.insideUnitCircle * m_HuntSpread;
                    probe = new Vector3(hunted.transform.position.x + near.x, 0f, hunted.transform.position.z + near.y);
                }
                else if (drift)
                {
                    var near = UnityEngine.Random.insideUnitCircle * m_DriftSpread;
                    probe = new Vector3(hotSpot.x + near.x, 0f, hotSpot.z + near.y);
                }
                if (TryReach(probe, out var point, out var goal, out var leg))
                {
                    m_Goal = goal;
                    m_OnLeg = leg;
                    m_Agent.SetDestination(point);
                    return;
                }
            }
        }

        private PlayerController PickHuntedPlayer()
        {
            // He prefers isolated players: weighted by how far each is from their nearest teammate.
            var players = new List<PlayerController>();
            foreach (var client in NetworkManager.ConnectedClientsList)
            {
                if (client.PlayerObject != null && client.PlayerObject.TryGetComponent<PlayerController>(out var player) && !IsSafe(player))
                {
                    players.Add(player);
                }
            }
            PlayerController pick = null;
            var total = 0f;
            foreach (var player in players)
            {
                var alone = 0f;
                var nearest = float.MaxValue;
                foreach (var other in players)
                {
                    if (other != player)
                    {
                        nearest = Mathf.Min(nearest, FlatDistance(player.transform.position, other.transform.position));
                    }
                }
                if (nearest < float.MaxValue)
                {
                    alone = Mathf.Min(nearest, 200f);
                }
                var weight = 1f + alone * m_IsolationWeight;
                total += weight;
                if (UnityEngine.Random.value * total < weight)
                {
                    pick = player;
                }
            }
            return pick;
        }

        /// <summary>
        /// A reachable point on the ground near <paramref name="probe"/> (not on a roof or a counter): the
        /// <paramref name="goal"/>, and where to walk now (<paramref name="point"/>). On a big map the path search
        /// can run out before a far goal; then <paramref name="point"/> is as far as it got (<paramref name="leg"/>
        /// is true), as long as that brings him meaningfully closer, and he carries on from there.
        /// </summary>
        private bool TryReach(Vector3 probe, out Vector3 point, out Vector3 goal, out bool leg)
        {
            point = default;
            goal = default;
            leg = false;
            if (!NavMesh.SamplePosition(probe, out var hit, 2.5f, NavMesh.AllAreas) || Mathf.Abs(hit.position.y - probe.y) > 0.4f)
            {
                return false;
            }
            if (!m_Agent.CalculatePath(hit.position, m_Path))
            {
                return false;
            }
            goal = hit.position;
            if (m_Path.status == NavMeshPathStatus.PathComplete)
            {
                point = goal;
                return true;
            }
            if (m_Path.status == NavMeshPathStatus.PathPartial && m_Path.corners.Length > 1)
            {
                var end = m_Path.corners[m_Path.corners.Length - 1];
                if (FlatDistance(end, goal) < FlatDistance(transform.position, goal) - 10f)
                {
                    point = end;
                    leg = true;
                    return true;
                }
            }
            return false;
        }

        /// <summary>At the end of a leg: sets off on the next one and returns true, or false if he's there.</summary>
        private bool ContinueLeg()
        {
            if (!m_OnLeg)
            {
                return false;
            }
            if (TryReach(m_Goal, out var point, out _, out var leg))
            {
                m_OnLeg = leg;
                m_Agent.SetDestination(point);
                return true;
            }
            m_OnLeg = false;
            return false;
        }

        private void OnHeard(Vector3 position, float amount)
        {
            Remember(position, amount);
            var state = m_State.Value;
            if (state != GroundskeeperState.Patrol && state != GroundskeeperState.Investigate)
            {
                return;
            }
            // Louder noises carry further: a digging machine is heard much farther off than a shovel.
            var scale = Mathf.Clamp(Mathf.Sqrt(amount / m_LoudnessRef), 1f, m_MaxHearScale);
            if (FlatDistance(transform.position, position) <= HearRadius * scale)
            {
                StartInvestigate(position);
            }
        }

        private void OnThresholdReached(Vector3 position)
        {
            var state = m_State.Value;
            if (state == GroundskeeperState.Patrol || state == GroundskeeperState.Investigate)
            {
                StartInvestigate(position);
            }
        }

        private void StartInvestigate(Vector3 position)
        {
            if (!TryReach(new Vector3(position.x, 0f, position.z), out var point, out var goal, out var leg))
            {
                return;
            }
            m_Target = null;
            m_InvestigatePosition = goal;
            m_Goal = goal;
            m_OnLeg = leg;
            m_LookingAround = false;
            m_Agent.isStopped = false;
            m_Agent.speed = InvestigateSpeed * m_CatchUp;
            m_Agent.SetDestination(point);
            SetState(GroundskeeperState.Investigate);
        }

        private void UpdateInvestigate()
        {
            if (!m_LookingAround)
            {
                if (Arrived() && !ContinueLeg())
                {
                    m_LookingAround = true;
                    m_StateTimer = Time.time + m_LookAroundTime;
                }
                return;
            }
            transform.Rotate(0f, 70f * Time.deltaTime, 0f);
            if (Time.time >= m_StateTimer)
            {
                StartPatrol();
            }
        }

        private void Perceive()
        {
            var seen = FindVisiblePlayer();
            if (seen == null)
            {
                return;
            }
            if (m_State.Value != GroundskeeperState.Chase || seen == m_Target)
            {
                m_LastSeenPosition = seen.transform.position;
                m_LastSeenTime = Time.time;
            }
            if (m_State.Value != GroundskeeperState.Chase)
            {
                m_Target = seen;
                m_Agent.isStopped = false;
                m_Agent.speed = ChaseSpeed;
                SetState(GroundskeeperState.Chase);
            }
        }

        private void UpdateChase()
        {
            if (m_Target == null || !m_Target.IsSpawned || IsSafe(m_Target))
            {
                GiveUpChase();
                return;
            }
            if (Time.time - m_LastSeenTime > m_LoseAfter)
            {
                GiveUpChase();
                return;
            }
            // Head for where he last saw them; perception refreshes that while they're in sight.
            if ((m_Agent.destination - m_LastSeenPosition).sqrMagnitude > 0.25f)
            {
                m_Agent.SetDestination(m_LastSeenPosition);
            }
            if (FlatDistance(transform.position, m_Target.transform.position) <= m_CatchDistance && CanSee(m_Target, m_CatchDistance + 1f, 360f))
            {
                Catch(m_Target);
            }
        }

        private void GiveUpChase()
        {
            var lastSeen = m_LastSeenPosition;
            m_Target = null;
            StartInvestigate(lastSeen);
            if (m_State.Value == GroundskeeperState.Chase)
            {
                StartPatrol();
            }
        }

        private void Catch(PlayerController player)
        {
            var (valuables, bones) = player.TryGetComponent<PlayerLoot>(out var loot) ? loot.ServerEmpty() : (0, 0);
            if ((valuables > 0 || bones > 0) && m_SackPrefab != null)
            {
                var ground = player.transform.position;
                ground.y = 0f;
                LootSack.ServerDrop(m_SackPrefab, ground, valuables, bones);
            }

            var wake = m_Spawner != null ? m_Spawner.PickSpawnPoint() : null;
            var wakePosition = wake != null ? wake.position : Vector3.zero;
            var wakeRotation = wake != null ? wake.rotation : Quaternion.identity;
            if (player.TryGetComponent<PlayerCatch>(out var caught))
            {
                caught.ServerCatch(wakePosition, wakeRotation, valuables, bones);
            }

            m_Target = null;
            m_Agent.isStopped = true;
            m_StateTimer = Time.time + m_CatchPause;
            SetState(GroundskeeperState.Caught);
            CaughtPlayer?.Invoke(player.OwnerClientId);
        }

        private PlayerController FindVisiblePlayer()
        {
            PlayerController best = null;
            var bestDistance = float.MaxValue;
            foreach (var client in NetworkManager.ConnectedClientsList)
            {
                var playerObject = client.PlayerObject;
                if (playerObject == null || !playerObject.TryGetComponent<PlayerController>(out var player) || IsSafe(player))
                {
                    continue;
                }
                if (player.TryGetComponent<PlayerCatch>(out var caught) && Time.time - caught.LastCaughtTime < m_CatchGrace)
                {
                    continue;
                }
                var distance = FlatDistance(transform.position, player.transform.position);
                var range = SightRange(player);
                var visible = distance <= m_SenseRadius ? CanSee(player, m_SenseRadius, 360f) : CanSee(player, range, m_FieldOfView);
                if (visible && distance < bestDistance)
                {
                    best = player;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>How far he can see this player: a lit lantern carries far at night, darkness hides.</summary>
        public float SightRange(PlayerController player)
        {
            var range = player.IsCrouching ? SightDistance * m_CrouchSightFactor : SightDistance;
            if (IsNight)
            {
                var lit = player.TryGetComponent<PlayerLantern>(out var lantern) && lantern.IsLit;
                range *= lit ? m_LanternSightFactor : m_DarkSightFactor;
            }
            return range;
        }

        private bool CanSee(PlayerController player, float range, float fieldOfView)
        {
            var eye = m_Eye != null ? m_Eye.position : transform.position + Vector3.up * 1.8f;
            var target = player.transform.position + Vector3.up * (player.IsCrouching ? 0.7f : 1.3f);
            var toTarget = target - eye;
            var distance = toTarget.magnitude;
            if (distance > range + 1f)
            {
                return false;
            }
            var flat = new Vector3(toTarget.x, 0f, toTarget.z);
            if (fieldOfView < 360f && flat.sqrMagnitude > 0.01f && Vector3.Angle(transform.forward, flat) > fieldOfView * 0.5f)
            {
                return false;
            }
            // Blocked if the nearest thing on the line (other than himself) isn't the player.
            var count = Physics.RaycastNonAlloc(eye, toTarget / distance, m_Hits, distance, ~0, QueryTriggerInteraction.Ignore);
            var nearest = float.MaxValue;
            Collider blocker = null;
            for (var i = 0; i < count; i++)
            {
                var hit = m_Hits[i];
                if (hit.collider.transform.IsChildOf(transform) || hit.distance >= nearest)
                {
                    continue;
                }
                nearest = hit.distance;
                blocker = hit.collider;
            }
            return blocker == null || blocker.transform.IsChildOf(player.transform);
        }

        private bool IsSafe(PlayerController player) =>
            (m_SafeZone != null && m_SafeZone.InShed(player.transform.position)) || SafeZone.Contains(player.transform.position);

        private Bounds PatrolArea
        {
            get
            {
                if (m_Field == null || m_Field.Layout == null)
                {
                    return m_PatrolArea;
                }
                var settings = m_Field.Layout.Settings;
                var side = settings.Size - 2f * settings.EdgeBand;
                return new Bounds(Vector3.zero, new Vector3(side, 2f, side));
            }
        }

        private bool Arrived() =>
            !m_Agent.pathPending && m_Agent.remainingDistance <= m_Agent.stoppingDistance + 0.3f;

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f;
            b.y = 0f;
            return Vector3.Distance(a, b);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.6f);
            var area = PatrolArea;
            Gizmos.DrawWireCube(area.center, area.size);
            Gizmos.color = new Color(1f, 0.6f, 0.2f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, m_HearRadius);
            Gizmos.color = new Color(1f, 0.2f, 0.1f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, m_SightDistance);
        }
    }
}
