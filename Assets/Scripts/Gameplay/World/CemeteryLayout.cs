using System;
using System.Collections.Generic;
using UnityEngine;

namespace PottersField.Gameplay
{
    /// <summary>The three kinds of district the cemetery is made of (DESIGN.md §3).</summary>
    public enum District : byte
    {
        /// <summary>Graves swallowed by forest: many bones, cheap valuables, terrible visibility.</summary>
        PauperWoods,
        /// <summary>Obelisks, mausoleums and angels in tidy rows: the best valuables, a stone maze.</summary>
        RichRow,
        /// <summary>Long trenches of shallow graves on open churned ground: fast digging, nowhere to hide.</summary>
        MassTrenches,
    }

    public enum PropKind : byte
    {
        Tree,
        Bush,
        Mausoleum,
        Obelisk,
        Angel,
        /// <summary>Treeline outside the fence: seen, never reached, so it has no collider.</summary>
        OuterTree,
    }

    /// <summary>Generated landmarks, so later memory clues can point at them.</summary>
    public enum LandmarkKind : byte
    {
        WeepingAngel,
        BirchGrove,
        ChapelRuin,
        DeadOak,
        Well,
        BellTower,
        GreatObelisk,
    }

    /// <summary>Buildings the Groundskeeper cannot enter.</summary>
    public enum SafeZoneKind : byte
    {
        Chapel,
        Crypt,
        Ossuary,
    }

    public struct GraveSpot
    {
        public Vector3 Position;
        public float Yaw;
        public byte Variant;
        public District District;
        public bool Leans;
        public Vector3 Lean;
    }

    public struct PropSpot
    {
        public PropKind Kind;
        public Vector3 Position;
        public float Yaw;
        public float Scale;
    }

    public struct LandmarkSite
    {
        public LandmarkKind Kind;
        public Vector3 Position;
        public float Yaw;
        public float Radius;
    }

    public struct SafeZoneSite
    {
        public SafeZoneKind Kind;
        public Vector3 Position;
        /// <summary>Faces its door towards the middle of the map.</summary>
        public float Yaw;
    }

    public struct DistrictSite
    {
        public Vector2 Center;
        public District Type;
        /// <summary>Rotation of the district's rows, in degrees.</summary>
        public float Angle;
    }

    [Serializable]
    public struct KeepClear
    {
        [Tooltip("World position kept free of graves and cover (the shed, a test object).")]
        public Vector3 Center;
        [Min(0f)] public float Radius;
    }

    /// <summary>How one kind of district is laid out. Tune in playtests (DESIGN.md §14).</summary>
    [Serializable]
    public sealed class DistrictStyle
    {
        [Tooltip("How often this kind is picked for a district, relative to the others.")]
        [Min(0f)] public float Share = 1f;
        [Tooltip("Scatter graves at random (pauper woods) instead of laying them out in rows.")]
        public bool Scatter;

        [Header("Rows (graves side by side along a row; head ends face the next row)")]
        [Min(0.5f)] public float ColumnSpacing = 1.8f;
        [Min(0.5f)] public float RowSpacing = 3.2f;
        [Tooltip("Graves side by side before an aisle.")]
        [Min(1)] public int SectionColumns = 6;
        [Min(0f)] public float AisleWidth = 2.4f;
        [Tooltip("Rows in a block before a wider gap.")]
        [Min(1)] public int BlockRows = 4;
        [Min(0f)] public float BlockGap = 3f;
        [Tooltip("Chance that a plot in a row is left empty.")]
        [Range(0f, 1f)] public float GapChance = 0.14f;
        [Tooltip("Chance that a section's whole row is missing.")]
        [Range(0f, 1f)] public float MissingRowChance = 0.06f;
        [Tooltip("How far a section's row can slide sideways, in plots.")]
        [Range(0f, 0.5f)] public float RowShift = 0.35f;

