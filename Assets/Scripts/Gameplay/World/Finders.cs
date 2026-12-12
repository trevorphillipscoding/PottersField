using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace PottersField.Gameplay
{
    /// <summary>
    /// The team's finders, so late-game digging is about choosing which graves are worth it (bought at the
    /// fence: the "detector" and "radar" tracks).
    /// The metal detector is passive: on each player's own machine it beeps faster the closer they stand to a
    /// closed grave holding valuables, and higher for richer ones. Contents are rolled from the graveyard seed
    /// (<see cref="GraveField.PeekContents"/>), so each machine works it out for itself; this is a co-op game
    /// with a trusted host.
    /// The radar is a pulse (the Radar action): the host marks every closed, empty grave within range of the
    /// player with a red stake the whole team sees, then it has to recharge. A pulse makes a little noise.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Finders : NetworkBehaviour
    {
        [SerializeField] private TeamBank m_Bank;
        [SerializeField] private GraveField m_Field;
        [SerializeField] private NoiseMeter m_Noise;

        [Header("Detector")]
        [Tooltip("Seconds between detector readings.")]
        [SerializeField, Min(0.05f)] private float m_ReadInterval = 0.2f;
        [Tooltip("Seconds between beeps at the edge of range, and right on top of the grave.")]
        [SerializeField] private Vector2 m_BeepInterval = new(1.2f, 0.12f);
        [SerializeField, Range(0f, 1f)] private float m_BeepVolume = 0.3f;

        [Header("Radar")]
        [Tooltip("Noise one radar pulse makes where it's used.")]
        [SerializeField, Min(0f)] private float m_RadarNoise = 4f;
        [Tooltip("Drawn only within this distance of the camera.")]
        [SerializeField, Min(10f)] private float m_MarkerDrawDistance = 120f;
        [SerializeField] private Material m_MarkerMaterial;

        private NetworkList<int> m_Marks;
        private readonly HashSet<int> m_MarkSet = new();
        private readonly Dictionary<ulong, float> m_ServerCooldowns = new();

        private GraveLoot[] m_Contents = Array.Empty<GraveLoot>();
        private byte[] m_Amounts = Array.Empty<byte>();
        private int m_ContentsSeed;

        private InputAction m_Radar;
        private AudioSource m_Audio;
        private float m_ReadAt;
        private float m_BeepAt;
        private float m_RadarReadyAt;
        private Mesh m_Cube;
        private readonly List<Matrix4x4> m_Stakes = new();
        private readonly List<Matrix4x4> m_Flags = new();
        private readonly Matrix4x4[] m_Batch = new Matrix4x4[1023];

        /// <summary>Detector signal for the local player: 0 (nothing in range) to 1 (right on top of it).</summary>
        public float Signal { get; private set; }

        /// <summary>Value of the grave the detector is picking up, or 0.</summary>
        public int SignalValue { get; private set; }

        public bool HasDetector => DetectorRange > 0f;

        public bool HasRadar => RadarRange > 0f;

        public float DetectorRange => m_Bank != null ? m_Bank.GetStat(Stat.DetectorRange) : 0f;

        public float RadarRange => m_Bank != null ? m_Bank.GetStat(Stat.RadarRange) : 0f;

        /// <summary>Seconds until the local player's radar can pulse again.</summary>
        public float RadarCooldownLeft => Mathf.Max(0f, m_RadarReadyAt - Time.time);

        /// <summary>Graves the radar has marked empty, team-wide.</summary>
        public int MarkCount => m_Marks != null ? m_Marks.Count : 0;

        /// <summary>Raised on the local machine when its radar pulse comes back (graves newly marked).</summary>
        public event Action<int> RadarAnswered;

        /// <summary>Raised on every machine when the team's stakes change.</summary>
        public event Action MarksChanged;

        public bool IsMarkedEmpty(int graveId) => m_MarkSet.Contains(graveId);

        private void Awake()
        {
            m_Marks = new NetworkList<int>();
            m_Audio = gameObject.AddComponent<AudioSource>();
            m_Audio.playOnAwake = false;
            m_Audio.spatialBlend = 0f;
            m_Audio.clip = MakeBeep();
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        public override void OnNetworkSpawn()
        {
            m_Marks.OnListChanged += OnMarksChanged;
            RebuildMarks();
        }

        public override void OnNetworkDespawn()
        {
            m_Marks.OnListChanged -= OnMarksChanged;
        }

        private void OnMarksChanged(NetworkListEvent<int> change)
        {
            RebuildMarks();
            MarksChanged?.Invoke();
        }

        private void RebuildMarks()
        {
            m_MarkSet.Clear();
            m_Stakes.Clear();
            m_Flags.Clear();
            if (m_Field == null)
            {
                return;
            }
            foreach (var id in m_Marks)
            {
                if (!m_MarkSet.Add(id) || id < 0 || id >= m_Field.GraveCount)
                {
                    continue;
                }
                // A stake with a red rag at the head of the plot.
                var at = m_Field.GetPosition(id);
                m_Stakes.Add(Matrix4x4.TRS(at + new Vector3(0.45f, 0.5f, 0f), Quaternion.identity, new Vector3(0.07f, 1f, 0.07f)));
                m_Flags.Add(Matrix4x4.TRS(at + new Vector3(0.6f, 0.9f, 0f), Quaternion.identity, new Vector3(0.28f, 0.18f, 0.03f)));
            }
        }

        // ------------------------------------------------------------------ contents (any machine)

        private void EnsureContents()
        {
            if (m_Field == null || !m_Field.IsBuilt)
            {
                return;
            }
            if (m_Contents.Length == m_Field.GraveCount && m_ContentsSeed == m_Field.Seed)
            {
                return;
            }
            var count = m_Field.GraveCount;
            m_Contents = new GraveLoot[count];
            m_Amounts = new byte[count];
            m_ContentsSeed = m_Field.Seed;
            for (var i = 0; i < count; i++)
            {
                m_Contents[i] = m_Field.PeekContents(i, out var amount);
                m_Amounts[i] = (byte)amount;
            }
            RebuildMarks();
        }

        // ------------------------------------------------------------------ each machine: detector, radar key, stakes

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }
            EnsureContents();
            var player = PlayerController.Local;
            if (player != null && m_Contents.Length > 0)
            {
                UpdateDetector(player);
                m_Radar ??= InputSystem.actions != null ? InputSystem.actions.FindAction("Player/Radar") : null;
                if (HasRadar && m_Radar != null && player.InputEnabled && m_Radar.WasPressedThisFrame() && RadarCooldownLeft <= 0f)
                {
                    m_RadarReadyAt = Time.time + RadarCooldown;
                    RadarRpc();
                }
            }
            DrawMarks();
        }

        private float RadarCooldown => m_Bank != null ? Mathf.Max(1f, m_Bank.GetStat(Stat.RadarCooldown)) : 10f;

        private void UpdateDetector(PlayerController player)
        {
            var range = DetectorRange;
            if (range <= 0f)
            {
                Signal = 0f;
                SignalValue = 0;
                return;
            }
            if (Time.time >= m_ReadAt)
            {
                m_ReadAt = Time.time + m_ReadInterval;
                Read(player.transform.position, range);
            }
            if (Signal > 0f && Time.time >= m_BeepAt)
            {
                m_BeepAt = Time.time + Mathf.Lerp(m_BeepInterval.x, m_BeepInterval.y, Signal);
                m_Audio.pitch = 1f + Mathf.Clamp01(SignalValue / 60f) * 0.8f;
                m_Audio.PlayOneShot(m_Audio.clip, m_BeepVolume);
            }
        }

        // The nearest closed grave holding valuables, within range.
        private void Read(Vector3 position, float range)
        {
            var best = range * range;
            var found = -1;
            for (var i = 0; i < m_Contents.Length; i++)
            {
                if (m_Contents[i] != GraveLoot.Valuables)
                {
                    continue;
                }
                var offset = m_Field.GetPosition(i) - position;
                var d = offset.x * offset.x + offset.z * offset.z;
                if (d < best && !m_Field.IsOpen(i))
                {
                    best = d;
                    found = i;
                }
            }
            Signal = found < 0 ? 0f : 1f - Mathf.Sqrt(best) / range;
            SignalValue = found < 0 ? 0 : m_Amounts[found];
        }

        private void DrawMarks()
        {
            if (m_Stakes.Count == 0 || m_MarkerMaterial == null || m_Cube == null)
            {
                return;
            }
            var cam = Camera.main;
            var centre = cam != null ? cam.transform.position : Vector3.zero;
            var bounds = new Bounds(centre, Vector3.one * (m_MarkerDrawDistance * 2f));
            var rp = new RenderParams(m_MarkerMaterial) { worldBounds = bounds, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Draw(m_Stakes, rp, centre);
            Draw(m_Flags, rp, centre);
        }

        private void Draw(List<Matrix4x4> all, RenderParams rp, Vector3 centre)
        {
            var max = m_MarkerDrawDistance * m_MarkerDrawDistance;
            var n = 0;
            for (var i = 0; i < all.Count; i++)
            {
                var p = all[i].GetPosition();
                if ((p - centre).sqrMagnitude > max)
                {
                    continue;
                }
                m_Batch[n++] = all[i];
                if (n == m_Batch.Length)
                {
                    Graphics.RenderMeshInstanced(rp, m_Cube, 0, m_Batch, n);
                    n = 0;
                }
            }
            if (n > 0)
            {
                Graphics.RenderMeshInstanced(rp, m_Cube, 0, m_Batch, n);
            }
        }

        // ------------------------------------------------------------------ host: radar pulses

        [Rpc(SendTo.Server)]
        private void RadarRpc(RpcParams rpcParams = default)
        {
            var sender = rpcParams.Receive.SenderClientId;
            var player = NetworkManager.SpawnManager.GetPlayerNetworkObject(sender);
            var range = RadarRange;
            if (player == null || range <= 0f || m_Field == null)
            {
                return;
            }
            // A little slack for lag between the client's timer and ours.
            if (m_ServerCooldowns.TryGetValue(sender, out var readyAt) && Time.time < readyAt)
            {
                return;
            }
            m_ServerCooldowns[sender] = Time.time + RadarCooldown * 0.8f;
            EnsureContents();

            var position = player.transform.position;
            var r2 = range * range;
            var marked = 0;
            for (var i = 0; i < m_Contents.Length; i++)
            {
                if (m_Contents[i] != GraveLoot.Empty || m_MarkSet.Contains(i))
                {
                    continue;
                }
                var offset = m_Field.GetPosition(i) - position;
                if (offset.x * offset.x + offset.z * offset.z <= r2 && !m_Field.IsOpen(i))
                {
                    m_Marks.Add(i);
                    m_MarkSet.Add(i);
                    marked++;
                }
            }
            if (m_Noise != null)
            {
                m_Noise.AddNoise(position, m_RadarNoise);
            }
            RadarAnswerRpc(marked, RpcTarget.Single(sender, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void RadarAnswerRpc(int marked, RpcParams rpcParams = default) => RadarAnswered?.Invoke(marked);

        // ------------------------------------------------------------------ the beep

        private static AudioClip MakeBeep()
        {
            const int rate = 44100;
            var samples = new float[(int)(rate * 0.07f)];
            for (var i = 0; i < samples.Length; i++)
            {
                var t = i / (float)rate;
                var envelope = Mathf.Min(1f, i / 200f) * Mathf.Clamp01((samples.Length - i) / 600f);
                samples[i] = Mathf.Sin(2f * Mathf.PI * 1250f * t) * envelope * 0.6f;
            }
            var clip = AudioClip.Create("Detector beep", samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
