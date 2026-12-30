using System;

namespace DoW4CustomMaps
{
    /// <summary>
    /// Remembers the position chosen by the player and undoes every other movement. A temporarily short layout gets
    /// a bounded grace period so the game can rebuild it without losing the player's place. This is pure logic so it
    /// can be tested without the game or Unity.
    /// </summary>
    internal sealed class ScrollMemory
    {
        /// <summary>The distance within which the list is already at the target.</summary>
        internal const float Tolerance = 0.5f;

        /// <summary>How many frames a temporarily short layout keeps the unclamped saved position.</summary>
        internal const int PatienceFrames = 30;

        /// <summary>Where the player left the list.</summary>
        internal float Saved { get; private set; }

        bool _started;
        int? _shortStart;

        /// <summary>
        /// Looks at the current position and scrollable maximum. Player input replaces Saved; other movement is
        /// answered with the target position, or null when the list is already there. A negative maximum is zero.
        /// </summary>
        internal float? Observe(float current, float max, bool playerScrolled, int frame)
        {
            if (max < 0)
            {
                max = 0;
            }

            if (!_started || playerScrolled)
            {
                Saved = Clamp(current, max);
                _started = true;
                _shortStart = null;
                return null;
            }

            float target;
            if (Saved > max + Tolerance)
            {
                // The first short observation starts a new grace period. Until it expires, Saved is deliberately
                // not clamped: moving the rows while the layout is short would be visible.
                if (!_shortStart.HasValue)
                {
                    _shortStart = frame;
                }

                target = frame - _shortStart.Value < PatienceFrames ? Saved : max;
            }
            else
            {
                _shortStart = null;
                target = Clamp(Saved, max);
            }

            if (Math.Abs(current - target) <= Tolerance)
            {
                return null;
            }

            return target;
        }

        static float Clamp(float value, float max)
        {
            if (value < 0)
            {
                return 0;
            }

            return value > max ? max : value;
        }
    }
}