        [Header("Scatter")]
        [Tooltip("Graves per 100 m² when scattered.")]
        [Min(0f)] public float ScatterDensity = 2.5f;
        [Tooltip("Closest two scattered graves can be, centre to centre.")]
        [Min(1f)] public float ScatterSpacing = 2.4f;

        [Header("Disorder")]
        [Min(0f)] public float PositionJitter = 0.18f;
        [Range(0f, 90f)] public float YawJitter = 7f;
        [Range(0f, 1f)] public float LeanChance = 0.35f;
        [Range(0f, 30f)] public float MaxLean = 11f;
        [Tooltip("Each district's rows turn up to this many degrees either way.")]
        [Range(0f, 90f)] public float MaxAngle = 20f;

        [Header("Cover")]
        [Tooltip("Trees per 100 m².")]
        [Min(0f)] public float TreeDensity;
        [Tooltip("Bushes per 100 m².")]
        [Min(0f)] public float BushDensity;
        [Tooltip("Mausoleums per district (inclusive range).")]
        public Vector2Int Mausoleums;
        [Tooltip("Obelisks and angel statues per district (inclusive range).")]
        public Vector2Int Monuments;

        [Tooltip("Weight of each grave variant, in the order of GraveField's variants. Empty uses their own weights.")]
        public float[] VariantWeights = Array.Empty<float>();
    }

    /// <summary>Everything that shapes a generated cemetery. Lives on <see cref="GraveField"/>.</summary>
    [Serializable]
    public sealed class CemeterySettings
    {
        [Header("Map")]
        [Tooltip("Side of the square cemetery in metres, fence to fence.")]
        [Min(50f)] public float Size = 500f;
        [Tooltip("Band just inside the fence kept for the treeline.")]
        [Min(0f)] public float EdgeBand = 14f;
        [Tooltip("Ground and trees shown beyond the fence, so the world doesn't end at it.")]
        [Min(0f)] public float OutsideMargin = 40f;
        [Tooltip("Rough width of one district.")]
        [Min(20f)] public float DistrictSize = 85f;
        [Tooltip("How far a district's centre strays from a regular grid, as a share of its width.")]
        [Range(0f, 0.5f)] public float DistrictJitter = 0.38f;
        [Tooltip("Width of the gravel paths along district borders.")]
        [Min(0f)] public float PathWidth = 3f;
        [Tooltip("Trees per 100 m² in the band inside the fence.")]
        [Min(0f)] public float EdgeTreeDensity = 6f;
        [Tooltip("Trees per 100 m² beyond the fence.")]
        [Min(0f)] public float OuterTreeDensity = 1.2f;
        public KeepClear[] KeepClear = Array.Empty<KeepClear>();

        [Header("Districts")]
        public DistrictStyle PauperWoods = new()
        {
            Share = 4f, Scatter = true, ScatterDensity = 2.4f, ScatterSpacing = 2.4f,
            PositionJitter = 0f, YawJitter = 35f, LeanChance = 0.55f, MaxLean = 16f, MaxAngle = 90f,
            TreeDensity = 3f, BushDensity = 1.5f,
            VariantWeights = new[] { 1f, 3f, 4f, 0f, 3f },
        };
        public DistrictStyle RichRow = new()
        {
            Share = 2.5f, ColumnSpacing = 3.2f, RowSpacing = 4.6f, SectionColumns = 4, AisleWidth = 3.5f,
            BlockRows = 3, BlockGap = 3.5f, GapChance = 0.12f, MissingRowChance = 0.04f, RowShift = 0.1f,
            PositionJitter = 0.08f, YawJitter = 3f, LeanChance = 0.12f, MaxLean = 6f, MaxAngle = 15f,
            TreeDensity = 0.25f, Mausoleums = new Vector2Int(2, 4), Monuments = new Vector2Int(5, 9),
            VariantWeights = new[] { 5f, 0f, 1f, 4f, 0f },
        };
        public DistrictStyle MassTrenches = new()
        {
            Share = 3.5f, ColumnSpacing = 1.6f, RowSpacing = 2.2f, SectionColumns = 30, AisleWidth = 4f,
            BlockRows = 2, BlockGap = 14f, GapChance = 0.08f, MissingRowChance = 0.25f, RowShift = 0.5f,
            PositionJitter = 0.22f, YawJitter = 6f, LeanChance = 0.45f, MaxLean = 14f, MaxAngle = 25f,
            VariantWeights = new[] { 0.5f, 3f, 1f, 0f, 5f },
        };

