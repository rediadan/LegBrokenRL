using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderStrikeReward : MonoBehaviour
    {
        public enum TargetLayout { FixedLeft, FixedRight, MixedSides }

        [Header("Target layout and controls at episode start")]
        public TargetLayout targetLayout = TargetLayout.FixedLeft;
        [Tooltip("Use the shared target between the two neighboring legs on the selected side.")]
        public bool sharedTarget;
        [Range(0, 1)] public float targetVariation;
        [Range(0, 1)] public float publishedGaitWeight = .25f;
        [Range(0, 1)] public float actionScale = 1f;
        [Min(.001f), Tooltip("Minimum directed foot speed at entry in metres per second.")]
        public float minimumHitSpeed = .18f;
        [Min(.001f), Tooltip("Minimum height gained by the foot in metres.")]
        public float minimumLift = .07f;
        [Min(1)] public int episodeDecisions = 90;

        [Header("Rewards and costs shared by all arenas")]
        [Min(0), Tooltip("Per metre of new best approach to the elevated target. Repeating an approach earns no extra reward.")]
        public float approachPerMetre = 1f;
        [Min(0)] public float firstHit = 4f;
        [Range(0f, .1f), Tooltip("Native stomp only. Maximum one-time bonus at a qualified hit for keeping the other five feet stable during the swing.")]
        public float supportStabilityBonus = .1f;
        [Min(0)] public float stableRecovery = 2f;
        [Min(0)] public float fallOrExit = 1f;
        [Min(0)] public float tiltCostPerSecond = .35f;
        [Min(0), Tooltip("Per simulated second and metre of horizontal torso displacement from the start.")]
        public float displacementCostPerSecond = .15f;
        [Min(0)] public float nonFootCostPerSecond = .1f;
        [Min(0)] public float actionChangeCostPerSecond = .04f;

        public int DefaultSide => targetLayout == TargetLayout.FixedLeft ? 1 : targetLayout == TargetLayout.FixedRight ? -1 : 0;

        public float Evaluate(JObject m, string reason, bool allowReposition = false)
        {
            float rate = tiltCostPerSecond * (1f - Mathf.Clamp((float)m["upright"], -1f, 1f));
            if (!allowReposition) rate += displacementCostPerSecond * (float)m["bodyTravel"];
            rate += actionChangeCostPerSecond * (float)m["actionChange"];
            if ((bool)m["nonFootContact"]) rate += nonFootCostPerSecond;
            float score = approachPerMetre * (float)m["approachProgress"] - rate / 30f;
            if ((bool)m["hit"]) score += firstHit;
            // In the stomp task, balanced frames can continue after the recovery bonus.
            if ((bool)(m["recoveryAchievedThisStep"] ?? m["recovered"])) score += stableRecovery;
            if (reason == "fell" || reason == "edge") score -= fallOrExit;
            return score;
        }
    }
}
