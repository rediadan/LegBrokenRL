using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderStandingReward : MonoBehaviour
    {
        [Header("Ground-relative height at episode start")]
        [Range(.1f, 1f), Tooltip("Minimum fraction of reset torso-to-ground height required to count a strike.")]
        public float minimumHitHeightRatio = .75f;
        [Range(.1f, 1f), Tooltip("A posture cost is applied below this fraction of reset torso-to-ground height.")]
        public float targetHeightRatio = .85f;
        [Range(.05f, .95f), Tooltip("Sustaining a height below this fraction ends the episode.")]
        public float collapseHeightRatio = .58f;

        [Header("Standing costs shared live by four arenas")]
        [Min(0), Tooltip("Per simulated second, scaled by the height deficit integrated across physics substeps.")]
        public float lowHeightCostPerSecond = 2f;
        [Min(0), Tooltip("Penalty for a sustained collapse. Falls and exits receive at least the same penalty.")]
        public float collapsePenalty = 2f;

        void OnValidate()
        {
            targetHeightRatio = Mathf.Max(targetHeightRatio, minimumHitHeightRatio);
            collapseHeightRatio = Mathf.Min(collapseHeightRatio, minimumHitHeightRatio - .01f);
        }

        public void AddResetParameters(JObject request, Func<string, float, float> parameter)
        {
            float low = parameter("gold_strike_low_height_ratio", collapseHeightRatio);
            float gate = parameter("gold_strike_min_height_ratio", minimumHitHeightRatio);
            float target = parameter("gold_strike_target_height_ratio", targetHeightRatio);
            if (!(low > 0f && low < gate && gate <= target && target <= 1f))
                throw new ArgumentOutOfRangeException(nameof(parameter), "Standing heights must satisfy 0 < collapse < hit minimum <= target <= 1.");
            request["strikeStanding"] = true;
            request["strikeLowHeightRatio"] = low;
            request["strikeMinHeightRatio"] = gate;
            request["strikeTargetHeightRatio"] = target;
        }

        public float Cost(JObject metrics, string reason, float existingFallCost)
        {
            float cost = lowHeightCostPerSecond * Mathf.Clamp01((float)metrics["heightDeficit"]) / 30f;
            if (reason == "lowPosture") cost += collapsePenalty;
            if (reason == "fell" || reason == "edge") cost += Mathf.Max(0f, collapsePenalty - existingFallCost);
            return cost;
        }
    }
}
