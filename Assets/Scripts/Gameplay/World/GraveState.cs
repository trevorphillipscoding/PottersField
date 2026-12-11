using System;
using Unity.Netcode;

namespace PottersField.Gameplay
{
    /// <summary>What an open grave held. <see cref="Unknown"/> until it's dug open.</summary>
    public enum GraveLoot : byte
    {
        Unknown,
        Empty,
        Valuables,
        Bones,
    }

    /// <summary>
    /// The synced state of one grave, kept by the host in <see cref="GraveField"/>'s list by grave id.
    /// Three bytes, so the whole field costs a few hundred bytes for a late joiner.
    /// </summary>
    public struct GraveState : INetworkSerializeByMemcpy, IEquatable<GraveState>
    {
        /// <summary>How deep it's been dug, in shovel work; open at <see cref="GraveField.DepthToOpen"/>.</summary>
        public byte Depth;

        /// <summary>What it held, rolled by the host when it opened.</summary>
        public GraveLoot Loot;

        /// <summary>How much is left in it: total value for valuables, a count for bones. 0 once taken.</summary>
        public byte Amount;

        public bool HasLoot => Amount > 0 && (Loot == GraveLoot.Valuables || Loot == GraveLoot.Bones);

        public bool Equals(GraveState other) => Depth == other.Depth && Loot == other.Loot && Amount == other.Amount;

        public override bool Equals(object obj) => obj is GraveState other && Equals(other);

        public override int GetHashCode() => Depth | ((int)Loot << 8) | (Amount << 16);
    }
}
