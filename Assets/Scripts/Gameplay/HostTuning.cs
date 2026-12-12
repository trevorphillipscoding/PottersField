using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Host-only tuning tools (Milestone 2 task 13), so the upgrade curve can be tuned by playing: cheats
    /// (money, tiers, day and night, teleports, the Groundskeeper on or off) and a run summary (loot per minute,
    /// when each upgrade was bought). The game overlay shows them on the host (F1). Nothing here is networked
    /// itself: it calls the host side of the real systems, which sync as usual.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HostTuning : MonoBehaviour
    {
        public struct Purchase
        {
            public float Time;
            public string Track;
            public string Tier;
            public int Price;
            public int BonePrice;
        }

        private TeamBank m_Bank;
        private GraveField m_Field;
        private DayNightCycle m_DayNight;
        private Groundskeeper m_Keeper;

        private bool m_Running;
        private float m_StartTime;
        private int m_BankedValuables;
        private int m_BankedBones;
        private int m_GravesDug;
        private int m_Catches;
        private readonly List<Purchase> m_Purchases = new();

        /// <summary>Whether this machine is the host of a running game.</summary>
        public static bool IsHost => NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        public float RunTime => m_Running ? Time.time - m_StartTime : 0f;
        public int BankedValuables => m_BankedValuables;
        public int BankedBones => m_BankedBones;
        public int GravesDug => m_GravesDug;
        public int Catches => m_Catches;
        public IReadOnlyList<Purchase> Purchases => m_Purchases;
        public TeamBank Bank => m_Bank;
        public bool KeeperPaused => m_Keeper != null && m_Keeper.Paused;
        public bool IsNight => m_DayNight != null && m_DayNight.IsNight;

        private void Update()
        {
            var running = IsHost && Find();
            if (running == m_Running)
            {
                return;
            }
            if (running)
            {
                Begin();
            }
            else
            {
                End();
            }
        }

        private bool Find()
        {
            if (m_Bank == null)
            {
                m_Bank = FindAnyObjectByType<TeamBank>();
                m_Field = FindAnyObjectByType<GraveField>();
                m_DayNight = FindAnyObjectByType<DayNightCycle>();
                m_Keeper = FindAnyObjectByType<Groundskeeper>();
            }
            return m_Bank != null && m_Bank.IsSpawned;
        }

        private void Begin()
        {
            m_Running = true;
            m_StartTime = Time.time;
            m_BankedValuables = m_BankedBones = m_GravesDug = m_Catches = 0;
            m_Purchases.Clear();
            m_Bank.Deposited += OnDeposited;
            m_Bank.Bought += OnBought;
            if (m_Field != null)
            {
                m_Field.Opened += OnOpened;
            }
            if (m_Keeper != null)
            {
                m_Keeper.CaughtPlayer += OnCaught;
            }
        }

        private void End()
        {
            m_Running = false;
            if (m_Bank != null)
            {
                m_Bank.Deposited -= OnDeposited;
                m_Bank.Bought -= OnBought;
            }
            if (m_Field != null)
            {
                m_Field.Opened -= OnOpened;
            }
            if (m_Keeper != null)
            {
                m_Keeper.CaughtPlayer -= OnCaught;
            }
        }

        private void OnDestroy() => End();

        private void OnDeposited(ulong client, int valuables, int bones)
        {
            m_BankedValuables += valuables;
            m_BankedBones += bones;
        }

        private void OnOpened(int graveId, ulong client) => m_GravesDug++;

        private void OnCaught(ulong client) => m_Catches++;

        private void OnBought(int track, int level)
        {
            var data = m_Bank.Catalog.GetTrack(track);
            var tier = data.Tiers[Mathf.Clamp(level, 0, data.Tiers.Length - 1)];
            m_Purchases.Add(new Purchase { Time = RunTime, Track = data.Name, Tier = tier.Name, Price = tier.Price, BonePrice = tier.BonePrice });
        }

        // ------------------------------------------------------------------ cheats (host only)

        public void Give(int valuables, int bones)
        {
            if (m_Running)
            {
                m_Bank.ServerGrant(valuables, bones);
            }
        }

        /// <summary>Every track one tier up, free.</summary>
        public void UnlockNextTiers() => ForEachTrack(track => m_Bank.ServerSetLevel(track, m_Bank.GetLevel(track) + 1));

        /// <summary>Every track at its top tier, free.</summary>
        public void UnlockAll() => ForEachTrack(track => m_Bank.ServerSetLevel(track, 255));

        /// <summary>Back to the starting tools and an empty bank.</summary>
        public void ResetProgress()
        {
            if (!m_Running)
            {
                return;
            }
            ForEachTrack(track => m_Bank.ServerSetLevel(track, 0));
            m_Bank.ServerGrant(-m_Bank.Valuables, -m_Bank.Bones);
        }

        private void ForEachTrack(Action<int> action)
        {
            if (!m_Running || m_Bank.Catalog == null)
            {
                return;
            }
            for (var i = 0; i < m_Bank.Catalog.TrackCount; i++)
            {
                action(i);
            }
        }

        public void ToggleNight()
        {
            if (m_Running && m_DayNight != null)
            {
                m_DayNight.ServerSetNight(!m_DayNight.IsNight);
            }
        }

        public void SetKeeperPaused(bool paused)
        {
            if (m_Running && m_Keeper != null)
            {
                m_Keeper.Paused = paused;
            }
        }

        /// <summary>Places to jump the host's own player to: inside the shed and each safe building.</summary>
        public List<(string Name, Vector3 Position)> TeleportTargets()
        {
            var list = new List<(string, Vector3)> { ("Shed", new Vector3(0f, 0f, -8f)) };
            foreach (var zone in SafeZone.All)
            {
                var inside = zone.transform.TransformPoint(zone.Interior.center);
                list.Add((zone.Kind.ToString(), new Vector3(inside.x, 0f, inside.z)));
            }
            return list;
        }

        /// <summary>Jumps the host's player to a position (snapped to the ground nearby).</summary>
        public void Teleport(Vector3 position, bool snapToGround = false)
        {
            var player = PlayerController.Local;
            if (!m_Running || player == null)
            {
                return;
            }
            if (snapToGround && UnityEngine.AI.NavMesh.SamplePosition(position, out var hit, 8f, UnityEngine.AI.NavMesh.AllAreas))
            {
                position = hit.position;
            }
            position.y += 0.05f;
            var controller = player.GetComponent<CharacterController>();
            if (controller != null)
            {
                controller.enabled = false;
            }
            player.transform.position = position;
            if (controller != null)
            {
                controller.enabled = true;
            }
            if (player.TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var sync))
            {
                sync.Teleport(position, player.transform.rotation, player.transform.localScale);
            }
        }

        /// <summary>Jumps to a random closed grave in a district.</summary>
        public void TeleportToDistrict(District district)
        {
            if (m_Field == null)
            {
                return;
            }
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var id = UnityEngine.Random.Range(0, m_Field.GraveCount);
                if (m_Field.GetDistrict(id) == district && !m_Field.IsOpen(id))
                {
                    Teleport(m_Field.GetPosition(id) + new Vector3(1.3f, 0f, 0f), true);
                    return;
                }
            }
        }
    }
}
