namespace PottersField.Gameplay
{
    /// <summary>
    /// Small deterministic random generator (SplitMix64). The same seed gives the same sequence on every
    /// machine and runtime, which is what lets each player build an identical graveyard from one shared seed.
    /// Don't use UnityEngine.Random or System.Random for anything generated from the run seed.
    /// </summary>
    public struct SeededRandom
    {
        private ulong m_State;

        public SeededRandom(int seed)
        {
            m_State = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;
        }

        public uint NextUInt()
        {
            var z = m_State += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (uint)((z ^ (z >> 31)) >> 32);
        }

        /// <summary>A float in [0, 1).</summary>
        public float Value => (NextUInt() >> 8) * (1f / 16777216f);

        public float Range(float min, float max) => min + (max - min) * Value;

        /// <summary>An int in [min, maxExclusive).</summary>
        public int Range(int min, int maxExclusive) =>
            maxExclusive <= min ? min : min + (int)(NextUInt() % (uint)(maxExclusive - min));

        public bool Chance(float probability) => Value < probability;
    }
}
