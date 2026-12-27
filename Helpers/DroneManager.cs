using System;
using System.Linq;

namespace CUCoreLib.Helpers
{
    internal struct DroneOverride
    {
        public bool Playing;
        public float Volume;
    }

    public static class DroneManager
    {
        private const int NumDrones = 20;
        private static short _tick = 0;
        internal static readonly DroneOverride?[] ActiveOverrides = new DroneOverride?[NumDrones];

        // call this from within MusicManager.Update() to report that these overrides were applied there
        internal static void NotifyOverridesApplied()
        {
            // Unity Update() order is nondeterministic, so we hold overrides for
            // 2 frames instead of just 1 to make sure every override gets a chance to apply.
            // Not doing this would probably be imperceptible because of how the drones fade in and out,
            // but this makes sure max volume is always possible.
            _tick++;
            if (_tick >= 2)
            {
                for (var i = 0; i < ActiveOverrides.Length; i++)
                {
                    ActiveOverrides[i] = null;
                }
                _tick = 0;
            }
        }

        /// <summary>
        /// Override a drone state. Must be called per-frame, otherwise the drone will slowly fade back to its default state. Can be used to suppress a drone or play it when it otherwise wouldn't.
        /// </summary>
        /// <param name="index">The index of the drone being affected</param>
        /// <param name="playing">Whether the drone should be playing at all</param>
        /// <param name="volume">The volume of the drone. Should be in [0f,1f].</param>
        /// <exception cref="ArgumentOutOfRangeException">If no drone with the given index exists</exception>
        public static void Drone(int index, bool playing, float volume)
        {
            // MusicManager.StartDrone() and MusicManager.StopDrone() don't work here
            // because Update() just forces the volume back on many of them, like radline pulse.
            // The transpiler applies these overrides just after enabled and volume are set in Update
            // but before they get applied
            if (index < 0 || index >= ActiveOverrides.Length)
            {
                throw new ArgumentOutOfRangeException($"Drone index {index} not in range [0, {ActiveOverrides.Length})");
            }

            ActiveOverrides[index] = new DroneOverride{Playing = playing, Volume = volume};
        }
    }
}