        [Header("Landmarks")]
        [Min(0)] public int Landmarks = 10;
        [Tooltip("Closest two landmarks can be.")]
        [Min(0f)] public float LandmarkSpacing = 60f;

        [Header("Safe zones (besides the shed)")]
        [Min(0)] public int SafeZones = 3;
        [Tooltip("How far from the middle of the map they stand (inclusive range, metres).")]
        public Vector2 SafeZoneDistance = new(130f, 200f);
        [Tooltip("Ground kept clear around each one.")]
        [Min(0f)] public float SafeZoneClear = 13f;

        public DistrictStyle Style(District district) => district switch
        {
            District.RichRow => RichRow,
            District.MassTrenches => MassTrenches,
            _ => PauperWoods,
        };
    }

    /// <summary>
    /// The whole cemetery as plain data, generated from the run seed: districts and the paths between them,
    /// every grave, cover, landmarks and safe zones. Pure and deterministic, so every player generates the
    /// same map from the shared seed and nothing but the seed (and later, what's been dug) crosses the network.
    /// <see cref="GraveField"/> builds the graves from it and <see cref="CemeteryBuilder"/> the rest.
    /// The map is a square centred on the world origin (the shed sits in the middle).
    /// </summary>
    public sealed class CemeteryLayout
    {
        private const float GraveRadius = 1f;

        public readonly int Seed;
        public readonly CemeterySettings Settings;
        public readonly List<DistrictSite> Districts = new();
        public readonly List<GraveSpot> Graves = new();
        public readonly List<PropSpot> Props = new();
        public readonly List<LandmarkSite> Landmarks = new();
        public readonly List<SafeZoneSite> SafeZones = new();

        private readonly List<Vector3> m_Clearings = new(); // x, z, radius
        private readonly SpatialHash m_Occupied = new(4f);
        private int m_GridCols;
        private float m_Cell;

        private CemeteryLayout(int seed, CemeterySettings settings)
        {
            Seed = seed;
            Settings = settings;
        }

        /// <summary>Half the map's side: the fence stands at ±HalfSize on X and Z.</summary>
        public float HalfSize => Settings.Size * 0.5f;

        /// <summary>The playable square, fence to fence, at ground level.</summary>
        public Bounds Bounds => new(Vector3.zero, new Vector3(Settings.Size, 0f, Settings.Size));

        /// <summary>The district type at a world position.</summary>
        public District DistrictAt(Vector3 position) =>
            Districts[NearestSite(new Vector2(position.x, position.z), out _)].Type;

        /// <summary>Whether a world position lies on a path between districts.</summary>
        public bool OnPath(Vector3 position)
        {
            NearestSite(new Vector2(position.x, position.z), out var edge);
            return edge < Settings.PathWidth * 0.5f;
        }

