using System.Collections.Generic;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The team's digging machine, the end of the digging curve: a steam digger, then a backhoe, then an
    /// excavator (the "machine" track in the <see cref="EconomyCatalog"/>). Until the team buys one it isn't
    /// there. Once owned it waits by the shed; anyone can call it to where they stand (pause menu), and it
    /// trundles there in a straight line, stopping facing them. Start it with Interact and it digs every closed
    /// grave within its radius of the spot in front of it (where the caller stood) at once, opening them together; it's very loud the whole time, so a job usually brings the
    /// Groundskeeper. Interact again stops it.
    /// The host moves it and digs; its position is synced by its NetworkTransform. Digging goes straight into
    /// the graves (<see cref="GraveField.ServerDig"/>), without the shovel's strike noise: the machine makes its
    /// own.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DiggingMachine : NetworkBehaviour, IInteractable
    {
        public enum Phase : byte
        {
            /// <summary>Waiting wherever it was left (at first, by the shed).</summary>
            Parked,
            Travelling,
            Digging,
        }

        public const string Track = "machine";

        [SerializeField] private TeamBank m_Bank;
        [SerializeField] private GraveField m_Field;
        [SerializeField] private NoiseMeter m_Noise;

        [Header("Moving")]
        [Tooltip("Where it waits once bought.")]
        [SerializeField] private Vector3 m_Home = new(-8f, 0f, -18f);
        [SerializeField] private float m_HomeYaw = 180f;
        [SerializeField, Min(1f)] private float m_Speed = 7f;
        [Tooltip("Noise per second while it drives.")]
        [SerializeField, Min(0f)] private float m_DriveNoise = 3f;
        [Tooltip("Calling it does nothing when it's already this close.")]
        [SerializeField, Min(1f)] private float m_CallMinDistance = 10f;
        [Tooltip("How far in front of the machine the middle of its dig area is; called, it stops this far short of the caller.")]
        [SerializeField, Min(0f)] private float m_DigAhead = 4.5f;
        [Tooltip("Furthest a player can be to start or stop it.")]
        [SerializeField, Min(1f)] private float m_Reach = 6f;

        [Header("Digging")]
        [Tooltip("Seconds between bites: each one digs every grave in the job a little deeper.")]
        [SerializeField, Min(0.1f)] private float m_BiteInterval = 0.5f;

        [Header("Look")]
        [SerializeField] private Material m_Paint;
        [SerializeField] private Material m_Dark;
        [SerializeField] private Material m_Iron;
        [SerializeField] private Material m_AreaMaterial;

        private readonly NetworkVariable<Phase> m_Phase = new();
        private readonly NetworkVariable<int> m_JobLeft = new();

        private readonly List<int> m_Job = new();
        private readonly List<int> m_Scratch = new();
        private Transform m_Visual;
        private Transform m_Arm;
        private Transform m_Area;
        private BoxCollider m_Collider;
        private Vector3 m_Target;
        private float m_TargetYaw;
        private float m_BiteAt;
        private float m_DepthCarry;
        private float m_NoiseGathered;
        private float m_NoiseAt;
        private Vector3 m_CountedAt = new(float.NaN, 0f, 0f);
        private float m_CountedRadius;
        private float m_CountAt;
        private int m_CountHere;

        public Phase CurrentPhase => m_Phase.Value;

        /// <summary>Whether the team owns a machine.</summary>
        public bool Owned => m_Bank != null && m_Bank.GetStat(Stat.MachineRadius) > 0f;

        /// <summary>The team's machine, by name (lower case, for sentences).</summary>
        public string MachineName
        {
            get
            {
                var tier = m_Bank != null ? m_Bank.CurrentTier(m_Bank.TrackIndex(Track)) : null;
                return tier != null ? tier.Name.ToLowerInvariant() : "machine";
            }
        }

        public float Radius => m_Bank != null ? m_Bank.GetStat(Stat.MachineRadius) : 0f;

        /// <summary>The middle of the ground it digs: in front of it.</summary>
        public Vector3 DigCentre => transform.TransformPoint(new Vector3(0f, 0f, m_DigAhead));

        /// <summary>Graves left in the current job.</summary>
        public int JobLeft => m_JobLeft.Value;

        private void Awake()
        {
            BuildMachine();
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer)
            {
                transform.SetPositionAndRotation(m_Home, Quaternion.Euler(0f, m_HomeYaw, 0f));
            }
        }

        // ------------------------------------------------------------------ queries

        public float DistanceTo(Vector3 position)
        {
            var offset = position - transform.position;
            offset.y = 0f;
            return offset.magnitude;
        }

        public bool InReach(Vector3 position) => DistanceTo(position) <= m_Reach;

        /// <summary>Whether a player here could call it now.</summary>
        public bool CanCallFrom(Vector3 position) =>
            Owned && m_Phase.Value != Phase.Digging && DistanceTo(position) > m_CallMinDistance;

        /// <summary>How many closed graves it would dig where it stands (recounted when it moves).</summary>
        public int GravesHere
        {
            get
            {
                var radius = Radius;
                var moved = (DigCentre - m_CountedAt).sqrMagnitude > 0.25f || !Mathf.Approximately(radius, m_CountedRadius);
                if (moved || Time.time >= m_CountAt)
                {
                    m_CountedAt = DigCentre;
                    m_CountedRadius = radius;
                    m_CountAt = Time.time + 1f;
                    m_CountHere = CollectGraves(m_Scratch);
                }
                return m_CountHere;
            }
        }

        // Closed graves within the radius. A full scan of the field, done rarely (on a job, or once a second for the prompt).
        private int CollectGraves(List<int> into)
        {
            into.Clear();
            var radius = Radius;
            if (m_Field == null || radius <= 0f)
            {
                return 0;
            }
            var centre = DigCentre;
            var r2 = radius * radius;
            for (var i = 0; i < m_Field.GraveCount; i++)
            {
                var offset = m_Field.GetPosition(i) - centre;
                if (offset.x * offset.x + offset.z * offset.z <= r2 && !m_Field.IsOpen(i))
                {
                    into.Add(i);
                }
            }
            return into.Count;
        }

        // ------------------------------------------------------------------ interaction

        public string GetPrompt(PlayerController player, out bool available)
        {
            available = false;
            if (!Owned)
            {
                return null;
            }
            var name = MachineName;
            switch (m_Phase.Value)
            {
                case Phase.Travelling:
                    return $"The {name} is on its way";
                case Phase.Digging:
                    available = true;
                    return $"Stop the {name} ({m_JobLeft.Value} {(m_JobLeft.Value == 1 ? "grave" : "graves")} left)";
                default:
                    var count = GravesHere;
                    available = count > 0;
                    return available
                        ? $"Start the {name}: digs {count} {(count == 1 ? "grave" : "graves")} around it, very loud"
                        : $"Nothing for the {name} to dig here";
            }
        }

        public void Interact(PlayerController player)
        {
            if (m_Phase.Value == Phase.Digging)
            {
                StopRpc();
            }
            else if (m_Phase.Value == Phase.Parked)
            {
                DigRpc();
            }
        }

        /// <summary>Asks the host to bring the machine to this player.</summary>
        public void RequestCall() => CallRpc();

        [Rpc(SendTo.Server)]
        private void CallRpc(RpcParams rpcParams = default)
        {
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (player == null || !CanCallFrom(player.transform.position))
            {
                return;
            }
            // Stop a few metres short of them, facing them.
            var from = player.transform.position;
            var back = transform.position - from;
            back.y = 0f;
            var stopAt = from + (back.sqrMagnitude > 0.01f ? back.normalized : Vector3.forward) * m_DigAhead;
            m_Target = new Vector3(stopAt.x, 0f, stopAt.z);
            m_TargetYaw = Quaternion.LookRotation(m_Target - transform.position).eulerAngles.y;
            m_Phase.Value = Phase.Travelling;
        }

        [Rpc(SendTo.Server)]
        private void DigRpc(RpcParams rpcParams = default)
        {
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (player == null || !Owned || m_Phase.Value != Phase.Parked || !InReach(player.transform.position))
            {
                return;
            }
            if (CollectGraves(m_Job) == 0)
            {
                return;
            }
            m_JobLeft.Value = m_Job.Count;
            m_DepthCarry = 0f;
            m_BiteAt = Time.time + m_BiteInterval;
            m_Phase.Value = Phase.Digging;
        }

        [Rpc(SendTo.Server)]
        private void StopRpc(RpcParams rpcParams = default)
        {
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(rpcParams.Receive.SenderClientId);
            if (player != null && m_Phase.Value == Phase.Digging && InReach(player.transform.position))
            {
                FinishJob();
            }
        }

        private void FinishJob()
        {
            m_Job.Clear();
            m_JobLeft.Value = 0;
            m_Phase.Value = Phase.Parked;
            m_CountAt = 0f; // Recount what's left here.
        }

        // ------------------------------------------------------------------ host

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }
            var owned = Owned;
            if (m_Visual.gameObject.activeSelf != owned)
            {
                m_Visual.gameObject.SetActive(owned);
                m_Collider.enabled = owned;
            }
            m_Area.gameObject.SetActive(owned && m_Phase.Value != Phase.Travelling);
            if (owned)
            {
                var radius = Mathf.Max(0.1f, Radius);
                m_Area.localScale = new Vector3(radius * 2f, 0.01f, radius * 2f);
                // The bucket arm rocks while it digs.
                var swing = m_Phase.Value == Phase.Digging ? Mathf.Sin(Time.time * 4f) * 25f - 15f : 0f;
                m_Arm.localRotation = Quaternion.Euler(swing, 0f, 0f);
            }

            if (!IsServer)
            {
                return;
            }
            switch (m_Phase.Value)
            {
                case Phase.Travelling:
                    Drive();
                    break;
                case Phase.Digging:
                    Dig();
                    break;
            }
        }

        private void Drive()
        {
            var position = transform.position;
            var offset = m_Target - position;
            offset.y = 0f;
            if (offset.sqrMagnitude > 0.25f)
            {
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(offset), 120f * Time.deltaTime);
            }
            transform.position = Vector3.MoveTowards(position, m_Target, m_Speed * Time.deltaTime);
            MakeNoise(m_DriveNoise);
            if ((transform.position - m_Target).sqrMagnitude < 0.0001f)
            {
                transform.rotation = Quaternion.Euler(0f, m_TargetYaw, 0f);
                m_Phase.Value = Phase.Parked;
            }
        }

        private void Dig()
        {
            MakeNoise(m_Bank != null ? m_Bank.GetStat(Stat.MachineNoise) : 10f);
            if (Time.time < m_BiteAt)
            {
                return;
            }
            m_BiteAt = Time.time + m_BiteInterval;

            // Each bite digs every grave in the job the same amount (keeping fractions for the next bite).
            m_DepthCarry += (m_Bank != null ? m_Bank.GetStat(Stat.MachineDigRate) : 3f) * m_BiteInterval;
            var depth = Mathf.FloorToInt(m_DepthCarry);
            if (depth <= 0)
            {
                return;
            }
            m_DepthCarry -= depth;
            for (var i = m_Job.Count - 1; i >= 0; i--)
            {
                if (m_Field.ServerDig(m_Job[i], depth) || m_Field.IsOpen(m_Job[i]))
                {
                    m_Job.RemoveAt(i);
                }
            }
            m_JobLeft.Value = m_Job.Count;
            if (m_Job.Count == 0)
            {
                FinishJob();
            }
        }

        // Noise gathered per frame and reported once a second, where the machine is.
        private void MakeNoise(float perSecond)
        {
            m_NoiseGathered += perSecond * Time.deltaTime;
            if (Time.time < m_NoiseAt)
            {
                return;
            }
            m_NoiseAt = Time.time + 1f;
            if (m_Noise != null && m_NoiseGathered > 0f)
            {
                m_Noise.AddNoise(transform.position, m_NoiseGathered);
            }
            m_NoiseGathered = 0f;
        }

        // ------------------------------------------------------------------ the machine (greybox)

        private void BuildMachine()
        {
            m_Visual = new GameObject("Machine").transform;
            m_Visual.SetParent(transform, false);

            // Body on tracks, a cab, a chimney, and a bucket arm out front.
            Part(m_Visual, PrimitiveType.Cube, m_Dark, new Vector3(-0.95f, 0.4f, 0f), new Vector3(0.6f, 0.8f, 3.4f));
            Part(m_Visual, PrimitiveType.Cube, m_Dark, new Vector3(0.95f, 0.4f, 0f), new Vector3(0.6f, 0.8f, 3.4f));
            Part(m_Visual, PrimitiveType.Cube, m_Paint, new Vector3(0f, 1.15f, -0.2f), new Vector3(2.2f, 0.8f, 3f));
            Part(m_Visual, PrimitiveType.Cube, m_Paint, new Vector3(0.35f, 2.15f, -0.6f), new Vector3(1.3f, 1.2f, 1.4f));
            Part(m_Visual, PrimitiveType.Cylinder, m_Iron, new Vector3(-0.7f, 2.3f, -1.2f), new Vector3(0.3f, 0.75f, 0.3f));

            m_Arm = new GameObject("Arm").transform;
            m_Arm.SetParent(m_Visual, false);
            m_Arm.localPosition = new Vector3(-0.4f, 1.6f, 1f);
            Part(m_Arm, PrimitiveType.Cube, m_Paint, new Vector3(0f, 0.6f, 1.2f), new Vector3(0.3f, 0.3f, 2.6f), new Vector3(-25f, 0f, 0f));
            Part(m_Arm, PrimitiveType.Cube, m_Paint, new Vector3(0f, 0.2f, 2.6f), new Vector3(0.28f, 1.6f, 0.28f), new Vector3(20f, 0f, 0f));
            Part(m_Arm, PrimitiveType.Cube, m_Iron, new Vector3(0f, -0.7f, 2.9f), new Vector3(0.9f, 0.5f, 0.6f));

            // The ground it would dig: a dark disc of its radius, shown while it's parked or digging.
            m_Area = Part(transform, PrimitiveType.Cylinder, m_AreaMaterial, new Vector3(0f, 0.03f, m_DigAhead), Vector3.one);
            m_Area.name = "Dig area";
            m_Area.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            m_Collider = gameObject.AddComponent<BoxCollider>();
            m_Collider.center = new Vector3(0f, 1.3f, 0.6f);
            m_Collider.size = new Vector3(2.4f, 2.6f, 5.2f);

            var modifier = gameObject.AddComponent<NavMeshModifier>();
            modifier.ignoreFromBuild = true;
            modifier.applyToChildren = true;

            m_Visual.gameObject.SetActive(false);
            m_Area.gameObject.SetActive(false);
            m_Collider.enabled = false;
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
