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
    /// The state of one grave. Untouched graves are all default, so <see cref="GraveField"/> syncs only the
    /// graves that have changed (<see cref="GraveRecord"/>): a late joiner gets a few bytes per dug grave.
    /// </summary>
    public struct GraveState : INetworkSerializeByMemcpy, IEquatable<GraveState>
    {
        /// <summary>How deep it's been dug, in shovel work; open at <see cref="GraveField.GetDepthToOpen"/> (by district).</summary>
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

    /// <summary>One changed grave in <see cref="GraveField"/>'s synced list: its id and its state.</summary>
    public struct GraveRecord : INetworkSerializeByMemcpy, IEquatable<GraveRecord>
    {
        public int Id;
        public GraveState State;

        public bool Equals(GraveRecord other) => Id == other.Id && State.Equals(other.State);

        public override bool Equals(object obj) => obj is GraveRecord other && Equals(other);

        public override int GetHashCode() => Id * 397 ^ State.GetHashCode();
    }
}