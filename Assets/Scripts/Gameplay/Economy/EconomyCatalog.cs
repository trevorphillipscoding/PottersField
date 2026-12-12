using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>A number the team's upgrades set. Each one is read by the system it tunes.</summary>
    public enum Stat
    {
        /// <summary>Depth dug per shovel strike (<see cref="Digger"/>).</summary>
        DigPower = 0,
        /// <summary>Noise one strike makes (<see cref="NoiseMeter"/>).</summary>
        StrikeNoise = 1,
        /// <summary>Seconds per swing, the fastest a player can strike (<see cref="Digger"/>).</summary>
        SwingTime = 2,
        /// <summary>1 or more: holding the dig button keeps swinging (<see cref="Digger"/>).</summary>
        AutoDig = 3,
        /// <summary>Load a player carries before it slows them and rattles (<see cref="PlayerLoot"/>).</summary>
        CarryCapacity = 4,
        /// <summary>Metres around the team's digging machine it digs; 0 means the team has none (<see cref="DiggingMachine"/>).</summary>
        MachineRadius = 5,
        /// <summary>Depth per second the machine digs into every grave of a job.</summary>
        MachineDigRate = 6,
        /// <summary>Noise per second while the machine digs.</summary>
        MachineNoise = 7,
        /// <summary>Metres the metal detector picks up valuables from; 0 means none (<see cref="Finders"/>).</summary>
        DetectorRange = 8,
        /// <summary>Metres a radar pulse marks empty graves within; 0 means none.</summary>
        RadarRange = 9,
        /// <summary>Seconds a radar needs between pulses.</summary>
        RadarCooldown = 10,
        /// <summary>Metres a player's lantern lights (<see cref="PlayerLantern"/>).</summary>
        LanternRange = 11,
        /// <summary>Seconds of light in a full lantern.</summary>
        LanternOil = 12,
    }

    /// <summary>Where an upgrade is listed in the shop.</summary>
    public enum UpgradeCategory
    {
        Digging,
        Carrying,
        Travel,
        Finders,
        Light,
        Machines,
    }

    /// <summary>
    /// The whole economy in one asset, so the upgrade curve and the loot can be tuned without code: the team's
    /// starting stats, every upgrade track (its tiers, prices and the stats each tier sets) and what each district's
    /// graves hold and how deep they are. <see cref="TeamBank"/> keeps which tier of each track the team owns;
    /// <see cref="GraveField"/> rolls contents and depth from the district tables.
    /// </summary>
    [CreateAssetMenu(menuName = "Potter's Field/Economy Catalog", fileName = "Economy")]
    [NoAutoStaticsCleanup] // s_Fallback is a read-only default table.
    public sealed class EconomyCatalog : ScriptableObject
    {
        [Serializable]
        public struct StatValue
        {
            public Stat Stat;
            public float Value;
        }

        [Serializable]
        public sealed class Tier
        {
            public string Name;
            [TextArea(1, 3)] public string Description;
            [Tooltip("Valuables from the team bank. Ignored for a track's first tier, which the team starts with.")]
            [Min(0)] public int Price;
            [Tooltip("Bones from the team bank, on top of the valuables.")]
            [Min(0)] public int BonePrice;
            [Tooltip("Stats this tier sets while it's the track's current tier. A stat no owned tier sets uses its default.")]
            public StatValue[] Stats = Array.Empty<StatValue>();

            public bool TrySet(Stat stat, ref float value)
            {
                foreach (var s in Stats)
                {
                    if (s.Stat == stat)
                    {
                        value = s.Value;
                        return true;
                    }
                }
                return false;
            }
        }

        [Serializable]
        public sealed class Track
        {
            [Tooltip("Stable id that code and the scene refer to (e.g. shovel). Don't rename once used.")]
            public string Id;
            public string Name;
            public UpgradeCategory Category;
            [Tooltip("In order. The first is what the team starts with (use one named \"None\" with no stats for a track that starts empty).")]
            public Tier[] Tiers = Array.Empty<Tier>();
        }

        [Serializable]
        public sealed class DistrictLoot
        {
            public District District;
            [Tooltip("Depth to open one of its graves, in shovel work (a strike digs DigPower).")]
            [Range(1, 255)] public int DepthToOpen = 30;
            [Min(0f)] public float EmptyWeight = 35f;
            [Min(0f)] public float ValuablesWeight = 40f;
            [Min(0f)] public float BonesWeight = 25f;
            [Tooltip("Total value of the valuables in one grave (inclusive).")]
            public Vector2Int ValuablesValue = new(5, 30);
            [Tooltip("Bones in one grave (inclusive).")]
            public Vector2Int BonesCount = new(1, 4);
        }

        [Tooltip("The team's stats before any upgrade sets them.")]
        [SerializeField] private StatValue[] m_Defaults =
        {
            new() { Stat = Stat.DigPower, Value = 3f },
            new() { Stat = Stat.StrikeNoise, Value = 5f },
            new() { Stat = Stat.SwingTime, Value = 0.5f },
            new() { Stat = Stat.AutoDig, Value = 0f },
            new() { Stat = Stat.CarryCapacity, Value = 40f },
            new() { Stat = Stat.MachineRadius, Value = 0f },
            new() { Stat = Stat.MachineDigRate, Value = 0f },
            new() { Stat = Stat.MachineNoise, Value = 0f },
            new() { Stat = Stat.DetectorRange, Value = 0f },
            new() { Stat = Stat.RadarRange, Value = 0f },
            new() { Stat = Stat.RadarCooldown, Value = 10f },
            new() { Stat = Stat.LanternRange, Value = 9f },
            new() { Stat = Stat.LanternOil, Value = 90f },
        };

        [SerializeField] private Track[] m_Tracks = Array.Empty<Track>();

        [Tooltip("One entry per district kind.")]
        [SerializeField] private DistrictLoot[] m_Districts = Array.Empty<DistrictLoot>();

        private static readonly DistrictLoot s_Fallback = new();

        public int TrackCount => m_Tracks.Length;

        public Track GetTrack(int index) => m_Tracks[index];

        /// <summary>The index of the track with this id, or -1.</summary>
        public int IndexOf(string trackId)
        {
            for (var i = 0; i < m_Tracks.Length; i++)
            {
                if (m_Tracks[i].Id == trackId)
                {
                    return i;
                }
            }
            return -1;
        }

        public float GetDefault(Stat stat)
        {
            foreach (var s in m_Defaults)
            {
                if (s.Stat == stat)
                {
                    return s.Value;
                }
            }
            return 0f;
        }

        public DistrictLoot ForDistrict(District district)
        {
            foreach (var d in m_Districts)
            {
                if (d.District == district)
                {
                    return d;
                }
            }
            return s_Fallback;
        }

        private void OnValidate()
        {
            foreach (var track in m_Tracks)
            {
                if (track != null && (track.Tiers == null || track.Tiers.Length == 0))
                {
                    Debug.LogWarning($"[Economy] Track '{track.Id}' has no tiers; it needs at least the starting one.", this);
                }
            }
        }
    }
}
