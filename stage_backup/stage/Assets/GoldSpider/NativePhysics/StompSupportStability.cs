using System;
using UnityEngine;

namespace GoldSpider
{
    // The striking foot is known only when the existing hit test succeeds.
    // Keep a separate swing start for each candidate, without designating an attack leg.
    internal sealed class StompSupportStability
    {
        const int Feet = 6;
        const float AirClearance = .01f; // Metres above the local surface, without loaded contact.
        readonly Vector2[] totals = new Vector2[Feet]; // Horizontal path (m), airborne time (s).
        readonly Vector2[] tick = new Vector2[Feet];
        readonly Vector2[,] swingStarts = new Vector2[Feet, Feet];
        int groundedMask;

        public float Score { get; private set; }
        public float MeanPath { get; private set; }
        public float MeanAirTime { get; private set; }

        public void Reset()
        {
            Array.Clear(totals, 0, totals.Length);
            Array.Clear(tick, 0, tick.Length);
            Array.Clear(swingStarts, 0, swingStarts.Length);
            groundedMask = 0;
            Score = MeanPath = MeanAirTime = 0f;
        }

        public void SampleFoot(int foot, float horizontalPath, float groundGap, bool loaded, float dt)
        {
            tick[foot] = new Vector2(horizontalPath, !loaded && groundGap > AirClearance ? dt : 0f);
            if (loaded || groundGap <= 0f) groundedMask |= 1 << foot;
        }

        public void FinishTick()
        {
            for (int i = 0; i < Feet; i++) totals[i] += tick[i];
            for (int candidate = 0; candidate < Feet; candidate++)
                if ((groundedMask & (1 << candidate)) != 0)
                    for (int i = 0; i < Feet; i++) swingStarts[candidate, i] = totals[i];
            groundedMask = 0;
        }

        // Called before FinishTick, so a landing in the hit tick cannot erase the swing.
        public void RecordHit(int striker, float tickFraction, int missingLeg = -1)
        {
            float score = 0f, path = 0f, airTime = 0f;
            for (int i = 0; i < Feet; i++)
            {
                if (i == striker || i == missingLeg) continue;
                Vector2 motion = totals[i] - swingStarts[striker, i] + tick[i] * tickFraction;
                float movement = Mathf.InverseLerp(.01f, .10f, motion.x);
                float lift = Mathf.InverseLerp(.02f, .15f, motion.y);
                score += 1f - Mathf.Max(movement, lift);
                path += motion.x;
                airTime += motion.y;
            }
            int supportingFeet = missingLeg < 0 ? Feet - 1 : Feet - 2;
            Score = Mathf.Clamp01(score / supportingFeet);
            MeanPath = path / supportingFeet;
            MeanAirTime = airTime / supportingFeet;
        }
    }
}