        /// <summary>
        /// Index of the district site nearest <paramref name="p"/> (so the district it's in), and how far
        /// <paramref name="p"/> is from that district's border.
        /// </summary>
        public int NearestSite(Vector2 p, out float edgeDistance)
        {
            var cx = Mathf.FloorToInt((p.x + HalfSize) / m_Cell);
            var cy = Mathf.FloorToInt((p.y + HalfSize) / m_Cell);
            var best = -1;
            var bestSq = float.MaxValue;
            for (var y = cy - 2; y <= cy + 2; y++)
            {
                for (var x = cx - 2; x <= cx + 2; x++)
                {
                    if (x < 0 || y < 0 || x >= m_GridCols || y >= m_GridCols)
                    {
                        continue;
                    }
                    var index = y * m_GridCols + x;
                    var sq = (Districts[index].Center - p).sqrMagnitude;
                    if (sq < bestSq)
                    {
                        bestSq = sq;
                        best = index;
                    }
                }
            }

            // Distance to the border = distance to the nearest bisector between this site and a neighbour.
            edgeDistance = float.MaxValue;
            var a = Districts[best].Center;
            for (var y = cy - 2; y <= cy + 2; y++)
            {
                for (var x = cx - 2; x <= cx + 2; x++)
                {
                    if (x < 0 || y < 0 || x >= m_GridCols || y >= m_GridCols)
                    {
                        continue;
                    }
                    var index = y * m_GridCols + x;
                    if (index == best)
                    {
                        continue;
                    }
                    var b = Districts[index].Center;
                    var gap = (b - a).magnitude;
                    if (gap < 1e-4f)
                    {
                        continue;
                    }
                    var d = ((b - p).sqrMagnitude - bestSq) / (2f * gap);
                    if (d < edgeDistance)
                    {
                        edgeDistance = d;
                    }
                }
            }
            return best;
        }

        public static CemeteryLayout Generate(int seed, CemeterySettings settings, int variantCount)
        {
            var layout = new CemeteryLayout(seed, settings);
            layout.PlaceDistricts();
            foreach (var clear in settings.KeepClear)
            {
                layout.m_Clearings.Add(new Vector3(clear.Center.x, clear.Center.z, clear.Radius));
            }
            layout.PlaceSafeZones();
            layout.PlaceLandmarks();
            for (var i = 0; i < layout.Districts.Count; i++)
            {
                layout.PlaceMonuments(i);
            }
            for (var i = 0; i < layout.Districts.Count; i++)
            {
                layout.PlaceGraves(i, variantCount);
            }
            for (var i = 0; i < layout.Districts.Count; i++)
            {
                layout.PlaceCover(i);
            }
            layout.PlaceTreeline();
            return layout;
        }

        // Each stage draws from its own stream, so retuning one stage doesn't reshuffle the others.
        private SeededRandom Stream(int stage, int index = 0) =>
            new(unchecked(Seed * 73856093 ^ (stage + 1) * 19349663 ^ (index + 1) * 83492791));

