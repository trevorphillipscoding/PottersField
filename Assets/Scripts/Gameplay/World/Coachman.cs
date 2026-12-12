using System;
using System.Collections.Generic;
using Unity.AI.Navigation;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The skeleton coachman and his hearse: the team's taxi, paid in bones from the team bank. He waits at a
    /// stop (the shed, or outside a safe zone's door). Hire him there to ride to another stop; for a few seconds
    /// before he leaves, teammates can climb aboard too. Whistling (pause menu) brings him to where you stand
    /// for a bigger fare. The hearse flies straight over the ground, through the graves, and it's loud: the host
    /// adds its noise to the <see cref="NoiseMeter"/> as it goes, so a ride can pull the Groundskeeper. Jump
    /// hops off at any time.
    /// The host moves the hearse (synced by its NetworkTransform) and keeps the list of riders; each rider's own
    /// machine sits its player on a seat (<see cref="PlayerController.Seat"/>) and puts them down beside the
    /// hearse when they're no longer aboard.
    /// </summary>
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    public sealed class Coachman : NetworkBehaviour, IInteractable, INetworkUpdateSystem
    {
        public enum Phase : byte
        {
            /// <summary>Waiting at a stop, or where he was whistled to.</summary>
            Parked,
            /// <summary>Hired: leaving soon, teammates can still climb aboard.</summary>
            Boarding,
            /// <summary>On the way to a stop, or to whoever whistled.</summary>
            Travelling,
        }

        /// <summary>A place he can be hired to go.</summary>
        public readonly struct Stop
        {
            /// <summary>Lower case, to read inside a sentence ("ride to the crypt").</summary>
            public readonly string Name;
            public readonly Vector3 Position;
            public readonly float Yaw;

            public Stop(string name, Vector3 position, float yaw)
            {
                Name = name;
                Position = position;
                Yaw = yaw;
            }
        }

        private const int WhistleDestination = -2;

        [SerializeField] private TeamBank m_Bank;
        [SerializeField] private NoiseMeter m_Noise;

        [Header("Stops")]
        [Tooltip("Where he waits outside the shed's door.")]
        [SerializeField] private Vector3 m_ShedStop = new(0f, 0f, -17f);
        [SerializeField] private float m_ShedStopYaw = 90f;
        [Tooltip("How far in front of a safe zone's door he stops.")]
        [SerializeField, Min(1f)] private float m_DoorClearance = 5f;

        [Header("Travel")]
        [SerializeField, Min(1f)] private float m_Speed = 16f;
        [Tooltip("Seconds between being hired and leaving, for teammates to climb aboard.")]
        [SerializeField, Min(0f)] private float m_BoardingTime = 4f;
        [Tooltip("Furthest a player can be from the hearse to hire it, board it or have it whistled to them.")]
        [SerializeField, Min(1f)] private float m_Reach = 5f;
        [Tooltip("Whistling does nothing if he's already this close.")]
        [SerializeField, Min(1f)] private float m_WhistleMinDistance = 12f;
        [SerializeField, Min(0f)] private float m_HoverHeight = 0.15f;

        [Header("Fares (bones from the team bank)")]
        [SerializeField, Min(0)] private int m_Fare = 1;
        [SerializeField, Min(0)] private int m_WhistleFare = 3;
        [Tooltip("One more bone for every this many metres of the trip.")]
        [SerializeField, Min(10f)] private float m_MetresPerBone = 150f;

        [Header("Noise")]
        [Tooltip("Noise per second while the hearse is moving.")]
        [SerializeField, Min(0f)] private float m_NoisePerSecond = 6f;

        [Header("Look")]
        [SerializeField] private Material m_Wood;
        [SerializeField] private Material m_Bone;
        [SerializeField] private Material m_Dark;
        [SerializeField] private Material m_Glass;
        [SerializeField] private Color m_LanternColor = new(0.55f, 1f, 0.6f);

        private readonly NetworkVariable<Phase> m_Phase = new();
        private readonly NetworkVariable<int> m_AtStop = new(-1);
        private readonly NetworkVariable<int> m_Destination = new(-1);
        private readonly NetworkVariable<float> m_DepartAt = new();
        private NetworkList<ulong> m_Riders;

        private readonly List<Stop> m_Stops = new();
        private readonly List<Transform> m_Seats = new();
        private int m_StopsFromZones = -1;
        private Vector3 m_Target;
        private float m_TargetYaw;
        private float m_NoiseAt;
        private float m_NoiseGathered;
        private InputAction m_Jump;
        private bool m_LocalRiding;
        private bool m_SkipDismount;
        private readonly Dictionary<ulong, PlayerController> m_Players = new();

        /// <summary>Raised on the local machine when its player asks to hire him (opens the travel screen).</summary>
        public static event Action<Coachman> TravelRequested;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => TravelRequested = null;

        public Phase CurrentPhase => m_Phase.Value;

        /// <summary>The stop he's waiting at, or -1 if he's elsewhere.</summary>
        public int AtStop => m_AtStop.Value;

        public TeamBank Bank => m_Bank;

        /// <summary>The stops in a fixed order every machine agrees on: the shed first, then the safe zones.</summary>
        public IReadOnlyList<Stop> Stops
        {
            get
            {
                RefreshStops();
                return m_Stops;
            }
        }

        /// <summary>Whether the local player is aboard.</summary>
        public bool LocalRiding => m_LocalRiding;

        /// <summary>Where he's headed, by name, or null.</summary>
        public string DestinationName
        {
            get
            {
                var d = m_Destination.Value;
                return d == WhistleDestination ? "whoever whistled" : d >= 0 && d < Stops.Count ? Stops[d].Name : null;
            }
        }

        /// <summary>Seconds until he leaves, while boarding.</summary>
        public float SecondsToDeparture => Mathf.Max(0f, m_DepartAt.Value - (float)NetworkManager.ServerTime.Time);

        private void Awake()
        {
            m_Riders = new NetworkList<ulong>();
            BuildHearse();
        }

        public override void OnNetworkSpawn()
        {
            m_Jump = InputSystem.actions.FindAction("Player/Jump", true);
            PlayerCatch.LocalCaught += OnLocalCaught;
            this.RegisterNetworkUpdate(NetworkUpdateStage.PostLateUpdate);
            if (IsServer)
            {
                Park(m_ShedStop, m_ShedStopYaw);
                m_AtStop.Value = 0;
                NetworkManager.OnClientDisconnectCallback += OnClientDisconnect;
            }
        }

        public override void OnNetworkDespawn()
        {
            PlayerCatch.LocalCaught -= OnLocalCaught;
            this.UnregisterAllNetworkUpdates();
            if (NetworkManager != null)
            {
                NetworkManager.OnClientDisconnectCallback -= OnClientDisconnect;
            }
            ReleaseLocalSeat(dismount: false);
        }

        // ------------------------------------------------------------------ stops and fares

        private void RefreshStops()
        {
            var zones = SafeZone.All;
            if (m_StopsFromZones == zones.Count)
            {
                return;
            }
            m_StopsFromZones = zones.Count;
            m_Stops.Clear();
            m_Stops.Add(new Stop("the shed", m_ShedStop, m_ShedStopYaw));

            // Safe zones are built locally from the seed, so every machine has the same ones; sort to agree on order.
            var sorted = new List<SafeZone>(zones);
            sorted.Sort((a, b) =>
            {
                var c = a.transform.position.x.CompareTo(b.transform.position.x);
                return c != 0 ? c : a.transform.position.z.CompareTo(b.transform.position.z);
            });
            foreach (var zone in sorted)
            {
                var door = zone.transform.TransformPoint(new Vector3(0f, 0f, -zone.Interior.extents.z - m_DoorClearance));
                door.y = 0f;
                var name = $"the {zone.Kind.ToString().ToLowerInvariant()}";
                var same = m_Stops.FindAll(s => s.Name.StartsWith(name, StringComparison.Ordinal)).Count;
                m_Stops.Add(new Stop(same > 0 ? $"{name} ({same + 1})" : name, door, zone.transform.eulerAngles.y + 90f));
            }
        }

        private int FareFor(float metres) => Mathf.FloorToInt(metres / m_MetresPerBone);

        /// <summary>Bones to ride from where he is to a stop.</summary>
        public int Fare(int stop) =>
            stop < 0 || stop >= Stops.Count ? 0 : m_Fare + FareFor(Flat(Stops[stop].Position - transform.position));

        /// <summary>Bones to whistle him to a position.</summary>
        public int WhistleFare(Vector3 position) => m_WhistleFare + FareFor(Flat(position - transform.position));

        /// <summary>Metres from the hearse to a position, along the ground.</summary>
        public float DistanceTo(Vector3 position) => Flat(position - transform.position);

        /// <summary>Whether a player at this position could whistle him now (ignoring the fare).</summary>
        public bool CanWhistleFrom(Vector3 position) =>
            m_Phase.Value == Phase.Parked && m_Riders.Count == 0 && DistanceTo(position) > m_WhistleMinDistance;

        public bool InReach(Vector3 position) => DistanceTo(position) <= m_Reach;

        private static float Flat(Vector3 v)
        {
            v.y = 0f;
            return v.magnitude;
        }

        // ------------------------------------------------------------------ interaction

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = false;
            if (m_LocalRiding)
            {
                return null;
            }
            switch (m_Phase.Value)
            {
                case Phase.Boarding:
                    available = m_Riders.Count < m_Seats.Count;
                    return available
                        ? $"Climb aboard for {DestinationName} (leaving in {Mathf.CeilToInt(SecondsToDeparture)} s)"
                        : "The hearse is full";
                case Phase.Travelling:
                    return "The coachman is on his way";
                default:
                    available = m_Bank != null;
                    return "Hire the coachman";
            }
        }

        public void Interact(PlayerController player)
        {
            if (m_Phase.Value == Phase.Boarding)
            {
                BoardRpc();
            }
            else if (m_Phase.Value == Phase.Parked)
            {
                TravelRequested?.Invoke(this);
            }
        }

        /// <summary>Asks the host to take this player (and anyone who climbs aboard) to a stop.</summary>
        public void RequestRide(int stop) => RideRpc(stop);

        /// <summary>Asks the host to bring the hearse to this player.</summary>
        public void RequestWhistle() => WhistleRpc();

        [Rpc(SendTo.Server)]
        private void RideRpc(int stop, RpcParams rpcParams = default)
        {
            var sender = rpcParams.Receive.SenderClientId;
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(sender);
            if (player == null || m_Phase.Value != Phase.Parked || stop < 0 || stop >= Stops.Count || stop == m_AtStop.Value
                || !InReach(player.transform.position) || !TryPay(Fare(stop)))
            {
                return;
            }
            m_Riders.Clear();
            m_Riders.Add(sender);
            m_Destination.Value = stop;
            m_DepartAt.Value = (float)NetworkManager.ServerTime.Time + m_BoardingTime;
            m_Phase.Value = Phase.Boarding;
        }

        [Rpc(SendTo.Server)]
        private void BoardRpc(RpcParams rpcParams = default)
        {
            var sender = rpcParams.Receive.SenderClientId;
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(sender);
            if (player != null && m_Phase.Value == Phase.Boarding && !m_Riders.Contains(sender)
                && m_Riders.Count < m_Seats.Count && InReach(player.transform.position))
            {
                m_Riders.Add(sender);
            }
        }

        [Rpc(SendTo.Server)]
        private void HopOffRpc(RpcParams rpcParams = default)
        {
            m_Riders.Remove(rpcParams.Receive.SenderClientId);
        }

        [Rpc(SendTo.Server)]
        private void WhistleRpc(RpcParams rpcParams = default)
        {
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (player == null || !CanWhistleFrom(player.transform.position) || !TryPay(WhistleFare(player.transform.position)))
            {
                return;
            }
            // Pull up a few metres short of them, side-on.
            var from = player.transform.position;
            var toward = transform.position - from;
            toward.y = 0f;
            var stopAt = from + (toward.sqrMagnitude > 0.01f ? toward.normalized : Vector3.forward) * 4f;
            var heading = Quaternion.LookRotation(from - transform.position).eulerAngles.y;
            m_Destination.Value = WhistleDestination;
            m_AtStop.Value = -1;
            Depart(new Vector3(stopAt.x, 0f, stopAt.z), heading + 90f);
        }

        private bool TryPay(int bones)
        {
            if (m_Bank == null || m_Bank.Bones < bones)
            {
                return false;
            }
            m_Bank.ServerGrant(0, -bones);
            return true;
        }

        private void OnClientDisconnect(ulong clientId)
        {
            if (IsServer)
            {
                m_Riders.Remove(clientId);
            }
        }

        // ------------------------------------------------------------------ moving (host)

        private void Park(Vector3 position, float yaw)
        {
            transform.SetPositionAndRotation(position + Vector3.up * m_HoverHeight, Quaternion.Euler(0f, yaw, 0f));
            m_Phase.Value = Phase.Parked;
        }

        private void Depart(Vector3 target, float yaw)
        {
            m_Target = target + Vector3.up * m_HoverHeight;
            m_TargetYaw = yaw;
            m_Phase.Value = Phase.Travelling;
        }

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }
            if (IsServer)
            {
                ServerUpdate();
            }
            UpdateLocalRider();
        }

        private void ServerUpdate()
        {
            switch (m_Phase.Value)
            {
                case Phase.Boarding:
                    if (NetworkManager.ServerTime.Time >= m_DepartAt.Value)
                    {
                        var stop = Stops[m_Destination.Value];
                        m_AtStop.Value = -1;
                        Depart(stop.Position, stop.Yaw);
                    }
                    break;
                case Phase.Travelling:
                    Travel();
                    break;
            }
        }

        private void Travel()
        {
            var position = transform.position;
            var offset = m_Target - position;
            var remaining = offset.magnitude;
            var step = m_Speed * Time.deltaTime;
            if (remaining > 0.5f)
            {
                var face = Quaternion.LookRotation(new Vector3(offset.x, 0f, offset.z));
                transform.rotation = Quaternion.RotateTowards(transform.rotation, face, 240f * Time.deltaTime);
            }
            transform.position = Vector3.MoveTowards(position, m_Target, step);

            m_NoiseGathered += m_NoisePerSecond * Time.deltaTime;
            if (Time.time >= m_NoiseAt)
            {
                m_NoiseAt = Time.time + 1f;
                if (m_Noise != null && m_NoiseGathered > 0f)
                {
                    m_Noise.AddNoise(transform.position, m_NoiseGathered);
                }
                m_NoiseGathered = 0f;
            }

            if (remaining <= step)
            {
                var destination = m_Destination.Value;
                Park(m_Target - Vector3.up * m_HoverHeight, m_TargetYaw);
                m_AtStop.Value = destination >= 0 ? destination : -1;
                m_Destination.Value = -1;
                m_Riders.Clear(); // Everyone gets down.
            }
        }

        // ------------------------------------------------------------------ riding (each machine, its own player)

        private void UpdateLocalRider()
        {
            var player = PlayerController.Local;
            var riding = player != null && NetworkManager != null && m_Riders.Contains(NetworkManager.LocalClientId);
            if (riding)
            {
                var seat = m_Seats[Mathf.Clamp(m_Riders.IndexOf(NetworkManager.LocalClientId), 0, m_Seats.Count - 1)];
                player.Seat = seat;
                m_LocalRiding = true;
                if (player.InputEnabled && m_Jump.WasPressedThisFrame())
                {
                    HopOffRpc();
                }
            }
            else if (m_LocalRiding)
            {
                ReleaseLocalSeat(dismount: !m_SkipDismount);
            }
            m_SkipDismount = false;
        }

        private void ReleaseLocalSeat(bool dismount)
        {
            m_LocalRiding = false;
            var player = PlayerController.Local;
            if (player == null || player.Seat == null)
            {
                return;
            }
            player.Seat = null;
            if (!dismount)
            {
                return;
            }
            // Down beside the hearse, clear of it.
            var at = transform.position + transform.right * 2.4f;
            at.y = 0.05f;
            player.transform.position = at;
            var nt = player.GetComponent<Unity.Netcode.Components.NetworkTransform>();
            if (nt != null)
            {
                nt.Teleport(at, player.transform.rotation, player.transform.localScale);
            }
        }

        // Other players' riders: their own positions reach us late, so at speed they'd trail behind the hearse.
        // Sit them on their seats here instead, after NetworkTransform has applied this frame's (late) position;
        // once they're off, their synced position takes over again.
        public void NetworkUpdate(NetworkUpdateStage updateStage)
        {
            if (updateStage != NetworkUpdateStage.PostLateUpdate || !IsSpawned || m_Riders.Count == 0 || NetworkManager == null)
            {
                return;
            }
            for (var i = 0; i < m_Riders.Count && i < m_Seats.Count; i++)
            {
                var id = m_Riders[i];
                if (id == NetworkManager.LocalClientId)
                {
                    continue;
                }
                if (!m_Players.TryGetValue(id, out var rider) || rider == null)
                {
                    rider = FindRider(id);
                }
                if (rider != null)
                {
                    rider.transform.position = m_Seats[i].position;
                }
            }
        }

        private PlayerController FindRider(ulong clientId)
        {
            foreach (var player in FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude))
            {
                if (player.IsSpawned && player.OwnerClientId == clientId)
                {
                    m_Players[clientId] = player;
                    return player;
                }
            }
            return null;
        }

        // Caught on board: the catch already moved this player to the shed, so just leave the seat.
        private void OnLocalCaught(int valuables, int bones)
        {
            if (m_LocalRiding)
            {
                m_SkipDismount = true;
                ReleaseLocalSeat(dismount: false);
                HopOffRpc();
            }
        }

        // ------------------------------------------------------------------ the hearse (greybox)

        private void BuildHearse()
        {
            var body = new GameObject("Hearse").transform;
            body.SetParent(transform, false);

            // The bed riders sit on, with low sides, a canopy, and wheels.
            Part(body, PrimitiveType.Cube, m_Dark, new Vector3(0f, 0.7f, -0.6f), new Vector3(1.9f, 0.2f, 3.8f));
            Part(body, PrimitiveType.Cube, m_Dark, new Vector3(-0.92f, 1.05f, -0.6f), new Vector3(0.08f, 0.5f, 3.8f));
            Part(body, PrimitiveType.Cube, m_Dark, new Vector3(0.92f, 1.05f, -0.6f), new Vector3(0.08f, 0.5f, 3.8f));
            Part(body, PrimitiveType.Cube, m_Dark, new Vector3(0f, 1.05f, -2.48f), new Vector3(1.9f, 0.5f, 0.08f));
            Part(body, PrimitiveType.Cube, m_Dark, new Vector3(0f, 3.05f, -0.6f), new Vector3(2.1f, 0.12f, 4f));
            foreach (var x in new[] { -0.9f, 0.9f })
            {
                foreach (var z in new[] { -2.4f, 1.2f })
                {
                    Part(body, PrimitiveType.Cube, m_Wood, new Vector3(x, 1.9f, z), new Vector3(0.1f, 2.3f, 0.1f));
                    Part(body, PrimitiveType.Cylinder, m_Dark, new Vector3(x * 1.15f, 0.45f, z), new Vector3(0.9f, 0.06f, 0.9f), new Vector3(0f, 0f, 90f));
                }
            }

            // The coachman on his bench, in a tall hat.
            Part(body, PrimitiveType.Cube, m_Wood, new Vector3(0f, 1.25f, 1.7f), new Vector3(1.4f, 0.25f, 0.6f));
            Part(body, PrimitiveType.Capsule, m_Bone, new Vector3(0f, 1.85f, 1.75f), new Vector3(0.42f, 0.45f, 0.36f));
            Part(body, PrimitiveType.Sphere, m_Bone, new Vector3(0f, 2.5f, 1.75f), new Vector3(0.32f, 0.36f, 0.32f));
            Part(body, PrimitiveType.Cylinder, m_Dark, new Vector3(0f, 2.82f, 1.75f), new Vector3(0.3f, 0.16f, 0.3f));
            Part(body, PrimitiveType.Cylinder, m_Dark, new Vector3(0f, 2.68f, 1.75f), new Vector3(0.5f, 0.02f, 0.5f));

            // The horse, what's left of it.
            Part(body, PrimitiveType.Cube, m_Bone, new Vector3(0f, 1.45f, 3.5f), new Vector3(0.55f, 0.55f, 1.6f));
            Part(body, PrimitiveType.Cube, m_Bone, new Vector3(0f, 2.05f, 4.4f), new Vector3(0.28f, 0.55f, 0.6f), new Vector3(35f, 0f, 0f));
            foreach (var x in new[] { -0.2f, 0.2f })
            {
                foreach (var z in new[] { 2.9f, 4.1f })
                {
                    Part(body, PrimitiveType.Cube, m_Bone, new Vector3(x, 0.6f, z), new Vector3(0.1f, 1.2f, 0.1f));
                }
            }

            // A sickly lantern so you can find him at night.
            var lantern = Part(body, PrimitiveType.Cube, m_Glass, new Vector3(0.8f, 2.2f, 1.95f), new Vector3(0.22f, 0.3f, 0.22f));
            var light = lantern.gameObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = m_LanternColor;
            light.intensity = 2.5f;
            light.range = 9f;
            light.shadows = LightShadows.None;

            for (var i = 0; i < 4; i++)
            {
                var seat = new GameObject($"Seat {i + 1}").transform;
                seat.SetParent(body, false);
                seat.localPosition = new Vector3(i % 2 == 0 ? -0.45f : 0.45f, 0.8f, i < 2 ? 0.3f : -1.4f);
                m_Seats.Add(seat);
            }

            // One solid box to aim at and bump into; graves pass through it.
            var box = gameObject.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, 1.4f, 0.9f);
            box.size = new Vector3(2f, 2.8f, 6.8f);

            // It moves, so it's never part of the Groundskeeper's NavMesh.
            var modifier = gameObject.AddComponent<NavMeshModifier>();
            modifier.ignoreFromBuild = true;
            modifier.applyToChildren = true;
        }

        private static Transform Part(Transform parent, PrimitiveType shape, Material material, Vector3 position, Vector3 scale,
            Vector3 euler = default)
        {
            var go = GameObject.CreatePrimitive(shape);
            Destroy(go.GetComponent<Collider>());
            var t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = position;
            t.localRotation = Quaternion.Euler(euler);
            t.localScale = scale;
            if (material != null)
            {
                go.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            return t;
        }
    }
}
