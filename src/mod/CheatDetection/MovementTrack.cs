using System;

namespace ServerSanity
{
    /// <summary>
    /// Adds up how one player moved, from the positions they sent, and tells when that isn't possible without cheating.
    /// Positions can arrive late and then all at once, so it takes a while: what counts is the distance, not the speed
    /// between two positions.
    /// </summary>
    internal class MovementTrack
    {
        // How much further than possible they must get, in meters. An explosion pushes players up to 25 m.
        private const float MostAhead = 10;
        private const float MostAheadPushed = 40;
        private const float AgainAfter = 1; // seconds, if they are still too fast

        // A longer step than this is a teleport, such as through an entrance. A few of them are fine, but not moving by
        // teleporting all the time.
        internal const float LongestStep = 8;
        private const float TeleportCounts = 3;

        // After the connection hung, the positions held up in that time arrive compressed: right after each other, at once
        // or over a few frames, each one sooner than it could have been walked. Those are recognized as a backlog, and
        // the distance for the silence before them is allowed for them, no more. A speeder's positions don't come after
        // a silence, and keep going further than the time allows.
        internal const float ShortestHang = 0.2f;
        private const float Compressed = 3; // times faster than the fastest possible
        private const float LongestHang = 5;

        // Gravity is 38 m/s², so a jump goes up for 0.35 seconds, and 0.35 seconds later they're this far below its highest
        // point. Whoever isn't after this long, doesn't fall.
        private const float FlightTime = 1;
        private const float Drop = 2.5f;

        // An explosion can keep them up for about a second. This also catches flying down, faster than the above.
        private const float LongFlightTime = 2.5f;
        private const float LongDrop = 10;

        private float lastTime = float.MinValue;
        private float toldAt = float.MinValue;
        private float ahead, distance, since; // how far ahead they are, and what they did since they weren't

        private float backlog; // what's left of the distance for the last silence, while its positions keep arriving compressed
        private bool compressed;

        private bool inAir;
        private float highest, airTime; // since they left the ground, or were last that far below their highest point
        private float longHeight, longAirTime; // the same for the long flight, from the height where it began

        /// <summary>How fast they went, or how long they flew, when one of the below is true.</summary>
        internal float Speed { get; private set; }
        internal float Air { get; private set; }

        /// <param name="step">How far they moved horizontally since the last position, in meters.</param>
        /// <param name="top">The fastest possible, in m/s.</param>
        /// <param name="pushed">Whether something may have pushed them, such as an explosion.</param>
        /// <param name="quiet">How long nothing at all came from them right before this, in seconds.</param>
        internal bool TooFast(float time, float step, float top, bool pushed = false, float quiet = float.MaxValue)
        {
            float passed = lastTime == float.MinValue ? Math.Min(quiet, LongestHang) : time - lastTime; // it may have hung before the first
            lastTime = time;
            if (step > LongestStep) step = TeleportCounts;

            ahead = Math.Max(0, ahead - passed * top);
            float silence = Math.Min(passed, quiet);
            if (silence >= ShortestHang)
            {
                backlog = Math.Min(silence, LongestHang) * top;
                compressed = false;
            }
            // It starts with positions much closer together in time than can be walked, and goes on while they're closer
            // than that at all. One game sends at most a position a frame, so a speeder's aren't that close.
            else if (backlog > 0 && !compressed && step > passed * top * Compressed) compressed = true;
            else if (passed >= ShortestHang || !compressed || step <= passed * top) backlog = 0;
            float covered = compressed ? Math.Min(step, backlog) : 0; // held up in the silence
            backlog -= covered;
            step -= covered;
            if (ahead <= 0)
            {
                since = time;
                distance = 0;
            }
            ahead += step;
            distance += step;
            float most = pushed ? MostAheadPushed : MostAhead;
            if (ahead < most) return false;
            ahead = most; // as soon as they slow down, they're below it
            if (time - toldAt < AgainAfter) return false;
            Speed = distance / Math.Max(time - since, 0.1f);
            toldAt = since = time;
            distance = 0;
            return true;
        }

        /// <param name="passed">Seconds since this was last called, without the time that nothing was heard of them.</param>
        /// <param name="y">How high they are.</param>
        /// <param name="nothingBelow">Whether there is nothing to stand on, or next to them.</param>
        /// <param name="pushed">Whether something may have pushed them, such as an explosion.</param>
        internal bool Flying(float passed, float y, bool nothingBelow, bool pushed = false)
        {
            if (!nothingBelow)
            {
                inAir = false;
                return false;
            }
            if (!inAir)
            {
                inAir = true;
                highest = longHeight = y;
                airTime = longAirTime = 0;
                return false;
            }
            highest = Math.Max(highest, y);
            airTime += passed;
            longAirTime += passed;
            if (y < highest - Drop || pushed)
            {
                highest = y;
                airTime = 0;
            }
            if (y < longHeight - LongDrop)
            {
                longHeight = y;
                longAirTime = 0;
            }
            if (airTime < FlightTime && longAirTime < LongFlightTime) return false;
            Air = Math.Max(airTime, longAirTime);
            inAir = false;
            return true;
        }

        internal void Landed() => inAir = false;
    }
}