        private void PlaceDistricts()
        {
            var s = Settings;
            m_GridCols = Mathf.Max(2, Mathf.CeilToInt(s.Size / s.DistrictSize));
            m_Cell = s.Size / m_GridCols;
            var rng = Stream(0);

            // Deal the district kinds from a shuffled deck sized by their shares, so every map has the same mix
            // and only where each kind lands changes.
            var cells = m_GridCols * m_GridCols;
            var total = Mathf.Max(0.0001f, s.PauperWoods.Share + s.RichRow.Share + s.MassTrenches.Share);
            var rich = Mathf.RoundToInt(cells * s.RichRow.Share / total);
            var trenches = Mathf.RoundToInt(cells * s.MassTrenches.Share / total);
            var deck = new District[cells];
            for (var i = 0; i < cells; i++)
            {
                deck[i] = i < rich ? District.RichRow : i < rich + trenches ? District.MassTrenches : District.PauperWoods;
            }
            for (var i = cells - 1; i > 0; i--)
            {
                var j = rng.Range(0, i + 1);
                (deck[i], deck[j]) = (deck[j], deck[i]);
            }

            for (var y = 0; y < m_GridCols; y++)
            {
                for (var x = 0; x < m_GridCols; x++)
                {
                    var center = new Vector2(-HalfSize + (x + 0.5f) * m_Cell, -HalfSize + (y + 0.5f) * m_Cell);
                    center += new Vector2(rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * (s.DistrictJitter * m_Cell);
                    Districts.Add(new DistrictSite { Center = center, Type = deck[y * m_GridCols + x] });
                }
            }

            for (var i = 0; i < Districts.Count; i++)
            {
                var site = Districts[i];
                var style = s.Style(site.Type);
                site.Angle = rng.Range(-style.MaxAngle, style.MaxAngle);
                Districts[i] = site;
            }
        }

        private void PlaceSafeZones()
        {
            var s = Settings;
            var rng = Stream(1);
            var count = s.SafeZones;
            var start = rng.Range(0f, 360f);
            var limit = HalfSize - s.EdgeBand - s.SafeZoneClear;
            for (var i = 0; i < count; i++)
            {
                var angle = (start + i * 360f / count + rng.Range(-25f, 25f)) * Mathf.Deg2Rad;
                var distance = Mathf.Min(rng.Range(s.SafeZoneDistance.x, s.SafeZoneDistance.y), limit);
                var p = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * distance;
                p.x = Mathf.Clamp(p.x, -limit, limit);
                p.y = Mathf.Clamp(p.y, -limit, limit);
                var yaw = Mathf.Atan2(p.x, p.y) * Mathf.Rad2Deg; // door (local -Z) faces the middle
                SafeZones.Add(new SafeZoneSite
                {
                    Kind = (SafeZoneKind)(i % 3),
                    Position = new Vector3(p.x, 0f, p.y),
                    Yaw = yaw,
                });
                m_Clearings.Add(new Vector3(p.x, p.y, s.SafeZoneClear));
            }
        }

        private static float LandmarkRadius(LandmarkKind kind) => kind switch
        {
            LandmarkKind.BirchGrove => 10f,
            LandmarkKind.ChapelRuin => 11f,
            LandmarkKind.BellTower => 7f,
            LandmarkKind.GreatObelisk => 7f,
            LandmarkKind.DeadOak => 7f,
            LandmarkKind.Well => 5f,
            _ => 6f,
        };

        private void PlaceLandmarks()
        {
            var s = Settings;
            var rng = Stream(2);
            var kinds = (LandmarkKind[])Enum.GetValues(typeof(LandmarkKind));
            // Shuffle once, then cycle, so every kind shows up before any repeats.
            for (var i = kinds.Length - 1; i > 0; i--)
            {
                var j = rng.Range(0, i + 1);
                (kinds[i], kinds[j]) = (kinds[j], kinds[i]);
            }
            var limit = HalfSize - s.EdgeBand - 15f;
            for (var n = 0; n < s.Landmarks; n++)
            {
                var kind = kinds[n % kinds.Length];
                var radius = LandmarkRadius(kind);
                for (var attempt = 0; attempt < 200; attempt++)
                {
                    var p = new Vector2(rng.Range(-limit, limit), rng.Range(-limit, limit));
                    if (TooClose(p, s.LandmarkSpacing))
                    {
                        continue;
                    }
                    Landmarks.Add(new LandmarkSite
                    {
                        Kind = kind,
                        Position = new Vector3(p.x, 0f, p.y),
                        Yaw = rng.Range(0f, 360f),
                        Radius = radius,
                    });
                    m_Clearings.Add(new Vector3(p.x, p.y, radius));
                    break;
                }
            }

            bool TooClose(Vector2 p, float spacing)
            {
                foreach (var landmark in Landmarks)
                {
                    if ((new Vector2(landmark.Position.x, landmark.Position.z) - p).sqrMagnitude < spacing * spacing)
                    {
                        return true;
                    }
                }
                // Keep them away from the shed and safe zones too, so each stands on its own.
                foreach (var clear in m_Clearings)
                {
                    var keep = clear.z + 30f;
                    if ((new Vector2(clear.x, clear.y) - p).sqrMagnitude < keep * keep)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        private void PlaceMonuments(int districtIndex)
        {
            var site = Districts[districtIndex];
            var style = Settings.Style(site.Type);
            if (style.Mausoleums.y <= 0 && style.Monuments.y <= 0)
            {
                return;
            }
            var rng = Stream(3, districtIndex);
            var mausoleums = rng.Range(style.Mausoleums.x, style.Mausoleums.y + 1);
            var monuments = rng.Range(style.Monuments.x, style.Monuments.y + 1);
            for (var i = 0; i < mausoleums + monuments; i++)
            {
                var mausoleum = i < mausoleums;
                var radius = mausoleum ? 4.2f : 1.6f;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    var p = site.Center + new Vector2(rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * (m_Cell * 0.7f);
                    if (!Usable(p, districtIndex, radius + 0.5f) || m_Occupied.Overlaps(p, radius))
                    {
                        continue;
                    }
                    var kind = mausoleum ? PropKind.Mausoleum : rng.Chance(0.5f) ? PropKind.Obelisk : PropKind.Angel;
                    Props.Add(new PropSpot
                    {
                        Kind = kind,
                        Position = new Vector3(p.x, 0f, p.y),
                        Yaw = site.Angle + 90f * rng.Range(0, 4),
                        Scale = rng.Range(0.9f, 1.15f),
                    });
                    m_Occupied.Add(p, radius);
                    break;
                }
            }
        }

        private void PlaceGraves(int districtIndex, int variantCount)
        {
            var site = Districts[districtIndex];
            var style = Settings.Style(site.Type);
            var rng = Stream(4, districtIndex);
            if (style.Scatter)
            {
                ScatterGraves(districtIndex, style, variantCount, ref rng);
            }
            else
            {
                RowGraves(districtIndex, style, variantCount, ref rng);
            }
        }

        private void RowGraves(int districtIndex, DistrictStyle style, int variantCount, ref SeededRandom rng)
        {
            var site = Districts[districtIndex];
            var rotation = Quaternion.Euler(0f, site.Angle, 0f);
            var reach = m_Cell * 1.3f;
            var sectionWidth = style.SectionColumns * style.ColumnSpacing;
            var periodX = sectionWidth + style.AisleWidth;
            var blockDepth = style.BlockRows * style.RowSpacing;
            var periodZ = blockDepth + style.BlockGap;
            var blocks = Mathf.CeilToInt(2f * reach / periodZ);
            var sections = Mathf.CeilToInt(2f * reach / periodX);

            for (var block = 0; block < blocks; block++)
            {
                for (var row = 0; row < style.BlockRows; row++)
                {
                    var z = -reach + block * periodZ + (row + 0.5f) * style.RowSpacing;
                    for (var section = 0; section < sections; section++)
                    {
                        if (rng.Chance(style.MissingRowChance))
                        {
                            continue;
                        }
                        var shift = rng.Range(-style.RowShift, style.RowShift) * style.ColumnSpacing;
                        var sectionX = -reach + section * periodX;
                        for (var column = 0; column < style.SectionColumns; column++)
                        {
                            if (rng.Chance(style.GapChance))
                            {
                                continue;
                            }
                            var local = new Vector3(sectionX + (column + 0.5f) * style.ColumnSpacing + shift, 0f, z);
                            var world = rotation * local;
                            var p = site.Center + new Vector2(world.x, world.z);
                            p += new Vector2(rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * style.PositionJitter;
                            // Rows never overlap themselves; this only keeps graves off monuments and out of each other's plots.
                            if (!Usable(p, districtIndex, GraveRadius + 0.2f) || m_Occupied.Overlaps(p, 0.1f))
                            {
                                continue;
                            }
                            AddGrave(p, site, style, variantCount, ref rng);
                        }
                    }
                }
            }
        }

        private void ScatterGraves(int districtIndex, DistrictStyle style, int variantCount, ref SeededRandom rng)
        {
            var site = Districts[districtIndex];
            var target = Mathf.RoundToInt(m_Cell * m_Cell * style.ScatterDensity / 100f);
            var radius = Mathf.Max(0.5f, style.ScatterSpacing - GraveRadius);
            var placed = 0;
            // Most random points in the search square fall outside the district, hence the generous attempts.
            for (var attempt = 0; attempt < target * 12 && placed < target; attempt++)
            {
                var p = site.Center + new Vector2(rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * (m_Cell * 1.3f);
                if (!Usable(p, districtIndex, GraveRadius + 0.2f) || m_Occupied.Overlaps(p, radius))
                {
                    continue;
                }
                AddGrave(p, site, style, variantCount, ref rng);
                placed++;
            }
        }

        private void AddGrave(Vector2 p, DistrictSite site, DistrictStyle style, int variantCount, ref SeededRandom rng)
        {
            var leans = rng.Chance(style.LeanChance);
            Graves.Add(new GraveSpot
            {
                Position = new Vector3(p.x, 0f, p.y),
                Yaw = site.Angle + rng.Range(-style.YawJitter, style.YawJitter),
                Variant = PickVariant(style.VariantWeights, variantCount, ref rng),
                District = site.Type,
                Leans = leans,
                Lean = leans ? new Vector3(rng.Range(-style.MaxLean, style.MaxLean), 0f, rng.Range(-style.MaxLean, style.MaxLean) * 0.5f) : Vector3.zero,
            });
            m_Occupied.Add(p, GraveRadius);
        }

        private static byte PickVariant(float[] weights, int variantCount, ref SeededRandom rng)
        {
            if (variantCount <= 1)
            {
                return 0;
            }
            if (weights == null || weights.Length == 0)
            {
                return (byte)rng.Range(0, variantCount);
            }
            var total = 0f;
            for (var i = 0; i < Mathf.Min(weights.Length, variantCount); i++)
            {
                total += Mathf.Max(0f, weights[i]);
            }
            var pick = rng.Value * total;
            for (var i = 0; i < Mathf.Min(weights.Length, variantCount); i++)
            {
                var w = Mathf.Max(0f, weights[i]);
                if (pick < w)
                {
                    return (byte)i;
                }
                pick -= w;
            }
            return 0;
        }

        private void PlaceCover(int districtIndex)
        {
            var site = Districts[districtIndex];
            var style = Settings.Style(site.Type);
            var rng = Stream(5, districtIndex);
            Scatter(PropKind.Tree, style.TreeDensity, 1.1f, new Vector2(0.8f, 1.35f));
            Scatter(PropKind.Bush, style.BushDensity, 0.9f, new Vector2(0.7f, 1.3f));

            void Scatter(PropKind kind, float density, float radius, Vector2 scale)
            {
                var target = Mathf.RoundToInt(m_Cell * m_Cell * density / 100f);
                var placed = 0;
                for (var attempt = 0; attempt < target * 12 && placed < target; attempt++)
                {
                    var p = site.Center + new Vector2(rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * (m_Cell * 1.3f);
                    if (!Usable(p, districtIndex, radius) || m_Occupied.Overlaps(p, radius))
                    {
                        continue;
                    }
                    Props.Add(new PropSpot
                    {
                        Kind = kind,
                        Position = new Vector3(p.x, 0f, p.y),
                        Yaw = rng.Range(0f, 360f),
                        Scale = rng.Range(scale.x, scale.y),
                    });
                    m_Occupied.Add(p, radius);
                    placed++;
                }
            }
        }

        private void PlaceTreeline()
        {
            var s = Settings;
            var rng = Stream(6);
            var half = HalfSize;

            // Inside the fence: a dense band, broken here and there.
            var inner = Mathf.RoundToInt(4f * s.Size * s.EdgeBand * s.EdgeTreeDensity / 100f);
            for (var i = 0; i < inner; i++)
            {
                var along = rng.Range(-half, half);
                var depth = rng.Range(1.2f, s.EdgeBand);
                var p = Side(rng.Range(0, 4), along, half - depth);
                if (m_Occupied.Overlaps(p, 1.1f) || InClearing(p, 1.1f))
                {
                    continue;
                }
                Props.Add(new PropSpot { Kind = PropKind.Tree, Position = new Vector3(p.x, 0f, p.y), Yaw = rng.Range(0f, 360f), Scale = rng.Range(0.9f, 1.5f) });
                m_Occupied.Add(p, 1.1f);
            }

            // Outside it: scenery only.
            var outer = Mathf.RoundToInt(4f * (s.Size + s.OutsideMargin) * s.OutsideMargin * s.OuterTreeDensity / 100f);
            for (var i = 0; i < outer; i++)
            {
                var along = rng.Range(-half - s.OutsideMargin, half + s.OutsideMargin);
                var p = Side(rng.Range(0, 4), along, half + rng.Range(1.5f, s.OutsideMargin));
                Props.Add(new PropSpot { Kind = PropKind.OuterTree, Position = new Vector3(p.x, 0f, p.y), Yaw = rng.Range(0f, 360f), Scale = rng.Range(1f, 1.8f) });
            }

            static Vector2 Side(int side, float along, float offset) => side switch
            {
                0 => new Vector2(along, offset),
                1 => new Vector2(along, -offset),
                2 => new Vector2(offset, along),
                _ => new Vector2(-offset, along),
            };
        }

        /// <summary>Inside the district, off its paths, inside the treeline and out of every clearing.</summary>
        private bool Usable(Vector2 p, int districtIndex, float radius)
        {
            var limit = HalfSize - Settings.EdgeBand - radius;
            if (p.x < -limit || p.x > limit || p.y < -limit || p.y > limit)
            {
                return false;
            }
            if (NearestSite(p, out var edge) != districtIndex || edge < Settings.PathWidth * 0.5f + radius * 0.6f)
            {
                return false;
            }
            return !InClearing(p, radius);
        }

        private bool InClearing(Vector2 p, float radius)
        {
            foreach (var clear in m_Clearings)
            {
                var keep = clear.z + radius;
                if ((new Vector2(clear.x, clear.y) - p).sqrMagnitude < keep * keep)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Circles bucketed by grid cell, for "is anything already here?" while placing.</summary>
        private sealed class SpatialHash
        {
            private readonly float m_CellSize;
            private readonly Dictionary<long, List<Vector3>> m_Cells = new();
            private float m_MaxRadius;

            public SpatialHash(float cellSize) => m_CellSize = cellSize;

            private long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

            public void Add(Vector2 p, float radius)
            {
                var key = Key(Mathf.FloorToInt(p.x / m_CellSize), Mathf.FloorToInt(p.y / m_CellSize));
                if (!m_Cells.TryGetValue(key, out var list))
                {
                    list = new List<Vector3>(4);
                    m_Cells.Add(key, list);
                }
                list.Add(new Vector3(p.x, p.y, radius));
                m_MaxRadius = Mathf.Max(m_MaxRadius, radius);
            }

            public bool Overlaps(Vector2 p, float radius)
            {
                var reach = radius + m_MaxRadius;
                var x0 = Mathf.FloorToInt((p.x - reach) / m_CellSize);
                var x1 = Mathf.FloorToInt((p.x + reach) / m_CellSize);
                var y0 = Mathf.FloorToInt((p.y - reach) / m_CellSize);
                var y1 = Mathf.FloorToInt((p.y + reach) / m_CellSize);
                for (var y = y0; y <= y1; y++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        if (!m_Cells.TryGetValue(Key(x, y), out var list))
                        {
                            continue;
                        }
                        foreach (var c in list)
                        {
                            var keep = c.z + radius;
                            if ((new Vector2(c.x, c.y) - p).sqrMagnitude < keep * keep)
                            {
                                return true;
                            }
                        }
                    }
                }
                return false;
            }
        }
    }
}
